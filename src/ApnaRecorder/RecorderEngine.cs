using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>
/// Recording engine. FFmpeg captures the screen on the GPU where possible (see
/// <see cref="CaptureCommand"/>) and encodes with the probed H.264 encoder;
/// microphone and system audio are captured by NAudio to WAV files and mixed
/// in at the end.
///
/// Pause works by closing the current segment and starting a new one on
/// resume; segments are joined losslessly (stream copy) on stop. Zoom does not
/// touch the running capture at all: only its time and place are noted, and
/// <see cref="ZoomRenderer"/> adds the smooth movement when recording stops.
/// </summary>
public sealed class RecorderEngine : IDisposable
{
    private sealed class Segment
    {
        public required string VideoPath;
        public required DateTime LaunchedUtc;
        public DateTime? FirstFrameUtc;
        public string? MicPath;
        public string? SystemPath;
        public DateTime MicStartedUtc;
        public DateTime SystemStartedUtc;
        public CameraPipe? Camera;
        public TimeSpan Duration;

        /// <summary>Clock time of the first picture. Everything else is lined up with this.</summary>
        public DateTime VideoStartUtc => FirstFrameUtc ?? LaunchedUtc;
    }

    private sealed record ZoomEvent(DateTime Utc, Rectangle Area);

    private readonly string _ffmpegPath;
    private RecordingSettings? _settings;
    private CaptureMethod _method;
    private string? _sessionFolder;
    private readonly List<Segment> _segments = new();
    private readonly List<ZoomEvent> _zoomEvents = new();
    private Rectangle _zoomArea;

    private Process? _videoProcess;
    private AudioTrackRecorder? _mic;
    private AudioTrackRecorder? _system;
    private Segment? _current;
    private readonly StringBuilder _ffmpegLog = new();
    private bool _switching;
    private DateTime _nextRestartUtc;

    public bool IsRecording { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsZoomed { get; private set; }

    /// <summary>The user wants the webcam. The camera itself may still be starting or have failed.</summary>
    public bool IsWebcamOn { get; private set; }

    /// <summary>Null when the webcam is switched off.</summary>
    public CameraState? WebcamState => IsWebcamOn ? _camera?.State : null;
    /// <summary>The picture that is in the video now; null before the first one. It stays while the camera pauses.</summary>
    public byte[]? WebcamPicture => IsWebcamOn ? _camera?.Latest : null;
    private volatile CameraFeed? _camera;
    private Task _cameraClosing = Task.CompletedTask;

    /// <summary>
    /// Every webcam picture exactly as it goes into the video, for the preview on the screen.
    /// Comes on another thread; the picture has to be copied at once.
    /// </summary>
    public event Action<byte[]>? CameraPicture;

    /// <summary>The first picture of a part (start, resume, ...) has arrived. Comes on another thread.</summary>
    public event Action? PartStarted;

    /// <summary>These ways to capture can hold the Windows mouse pointer in a picture that does not change.</summary>
    public bool MayHoldOldPointer => _method != CaptureMethod.WgcCopy && _settings is { Kind: not CaptureKind.Window };

    /// <summary>Changes the webcam background, also while recording.</summary>
    public void SetCameraLook(CameraLook look)
    {
        if (_settings == null) return;
        // The outline decides the size of the picture, and that is fixed for the whole recording.
        var now = _settings.WebcamLook;
        look = look with { Shape = now.Shape, Border = now.Border, BorderColour = now.BorderColour };
        _settings.WebcamLook = look;
        if (_camera is { } camera) camera.Look = look;
    }

    /// <summary>Set when the webcam background cannot be blurred or replaced.</summary>
    public string? CameraEffectProblem => IsWebcamOn ? _camera?.EffectProblem : null;
    private string? _cameraWarning;

    /// <summary>The camera came late but works now: its warning is out of date.</summary>
    public void CameraWorks() { if (Warning == _cameraWarning) Warning = null; }
    private double _videoSeconds; // length written by the running segment so far
    public string CaptureMethodName => CaptureCommand.FriendlyName(_method);
    public float MicLevel => _mic?.PeakLevel ?? 0;
    public float SystemLevel => _system?.PeakLevel ?? 0;
    public TimeSpan Elapsed => _elapsedBeforeCurrentSegment +
        (IsRecording && !IsPaused && _current is { } c ? DateTime.UtcNow - c.VideoStartUtc : TimeSpan.Zero);
    private TimeSpan _elapsedBeforeCurrentSegment = TimeSpan.Zero;

    /// <summary>Problems that do not stop the recording (e.g. microphone was unplugged).</summary>
    public string? Warning { get; private set; }

    /// <summary>True while this PC encodes clearly slower than real time.</summary>
    public bool IsFallingBehind { get; private set; }
    private double _lastVideoSeconds;
    private DateTime _lastProgressUtc;
    private int _slowReports;

    private readonly StringBuilder _report = new();
    private int _dropped, _repeated;

    /// <summary>Facts about the last recording, for finding out why something was slow. Stays on this PC.</summary>
    public static string ReportPath => Path.Combine(StorePackage.DataFolder, "last-recording.txt");

    /// <summary>How good the last recording was, in one sentence. Empty when nothing is known.</summary>
    public string Smoothness
    {
        get
        {
            if (_pictures == 0) return "";
            double missing = (_repeated + _dropped) * 100.0 / _pictures;
            return $"Screen pictures on time: {Math.Max(0, 100 - missing):0.0} %." + (missing > 10 ? " This PC was too busy: close other programs, or press \"Check my PC\"." : "");
        }
    }
    private int _pictures;
    private static readonly Regex PointerLine = new(@"pointer-report frames=(\d+) repeated=(\d+) dropped=(\d+) uneven=([\d.]+) latest=(-?\d+)", RegexOptions.Compiled);

    /// <summary>The pointer filter counts for itself when a part of the recording ends.</summary>
    private bool ReadPointerReport(string line)
    {
        var m = PointerLine.Match(line);
        if (!m.Success) return false;
        lock (_report)
        {
            int frames = int.Parse(m.Groups[1].Value), repeated = int.Parse(m.Groups[2].Value), dropped = int.Parse(m.Groups[3].Value);
            _pictures += frames;
            _repeated += repeated;
            _dropped += dropped;
        }
        Report($"  part: {m.Groups[1].Value} pictures, {m.Groups[2].Value} repeated, {m.Groups[3].Value} left out; capture uneven by {m.Groups[4].Value} ms, longest wait {m.Groups[5].Value} ms (the pointer does not depend on this)");
        return true;
    }

    private void Report(string line) { lock (_report) _report.AppendLine(line); }

    private async Task<T> TimedAsync<T>(string step, Func<Task<T>> work)
    {
        var watch = Stopwatch.StartNew();
        var result = await work();
        Report($"  {step}: {watch.Elapsed.TotalSeconds:0.0} s");
        return result;
    }

    private void WriteReportHead(RecordingSettings s)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        lock (_report) _report.Clear();
        _dropped = _repeated = _pictures = 0;
        Report($"ApnaRecorder recording report, {DateTime.Now:yyyy-MM-dd HH:mm}");
        Report($"Windows build {Environment.OSVersion.Version.Build}, {Environment.ProcessorCount} processor threads");
        Report("Graphics cards: " + string.Join(", ", SystemInterop.GraphicsCards()) + $" (screen is on card {Math.Max(0, s.MonitorAdapter) + 1})");
        Report("Power: " + (SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline ? "BATTERY (Windows slows the PC down)" : "charger"));
        Report($"Capture: {CaptureMethodName}, encoder {Ffmpeg.FriendlyEncoderName(s.Encoder!)}");
        var tests = Ffmpeg.TakeTestNotes().TrimEnd();
        Report(tests.Length > 0 ? "Tests before the start:\n" + tests : "Tests before the start: none, everything known from the recording before");
        if (ClickedUtc is { } click && _current?.FirstFrameUtc is { } first)
        {
            double Since(DateTime? to, DateTime from) => ((to ?? from) - from).TotalSeconds;
            Report($"Start: countdown {Since(CountdownUtc, click):0.0} s after the click, it took {Since(CountdownEndUtc, CountdownUtc ?? click):0.0} s, first picture {Since(first, CountdownEndUtc ?? click):0.0} s after it. " +
                   $"Click to recording: {Since(first, click):0.0} s");
        }
        Report("Pointer: " + (!s.RecordCursor ? "off" : $"{s.Pointer.Shape} {s.Pointer.Percent} %, {(s.EvenPointer ? "painted evenly by ApnaRecorder" : "PAINTED BY THE CAPTURE (uneven), the pointer filter did not work")}{(CaptureCommand.PointerInPicture ? "; Desktop Duplication is avoided, Windows paints its pointer into it" : "")}"));
        Report($"ApnaRecorder {MainForm.Version}{(StorePackage.IsStore ? " (Microsoft Store)" : "")}");
        Report($"Video: {w}x{h}, {s.Fps} fps, {s.Quality}; webcam {(s.WebcamEnabled ? $"{s.WebcamLook.Shape}, background {s.WebcamLook.Background}" : "off")}");
    }

    private void SaveReport()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(ReportPath)!);
            lock (_report) File.WriteAllText(ReportPath, _report + Environment.NewLine + Diary.All());
        }
        catch { /* only information */ }
    }

    public RecorderEngine(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    /// <summary>The user pressed Start / the countdown appeared / it was over. For the report.</summary>
    public DateTime? ClickedUtc { get; set; }
    public DateTime? CountdownUtc { get; set; }
    public DateTime? CountdownEndUtc { get; set; }

    /// <param name="ready">Shows the countdown. Gets the tests (normally finished, because they were made in the background before) and the
    /// start of the webcam. It stops the start with an <see cref="OperationCanceledException"/>.</param>
    public async Task StartAsync(RecordingSettings settings, Func<Task, Task, Task>? ready = null)
    {
        if (IsRecording) throw new InvalidOperationException("Already recording.");
        _settings = settings;

        // "All monitors" on a PC with one monitor is the same as that monitor - and much faster.
        if (settings.Kind == CaptureKind.AllMonitors && Screen.AllScreens.Length == 1)
            settings.Kind = CaptureKind.Monitor;

        // The webcam needs a few seconds to wake up. It does that during the countdown.
        Task<bool> camera = Task.FromResult(true);
        IsWebcamOn = settings.WebcamEnabled = settings.WebcamEnabled && settings.Webcam != null;
        if (IsWebcamOn)
        {
            StartCamera();
            camera = WaitForCameraAsync(_camera!);
        }
        var tests = FindEncoderAndMethodAsync(settings);
        if (ready != null) await ready(tests, camera);
        await tests;
        // It should be there from the first second. But the recording never waits long for it.
        if (IsWebcamOn && !await camera)
            Warning = _cameraWarning = "Recording runs WITHOUT the webcam. " + Cameras.ProblemText(_camera!.Error) +
                      " It appears by itself as soon as it works.";

        Directory.CreateDirectory(settings.OutputFolder);
        _sessionFolder = Path.Combine(settings.OutputFolder, ".apna-temp",
            "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_sessionFolder);
        _segments.Clear();
        _zoomEvents.Clear();
        _elapsedBeforeCurrentSegment = TimeSpan.Zero;
        IsZoomed = false;

        async Task CaptureAsync(double seconds)
        {
            StartSegment();
            try { await WaitForFirstFrameAsync(seconds); }
            catch { AbortSegment(); throw; }
        }
        try { await CaptureAsync(6); }
        catch
        {
            // Something is not as it was when it was tested (new driver, graphics chip in use, ...): test everything again.
            Ffmpeg.NoteText("the capture did not start with the known settings, everything is tested again");
            Ffmpeg.ForgetCaptureMethods();
            StartCache.Forget("encoder");
            settings.Encoder = null;
            await FindEncoderAndMethodAsync(settings);
            try { await CaptureAsync(10); }
            catch when (IsWebcamOn)
            {
                // Whatever went wrong: the recording is more important than the webcam.
                DropWebcam();
                await FindEncoderAndMethodAsync(settings);
                await CaptureAsync(10);
            }
        }
        IsRecording = true;
        IsPaused = false;
        WriteReportHead(settings);
        SaveReport(); // something is there even when the recording is never finished
    }

    private async Task FindEncoderAndMethodAsync(RecordingSettings settings)
    {
        settings.Encoder ??= await Ffmpeg.ProbeEncoderAsync(_ffmpegPath)
            ?? throw new InvalidOperationException(
                "No H.264 encoder worked on this PC. Please check that FFmpeg is the bundled LGPL build.");
        _method = await Ffmpeg.FindCaptureMethodAsync(_ffmpegPath, settings);
    }

    private static async Task<bool> WaitForCameraAsync(CameraFeed camera)
    {
        var watch = Stopwatch.StartNew();
        bool works = await camera.WaitForPictureAsync(TimeSpan.FromSeconds(5));
        Ffmpeg.NoteText($"webcam: {(works ? "gives a picture" : "no picture yet")}, {watch.Elapsed.TotalSeconds:0.0} s");
        return works;
    }

    /// <summary>Waits until a picture really arrives, so the timer never runs over an empty recording.</summary>
    private async Task WaitForFirstFrameAsync(double limit)
    {
        var segment = _current!;
        var process = _videoProcess!;
        for (int i = 0; segment.FirstFrameUtc == null; i++)
        {
            if (process.HasExited || i >= limit * 20)
                throw new InvalidOperationException("Recording could not start.\n\n" + Tail(LogText()));
            await Task.Delay(50);
        }
        // With a webcam also check that the mixed picture really arrives in the file.
        for (int i = 0; i < 80 && segment.Camera != null && _videoSeconds <= 0; i++)
        {
            if (process.HasExited || i == 79)
                throw new InvalidOperationException("Recording with webcam could not start.\n\n" + Tail(LogText()));
            await Task.Delay(100);
        }
    }

    private void StartCamera()
    {
        if (_camera != null) return;
        var s = _settings!;
        var camera = new CameraFeed(_ffmpegPath, s.Webcam!, CaptureCommand.WebcamBox(s).Size, s.WebcamLook, s.Fps, _cameraClosing);
        camera.Arrived += picture => CameraPicture?.Invoke(picture);
        camera.Happened += what => Report($"  at {Elapsed:mm\\:ss}: {what}");
        _camera = camera;
    }

    private void StopCamera()
    {
        var camera = _camera;
        _camera = null;
        if (camera == null) return;
        Report($"  at {Elapsed:mm\\:ss}: webcam off. Webcam: {camera.Summary}");
        _cameraClosing = Task.Run(camera.Dispose); // may take a second; only the next start of the camera waits for it
    }

    private bool _mixedWebcam; // the webcam was already in the video of this recording

    private void DropWebcam()
    {
        IsWebcamOn = false;
        _settings!.WebcamEnabled = false;
        StopCamera();
        Warning = "The webcam could not be added, so recording runs WITHOUT it.";
    }

    public async Task PauseAsync()
    {
        if (!IsRecording || IsPaused || _switching) return;
        _switching = true;
        try
        {
            await CloseSegmentAsync();
            IsPaused = true;
        }
        finally { _switching = false; }
    }

    public void Resume()
    {
        if (!IsRecording || !IsPaused || _switching) return;
        StartSegment();
        IsPaused = false;
    }

    // -------------------------------------------------------------------- zoom

    /// <summary>
    /// Zoom in on the area around the mouse, or back out to the full picture.
    /// The capture keeps running untouched; the glide is added on Stop.
    /// </summary>
    public void ToggleZoom(Point mouse)
    {
        if (!IsRecording || IsPaused || _settings == null) return;
        if (_settings.Kind == CaptureKind.Window)
            throw new InvalidOperationException(
                "Zoom works with monitor / all-monitors / area recording. For a window, record its monitor instead.");
        IsZoomed = !IsZoomed;
        _zoomArea = IsZoomed ? ZoomAreaAround(mouse, _settings.ZoomFactor) : _settings.Area;
        _zoomEvents.Add(new ZoomEvent(DateTime.UtcNow, _zoomArea));
    }

    /// <summary>While zoomed with "follow" on: glide after the mouse when it gets near the edge of the zoomed area.</summary>
    public bool FollowZoom(Point mouse)
    {
        if (!IsRecording || IsPaused || !IsZoomed || _settings == null) return false;
        var calm = Rectangle.Inflate(_zoomArea, -_zoomArea.Width * 15 / 100, -_zoomArea.Height * 15 / 100);
        if (calm.Contains(mouse) || !_settings.Area.Contains(mouse)) return false;
        var next = ZoomAreaAround(mouse, _settings.ZoomFactor);
        if (Math.Abs(next.X - _zoomArea.X) < 8 && Math.Abs(next.Y - _zoomArea.Y) < 8) return false; // at the screen edge
        _zoomArea = next;
        _zoomEvents.Add(new ZoomEvent(DateTime.UtcNow, _zoomArea));
        return true;
    }

    private Rectangle ZoomAreaAround(Point mouse, double factor)
    {
        var full = _settings!.Area;
        int width = (int)Math.Round(full.Width / Math.Max(1.1, factor));
        int height = (int)Math.Round(full.Height / Math.Max(1.1, factor));
        int x = Math.Clamp(mouse.X - width / 2, full.X, full.Right - width);
        int y = Math.Clamp(mouse.Y - height / 2, full.Y, full.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    /// <summary>
    /// Webcam on/off while recording. If the running segment has a place for the camera nothing
    /// is interrupted; otherwise a new segment with such a place is started.
    /// </summary>
    public async Task ToggleWebcamAsync()
    {
        if (!IsRecording || IsPaused || _settings == null || _switching) return;
        if (_settings.Webcam == null) throw new InvalidOperationException("No webcam was found on this PC.");
        if (IsWebcamOn)
        {
            IsWebcamOn = false; // the pipe sends invisible pictures from now on
            StopCamera();
            return;
        }
        _switching = true;
        try
        {
            IsWebcamOn = true;
            StartCamera();
            if (_current?.Camera != null) return;
            if (!await _camera!.WaitForPictureAsync(TimeSpan.FromSeconds(20)))
            {
                var problem = Cameras.ProblemText(_camera.Error);
                IsWebcamOn = false;
                StopCamera();
                throw new InvalidOperationException(problem + " The recording continues without it.");
            }
            if (!IsRecording || _current == null) return;
            var settings = _settings.Clone();
            settings.WebcamEnabled = true;
            var method = await Ffmpeg.FindCaptureMethodAsync(_ffmpegPath, settings);
            await CloseSegmentAsync();
            _method = method;
            StartSegment();
        }
        finally { _switching = false; }
    }

    // -------------------------------------------------------------------- stop

    /// <summary>How long the last <see cref="StopAsync"/> took.</summary>
    public TimeSpan SavingTime { get; private set; }

    /// <summary>Stops, adds zooms, mixes audio, joins segments. Returns the final MP4 path.</summary>
    public async Task<string> StopAsync(Action<string>? status = null)
    {
        if (!IsRecording || _settings == null) throw new InvalidOperationException("Not recording.");
        while (_switching) await Task.Delay(50);
        var saving = Stopwatch.StartNew();
        if (!IsPaused) await CloseSegmentAsync();
        Report($"Length {_segments.Sum(x => x.Duration.TotalSeconds):0.0} s, {_segments.Count} part(s), {_pictures} pictures, left out {_dropped}, repeated {_repeated}. {Smoothness}");
        Report($"Saving:\n  finish the capture: {saving.Elapsed.TotalSeconds:0.0} s");
        IsRecording = false;
        IsPaused = false;
        StopCamera(); // its light goes off now, not after the video is finished
        if (_segments.Count == 0)
            throw new InvalidOperationException("Nothing was recorded, so there is no video to save.");

        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
        var finalPath = Path.Combine(_settings.OutputFolder, $"Recording {stamp}.mp4");
        int suffix = 1;
        while (File.Exists(finalPath))
            finalPath = Path.Combine(_settings.OutputFolder, $"Recording {stamp} ({++suffix}).mp4");

        // 1) Smooth zooms (only the zoomed parts are rendered), then sound (video stream copied).
        var finished = new List<string>();
        for (int i = 0; i < _segments.Count; i++)
        {
            int index = i;
            var segment = _segments[i];
            // Sound and zoom at the same time: neither has to wait for the other.
            var video = TimedAsync("zoom", () => AddZoomsAsync(segment, status));
            if (video.IsCompletedSuccessfully)
            {
                status?.Invoke("Mixing audio...");
                finished.Add(await TimedAsync("sound", () => MuxSegmentAsync(segment, video.Result, index)));
                continue;
            }
            var sound = TimedAsync("sound", () => MuxSegmentAsync(segment, null, index));
            var soundFile = await sound;
            var picture = await video;
            finished.Add(await TimedAsync("put together", () => JoinSoundAsync(picture, soundFile, index)));
        }

        // 2) One segment: just move it. Several: join with stream copy.
        if (finished.Count == 1)
        {
            File.Move(finished[0], finalPath);
        }
        else
        {
            status?.Invoke("Joining parts...");
            var listPath = Path.Combine(_sessionFolder!, "concat.txt");
            await File.WriteAllLinesAsync(listPath,
                finished.Select(p => $"file '{p.Replace("'", "'\\''")}'"));
            var args = $"-hide_banner -loglevel error -y -f concat -safe 0 -i {Ffmpeg.Quote(listPath)} " +
                       $"-c copy -movflags +faststart {Ffmpeg.Quote(finalPath)}";
            var (exit, output) = await Ffmpeg.RunAsync(_ffmpegPath, args, TimeSpan.FromHours(2));
            if (exit != 0 || !File.Exists(finalPath))
                throw new InvalidOperationException(
                    "Joining the paused parts failed. Your parts are safe in:\n" + _sessionFolder + "\n\n" + Tail(output));
        }

        try { Directory.Delete(_sessionFolder!, recursive: true); } catch { /* leave temp behind */ }
        SavingTime = saving.Elapsed;
        Report($"  everything: {SavingTime.TotalSeconds:0.0} s, {new FileInfo(finalPath).Length / 1048576.0:0.0} MB");
        SaveReport();
        return finalPath;
    }

    private async Task<string> AddZoomsAsync(Segment segment, Action<string>? status)
    {
        if (_zoomEvents.Count == 0) return segment.VideoPath;
        var s = _settings!;
        var (w, h) = CaptureCommand.TargetSize(s);
        RectangleF InVideo(Rectangle r) => new(
            (r.X - s.Area.X) * (float)w / s.Area.Width, (r.Y - s.Area.Y) * (float)h / s.Area.Height,
            r.Width * (float)w / s.Area.Width, r.Height * (float)h / s.Area.Height);

        var start = new RectangleF(0, 0, w, h);
        var steps = new List<ZoomStep>();
        foreach (var zoom in _zoomEvents)
        {
            double at = (zoom.Utc - segment.VideoStartUtc).TotalSeconds;
            if (at <= 0) start = InVideo(zoom.Area); // happened in an earlier segment
            else if (at < segment.Duration.TotalSeconds) steps.Add(new ZoomStep(at, InVideo(zoom.Area)));
        }
        try
        {
            return await ZoomRenderer.RenderAsync(_ffmpegPath, segment.VideoPath, _sessionFolder!,
                segment.Duration.TotalSeconds, start, steps, s, _method,
                segment.Camera != null ? CaptureCommand.WebcamBox(s) : null, segment.Camera?.Visible,
                part => status?.Invoke($"Making zoom smooth... {part * 100:0}%"));
        }
        catch (Exception ex)
        {
            Warning = "The zoom could not be added, so the video was saved without it. " + Tail(ex.Message);
            return segment.VideoPath;
        }
    }

    // ---------------------------------------------------------------- segments

    private static readonly Regex FirstFrameLine = new(@"^\[Eval @ [^\]]*\]\s*(\d+\.\d+)\s*$", RegexOptions.Compiled);

    private void StartSegment()
    {
        var s = _settings!;
        s.WebcamEnabled = IsWebcamOn;
        int index = _segments.Count;
        var segment = new Segment
        {
            VideoPath = Path.Combine(_sessionFolder!, $"segment{index}-video.mp4"),
            LaunchedUtc = DateTime.UtcNow
        };
        if (IsWebcamOn)
        {
            segment.Camera = new CameraPipe(CaptureCommand.WebcamBox(s).Size, s.Fps, moment => _camera?.At(moment), () => segment.FirstFrameUtc);
        }
        s.WebcamPipeName = segment.Camera?.Name;
        _videoSeconds = 0;
        _current = segment;
        _lastVideoSeconds = 0;
        _lastProgressUtc = DateTime.UtcNow;
        _slowReports = 0;
        IsFallingBehind = false;

        var args = CaptureCommand.Build(s, _method, segment.VideoPath);
        var process = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpegPath, args, redirectInput: true) };
        if (Directory.Exists(Pointers.Folder)) process.StartInfo.WorkingDirectory = Pointers.Folder; // the pointer picture is there
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (ReadPointerReport(e.Data)) return;
            var clock = FirstFrameLine.Match(e.Data);
            if (clock.Success)
            {
                if (segment.FirstFrameUtc != null) return;
                segment.FirstFrameUtc = DateTime.UnixEpoch.AddSeconds(
                    double.Parse(clock.Groups[1].Value, CultureInfo.InvariantCulture));
                PartStarted?.Invoke();
                return;
            }
            if (e.Data.Contains("pointer-in-picture", StringComparison.Ordinal))
            {
                CaptureCommand.PointerInPicture = true;
                Report("  WINDOWS PAINTS ITS OWN POINTER INTO THE PICTURE with this capture method; the next recording uses another one");
                return;
            }
            lock (_ffmpegLog)
            {
                _ffmpegLog.AppendLine(e.Data);
                if (_ffmpegLog.Length > 20000) _ffmpegLog.Remove(0, 10000);
            }
        };
        process.OutputDataReceived += (_, e) => WatchSpeed(e.Data);
        _videoProcess = process;
        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        // The GPU paths use very little CPU, so letting FFmpeg go first keeps frames on time
        // without slowing anything else. The CPU paths stay at normal priority.
        try
        {
            process.PriorityClass = _method is CaptureMethod.CpuConvert or CaptureMethod.Gdi
                ? ProcessPriorityClass.Normal : ProcessPriorityClass.AboveNormal;
        }
        catch { /* keep default */ }
        process.BeginErrorReadLine();
        process.BeginOutputReadLine();

        // Sound problems must never cost the user the picture.
        if (s.RecordMicrophone)
        {
            try
            {
                var path = Path.Combine(_sessionFolder!, $"segment{index}-mic.wav");
                _mic = AudioTrackRecorder.StartMicrophone(s.MicrophoneDeviceId, path);
                segment.MicPath = path;
                segment.MicStartedUtc = _mic.StartedAtUtc;
            }
            catch (Exception ex) { Warning = "Recording without microphone: " + ex.Message; }
        }
        if (s.RecordSystemAudio)
        {
            try
            {
                var path = Path.Combine(_sessionFolder!, $"segment{index}-system.wav");
                _system = AudioTrackRecorder.StartSystemAudio(s.SystemDeviceId, path);
                segment.SystemPath = path;
                segment.SystemStartedUtc = _system.StartedAtUtc;
            }
            catch (Exception ex) { Warning = "Recording without system audio: " + ex.Message; }
        }
    }

    /// <summary>Compares video time with real time every few seconds.</summary>
    private void WatchSpeed(string? line)
    {
        if (line == null) return;
        if (_settings is { RecordCursor: true, EvenPointer: true }) { /* counted by the pointer filter */ }
        else if (line.StartsWith("frame=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(6), out _pictures);
        else if (line.StartsWith("drop_frames=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(12), out _dropped);
        else if (line.StartsWith("dup_frames=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(11), out _repeated);
        if (Ffmpeg.ProgressSeconds(line) is not { } seconds) return;
        _videoSeconds = seconds;
        double real = (DateTime.UtcNow - _lastProgressUtc).TotalSeconds;
        if (real < 3) return;
        bool slow = seconds - _lastVideoSeconds < real * 0.85;
        _slowReports = slow ? _slowReports + 1 : 0;
        if (slow && (DateTime.UtcNow - (_current?.VideoStartUtc ?? DateTime.UtcNow)).TotalSeconds > 6) Report($"  at {Elapsed:mm\\:ss}: only {(seconds - _lastVideoSeconds) / real * 100:0}% of real time, PC too slow");
        IsFallingBehind = _slowReports >= 3;
        _lastVideoSeconds = seconds;
        _lastProgressUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// Windows ends screen capture on its own when the PC is locked, the resolution
    /// changes or an administrator prompt appears. Continue in a new segment
    /// instead of silently recording nothing. Call regularly; returns true after a restart.
    /// </summary>
    public async Task<bool> RestartIfCaptureEndedAsync()
    {
        if (!IsRecording || IsPaused || _switching || DateTime.UtcNow < _nextRestartUtc
            || _videoProcess is not { HasExited: true }) return false;
        _switching = true;
        // While the PC stays locked every try fails, so do not try too often.
        _nextRestartUtc = DateTime.UtcNow.AddSeconds(_current?.FirstFrameUtc == null ? 4 : 1);
        // It never worked with the camera. If it did before, something else is wrong, for example the PC is locked: the webcam stays.
        if (_current?.Camera != null && _videoSeconds > 0) _mixedWebcam = true;
        else if (_current?.Camera != null && !_mixedWebcam) { Report($"  at {Elapsed:mm\\:ss}: the video did not start with the webcam, going on without it"); DropWebcam(); }
        try
        {
            await CloseSegmentAsync();
            await Task.Delay(500); // give Windows time to bring the desktop back
            StartSegment();
            return true;
        }
        finally { _switching = false; }
    }

    private async Task CloseSegmentAsync()
    {
        var segment = _current;
        if (segment == null) return;
        _current = null;
        var endedUtc = DateTime.UtcNow;

        // "q" asks FFmpeg to finish the MP4 cleanly (writes the index/moov atom).
        var process = _videoProcess;
        _videoProcess = null;
        if (process != null)
        {
            try
            {
                if (process.HasExited) endedUtc = process.ExitTime.ToUniversalTime();
                else
                {
                    await process.StandardInput.WriteLineAsync("q");
                    await process.StandardInput.FlushAsync();
                }
            }
            catch { /* process may already have exited */ }

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try { await process.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
            }
            process.Dispose();
        }
        if (segment.Camera is { } pipe)
        {
            if (_videoSeconds > 0) _mixedWebcam = true;
            if (pipe.TimesLate > 0) Report($"  The recording took the webcam pictures late {pipe.TimesLate} time(s), at most {pipe.MostLate:0.0} s (busy PC); the webcam stayed in the video.");
            pipe.Dispose();
        }

        segment.Duration = endedUtc - segment.VideoStartUtc;
        if (segment.Duration < TimeSpan.Zero) segment.Duration = TimeSpan.Zero;
        StopAudio(segment, endedUtc);

        if (File.Exists(segment.VideoPath) && new FileInfo(segment.VideoPath).Length > 0
            && segment.FirstFrameUtc != null && segment.Duration.TotalSeconds > 0.05)
        {
            _elapsedBeforeCurrentSegment += segment.Duration;
            _segments.Add(segment);
        }
        else if (_segments.Count == 0 && !IsRecording)
        {
            // Nothing recorded at all: tell the user why, with FFmpeg's words.
            throw new InvalidOperationException(
                "Video capture did not start. If you picked a window, make sure it is still open.\n\n" + Tail(LogText()));
        }
        // Otherwise: a later segment failed (e.g. webcam switch) -
        // keep the good segments so Stop still saves the recording.
    }

    private void StopAudio(Segment? segment, DateTime endedUtc)
    {
        if (segment != null)
        {
            _mic?.Stop(endedUtc - segment.MicStartedUtc);
            _system?.Stop(endedUtc - segment.SystemStartedUtc);
        }
        _mic?.Dispose();
        _system?.Dispose();
        _mic = null;
        _system = null;
    }

    private void AbortSegment()
    {
        try { _videoProcess?.Kill(entireProcessTree: true); } catch { /* already gone */ }
        _videoProcess = null;
        _current?.Camera?.Dispose();
        _current = null;
        StopAudio(null, DateTime.UtcNow);
    }

    /// <summary>Throws away a recording that was cancelled in its first moment.</summary>
    public void Discard()
    {
        var process = _videoProcess;
        AbortSegment();
        IsRecording = false;
        if (_sessionFolder == null) return;
        try { process?.WaitForExit(2000); Directory.Delete(_sessionFolder, recursive: true); } catch { /* leave temp behind */ }
    }

    // ------------------------------------------------------------------- muxing

    private async Task<string> JoinSoundAsync(string video, string sound, int index)
    {
        var output = Path.Combine(_sessionFolder!, $"segment{index}-final.mp4");
        var (exit, log) = await Ffmpeg.RunAsync(_ffmpegPath, $"-hide_banner -loglevel error -y -i {Ffmpeg.Quote(video)} -i {Ffmpeg.Quote(sound)} " +
            $"-map 0:v -map 1:a? -c copy -movflags +faststart {Ffmpeg.Quote(output)}", TimeSpan.FromHours(6));
        if (exit != 0 || !File.Exists(output))
            throw new InvalidOperationException("Mixing audio failed. Video parts are safe in:\n" + _sessionFolder + "\n\n" + Tail(log));
        return output;
    }

    /// <param name="video">Null = only make the sound file; it is joined with the picture later.</param>
    private async Task<string> MuxSegmentAsync(Segment segment, string? video, int index)
    {
        var s = _settings!;
        bool hasMic = segment.MicPath != null && File.Exists(segment.MicPath);
        bool hasSystem = segment.SystemPath != null && File.Exists(segment.SystemPath);

        var output = Path.Combine(_sessionFolder!, $"segment{index}-{(video == null ? "sound" : "final")}.mp4");
        var sb = new StringBuilder("-hide_banner -loglevel error -y ");
        sb.Append($"-i {Ffmpeg.Quote(video ?? segment.VideoPath)} "); // for a sound file only its place in the list counts
        if (hasMic) sb.Append($"-i {Ffmpeg.Quote(segment.MicPath!)} ");
        if (hasSystem) sb.Append($"-i {Ffmpeg.Quote(segment.SystemPath!)} ");

        var filters = new List<string>();
        var labels = new List<string>();
        int inputIndex = 1;
        if (hasMic)
        {
            filters.Add(AudioFilter(inputIndex++, s.MicrophoneVolume, (segment.MicStartedUtc - segment.VideoStartUtc).TotalSeconds, "mic",
                s.ClearVoice ? VoiceCleaner.Prepare(_sessionFolder!) : ""));
            labels.Add("[mic]");
        }
        if (hasSystem)
        {
            filters.Add(AudioFilter(inputIndex++, s.SystemVolume, (segment.SystemStartedUtc - segment.VideoStartUtc).TotalSeconds, "sys"));
            labels.Add("[sys]");
        }
        // Every segment gets the same kind of sound track, silent if nothing was recorded.
        // Without that, one segment without sound breaks the join for all of them.
        if (labels.Count == 0 && (s.RecordMicrophone || s.RecordSystemAudio))
        {
            filters.Add("anullsrc=r=48000:cl=stereo[none]");
            labels.Add("[none]");
        }

        // Silence up to the end of the video and not a moment more: endless padding could keep FFmpeg busy long after the end.
        string pad = string.Create(CultureInfo.InvariantCulture, $"apad=whole_dur={segment.Duration.TotalSeconds:0.###}");
        if (labels.Count == 2)
            filters.Add($"{labels[0]}{labels[1]}amix=inputs=2:duration=longest:dropout_transition=0:normalize=0,{pad}[aout]");
        else if (labels.Count == 1)
            filters.Add($"{labels[0]}{pad}[aout]");

        if (labels.Count > 0)
        {
            sb.Append($"-filter_complex \"{string.Join(";", filters)}\" ");
            sb.Append((video == null ? "" : "-map 0:v -c:v copy ") + "-map \"[aout]\" -c:a aac -b:a 160k -ar 48000 -ac 2 ");
            sb.Append(CultureInfo.InvariantCulture, $"-t {segment.Duration.TotalSeconds:0.###} ");
        }
        else if (video == null) return segment.VideoPath; // nothing to mix; "1:a?" finds no sound there
        else sb.Append("-map 0:v -c copy ");
        sb.Append("-movflags +faststart ").Append(Ffmpeg.Quote(output));

        var (exit, log) = await Ffmpeg.RunAsync(_ffmpegPath, sb.ToString(), TimeSpan.FromHours(6), folder: _sessionFolder);
        if ((exit != 0 || !File.Exists(output)) && s.ClearVoice && hasMic)
        {
            Warning = "The voice could not be cleaned, so it was saved as it was recorded.";
            s.ClearVoice = false;
            return await MuxSegmentAsync(segment, video, index);
        }
        if (exit != 0 || !File.Exists(output))
            throw new InvalidOperationException("Mixing audio failed. Video parts are safe in:\n" +
                                                _sessionFolder + "\n\n" + Tail(log));
        return output;
    }

    /// <param name="offsetSeconds">Sound start minus picture start. Positive: wait. Negative: drop the early sound.</param>
    public static string AudioFilter(int input, double volume, double offsetSeconds, string label, string cleaner = "")
    {
        int delayMs = Math.Max(0, (int)Math.Round(offsetSeconds * 1000));
        double skip = Math.Max(0, -offsetSeconds);
        // aformat forces stereo so adelay always gets two channels (mic may be mono).
        return string.Create(CultureInfo.InvariantCulture,
            $"[{input}:a]atrim=start={skip:0.###},asetpts=PTS-STARTPTS,{(cleaner.Length > 0 ? cleaner + "," : "")}aresample=48000,aformat=channel_layouts=stereo," +
            $"volume={volume:0.00},adelay={delayMs}|{delayMs}[{label}]");
    }

    private string LogText() { lock (_ffmpegLog) return _ffmpegLog.ToString(); }

    private static string Tail(string text) =>
        text.Length <= 1500 ? text : text[^1500..];

    public void Dispose()
    {
        AbortSegment();
        StopCamera();
    }
}

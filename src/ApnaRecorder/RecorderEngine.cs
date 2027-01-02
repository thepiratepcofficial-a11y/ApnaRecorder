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
///
/// <see cref="WatchAsync"/> looks four times a second if pictures really arrive. When the PC is too slow it goes on with fewer
/// pictures per second, and when they stop it starts the capture again. The sound runs on in both cases.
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

        /// <summary>Where the webcam is in this part, from which second on. More than one when the user moved it.</summary>
        public readonly List<(double At, Rectangle Box)> Boxes = new();

        public required int Fps;
        public required CaptureMethod Method;
        public Process? Process;
        public AudioTrackRecorder? Mic, System;
        public bool HasSound => Mic != null || System != null || MicPath != null || SystemPath != null;

        // Written by the messages of FFmpeg.
        public double VideoSeconds;                          // length of the file so far
        public long MovedAt = Environment.TickCount64;       // when it grew last
        public int Pictures, Repeated, Dropped;
        public bool Counted;                                 // by the pointer filter, exactly
        public readonly StringBuilder Log = new();           // what FFmpeg said about this part
        public readonly Queue<long> Captured = new();        // clock of every 15th picture that came from the screen

        /// <summary>
        /// Pictures from the screen per second in the last seconds. Every way to capture repeats the last one when nothing changes, so on
        /// a healthy PC it is never less than the video needs (Graphics Capture: about 120).
        /// </summary>
        public double CaptureRate()
        {
            long now = Environment.TickCount64;
            lock (Captured)
            {
                while (Captured.Count > 0 && now - Captured.Peek() > 6000) Captured.Dequeue();
                return Captured.Count * CaptureCommand.CountEvery / 6.0;
            }
        }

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

    private volatile Segment? _current;
    private int _parts;                       // number of the next file
    private readonly List<Task> _finishing = new(); // parts whose file is being closed while the next one records
    private volatile bool _stopping, _giveUp;
    private readonly StringBuilder _ffmpegLog = new();
    private int _switch; // 1 = the running part is being changed
    private bool TrySwitch() => Interlocked.Exchange(ref _switch, 1) == 0;
    private void EndSwitch() => Volatile.Write(ref _switch, 0);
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
    public bool MayHoldOldPointer => _method is not (CaptureMethod.WgcCopy or CaptureMethod.WgcConvert) && _settings is { Kind: not CaptureKind.Window };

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
    public string CaptureMethodName => CaptureCommand.FriendlyName(_method);
    public float MicLevel => _current?.Mic?.PeakLevel ?? 0;
    public float SystemLevel => _current?.System?.PeakLevel ?? 0;
    /// <summary>
    /// Time that is really recorded. Without sound it stands still when no picture comes; with sound it goes on, because the sound does.
    /// </summary>
    public TimeSpan Elapsed
    {
        get
        {
            if (_gaveUp) return _gaveUpAt; // nothing comes any more, so the clock stands still
            var time = _elapsedBeforeCurrentSegment;
            if (!IsRecording || IsPaused || _current is not { } c) return time;
            if (c.FirstFrameUtc == null) return time; // nothing of this part is recorded yet
            var now = DateTime.UtcNow - c.VideoStartUtc;
            if (!c.HasSound && now.TotalSeconds > c.VideoSeconds + StallSeconds) now = TimeSpan.FromSeconds(c.VideoSeconds + StallSeconds);
            return now > TimeSpan.Zero ? time + now : time;
        }
    }
    private TimeSpan _elapsedBeforeCurrentSegment = TimeSpan.Zero;

    /// <summary>Problems that do not stop the recording (e.g. microphone was unplugged).</summary>
    public string? Warning { get; private set; }

    /// <summary>True while this PC encodes clearly slower than real time.</summary>
    public bool IsFallingBehind { get; private set; }

    /// <summary>For some seconds no new picture has come. It is being repaired.</summary>
    public bool PictureStopped { get; private set; }

    /// <summary>Pictures per second now; less than the user chose when this PC is too slow for that.</summary>
    public int Fps => _settings?.Fps ?? 0;

    /// <summary>Something the user has to know at once. Comes on another thread. True = important, no picture was recorded.</summary>
    public event Action<string, bool>? Notice;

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
    private bool ReadPointerReport(Segment segment, string line)
    {
        var m = PointerLine.Match(line);
        if (!m.Success) return false;
        segment.Counted = true;
        segment.Pictures = int.Parse(m.Groups[1].Value);
        segment.Repeated = int.Parse(m.Groups[2].Value);
        segment.Dropped = int.Parse(m.Groups[3].Value);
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
        _stopping = false;
        _fitNote = "";
        settings.Encoder ??= StartCache.Get("encoder", "best");
        if (PcFit.Height(settings) is var height && height != settings.MaxHeight)
        {
            settings.MaxHeight = height;
            _fitNote = $"PC is slow: recording in {CaptureCommand.TargetSize(settings).W} x {CaptureCommand.TargetSize(settings).H}, so the picture does not stop.";
        }
        if (IsWebcamOn)
        {
            StartCamera();
            camera = WaitForCameraAsync(_camera!);
        }
        var tests = FindEncoderAndMethodAsync(settings);
        if (ready != null) await ready(tests, camera);
        await tests;
        _wantedFps = settings.Fps;
        FitToPc(settings);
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
        _parts = 0;
        IsZoomed = PictureStopped = IsFallingBehind = false;
        _stalls = _raised = _endedInARow = 0;
        _gaveUp = false;

        await BeginAsync();
        IsRecording = true;
        IsPaused = false;
        WriteReportHead(settings);
        if (_fitNote.Length > 0) { Report("  " + _fitNote); Notice?.Invoke(_fitNote, false); }
        SaveReport(); // something is there even when the recording is never finished
        Ffmpeg.HoldExports = _method is CaptureMethod.CpuConvert or CaptureMethod.WgcConvert or CaptureMethod.Gdi || SmallPc;
        _ = Task.Run(WatchAsync);
        _ = Task.Run(ImproveAsync);
    }

    private static bool SmallPc => PcFit.Small;

    private string _fitNote = "";

    /// <summary>It is known that this PC cannot hold the chosen pictures per second: fewer from the beginning, instead of a picture that stops later.</summary>
    private void FitToPc(RecordingSettings settings)
    {
        int fits = PcFit.Fps(settings, _method);
        if (fits >= settings.Fps) return;
        var (w, h) = CaptureCommand.TargetSize(settings);
        _fitNote = $"PC is slow: recording {w} x {h} with {fits} pictures per second instead of {settings.Fps}, so the picture does not stop.";
        settings.Fps = fits;
    }

    /// <summary>
    /// The first part, with the first way that really gives pictures. What does not work is remembered, so the next recording does not wait for it.
    /// </summary>
    private async Task BeginAsync()
    {
        var s = _settings!;
        bool encoderTested = false;
        for (int attempt = 1; ; attempt++)
        {
            FitToPc(s);
            try
            {
                _current = await StartWorkingPartAsync();
                return;
            }
            catch (Exception ex)
            {
                if (_stopping) throw;
                Ffmpeg.NoteText($"start {attempt} with {CaptureCommand.FriendlyName(_method)}{(IsWebcamOn ? " and webcam" : "")} gave no picture: {Tail(ex.Message).Replace('\n', ' ')}");
                if (s.EvenPointer && ex.Message.Contains("apnapointer", StringComparison.Ordinal)) { s.EvenPointer = false; continue; } // not tested before, when there was no time
                if (NextWay(markBad: true)) continue;
                if (IsWebcamOn)
                {
                    // Whatever went wrong: the recording is more important than the webcam.
                    DropWebcam();
                    await FindEncoderAndMethodAsync(s);
                    continue;
                }
                if (encoderTested) throw;
                // Something is not as it was when it was tested (new driver, graphics chip in use, ...): test everything again, once.
                encoderTested = true;
                Ffmpeg.ForgetCaptureMethods(all: true);
                StartCache.Forget("encoder");
                s.Encoder = null;
                await FindEncoderAndMethodAsync(s);
            }
        }
    }

    /// <summary>Starts a part and gives it back when its first pictures are there. Otherwise nothing of it is left.</summary>
    private async Task<Segment> StartWorkingPartAsync()
    {
        var part = StartSegment();
        try { await WaitForFirstFrameAsync(part, _method == CaptureMethod.Gdi ? 20 : 5); return part; } // after GDI there is nothing else to try
        catch { Abort(part); throw; }
    }

    /// <summary>Goes on with the next way to capture. False = there is none.</summary>
    private bool NextWay(bool markBad)
    {
        var s = _settings!;
        var ways = Ffmpeg.Ways(s);
        int next = ways.IndexOf((_method, s.PlainInputs)) + 1;
        if (markBad) Ffmpeg.MarkLate(s, _method);
        if (next <= 0 || next >= ways.Count) return false;
        (_method, s.PlainInputs) = ways[next];
        return true;
    }

    private async Task FindEncoderAndMethodAsync(RecordingSettings settings)
    {
        settings.Encoder ??= await Ffmpeg.ProbeEncoderAsync(_ffmpegPath)
            ?? throw new InvalidOperationException(
                "No H.264 encoder worked on this PC. Please check that FFmpeg is the bundled LGPL build.");
        await FindMethodAsync(settings);
    }

    private const int TestSeconds = 4; // nobody waits longer for a recording to begin

    /// <summary>
    /// What is known counts. If nothing is known there are a few seconds for the tests; on a busy PC that is not enough, and then the recording begins
    /// with GDI, which always works, and <see cref="ImproveAsync"/> finds the better way while it runs.
    /// </summary>
    private async Task FindMethodAsync(RecordingSettings settings)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(TestSeconds));
        try { _method = await Ffmpeg.FindCaptureMethodAsync(_ffmpegPath, settings, ct: limit.Token); }
        catch (OperationCanceledException)
        {
            (_method, settings.PlainInputs) = (CaptureMethod.Gdi, false);
            Ffmpeg.BeginWithGdi(settings);
            Ffmpeg.NoteText($"no answer after {TestSeconds} s, so the recording begins at once with GDI and looks for a lighter way while it runs");
        }
    }

    private CancellationTokenSource? _improving;

    /// <summary>A recording that runs with GDI goes on with a lighter way as soon as one is found. No word is lost, and the user does nothing.</summary>
    private async Task ImproveAsync()
    {
        if (_improving != null || _method != CaptureMethod.Gdi || !Ffmpeg.MayBeBetter(_settings!)) return;
        var stop = _improving = new CancellationTokenSource();
        try
        {
            foreach (int wait in new[] { 5, 30, 90, 240 })
            {
                await Task.Delay(wait * 1000, stop.Token);
                while (IsPaused || PictureStopped || _switch == 1) await Task.Delay(500, stop.Token);
                if (!IsRecording || _stopping || _method != CaptureMethod.Gdi) return;
                var wanted = _settings!.Clone();
                wanted.Fps = _wantedFps;
                if (await Ffmpeg.FindBetterAsync(_ffmpegPath, wanted, Report, stop.Token) is not { } better) { if (Ffmpeg.MayBeBetter(_settings)) continue; return; }
                while (!TrySwitch()) await Task.Delay(100, stop.Token);
                try
                {
                    if (!IsRecording || IsPaused || _stopping || _method != CaptureMethod.Gdi || _current is not { } part) continue;
                    var (fps, plain) = (_settings.Fps, _settings.PlainInputs);
                    (_method, _settings.PlainInputs, _settings.Fps) = (better.Method, better.Plain, _wantedFps);
                    FitToPc(_settings);
                    if (await ReplaceAsync(part, running: true))
                    {
                        Ffmpeg.Remember(_settings, _method, _wantedFps);
                        IsFallingBehind = false;
                        Report($"  at {Elapsed:mm\\:ss}: now with a lighter way, {CaptureMethodName}, {_settings.Fps} pictures per second");
                        return;
                    }
                    (_method, _settings.PlainInputs, _settings.Fps) = (CaptureMethod.Gdi, plain, fps);
                }
                finally { EndSwitch(); SaveReport(); }
            }
        }
        catch (OperationCanceledException) { /* the recording is over */ }
        catch (Exception ex) { Report("  looking for a lighter way: " + ex.Message); }
        finally { _improving = null; }
    }

    private void StopImproving() { try { _improving?.Cancel(); } catch (ObjectDisposedException) { /* over */ } }
    private int _wantedFps = 30;

    private static async Task<bool> WaitForCameraAsync(CameraFeed camera)
    {
        var watch = Stopwatch.StartNew();
        bool works = await camera.WaitForPictureAsync(TimeSpan.FromSeconds(5));
        Ffmpeg.NoteText($"webcam: {(works ? "gives a picture" : "no picture yet")}, {watch.Elapsed.TotalSeconds:0.0} s");
        return works;
    }

    /// <summary>Waits until a picture really arrives, so the timer never runs over an empty recording.</summary>
    private async Task WaitForFirstFrameAsync(Segment segment, double limit)
    {
        var process = segment.Process!;
        string Said() { lock (_ffmpegLog) return segment.Log.Length > 0 ? Tail(segment.Log.ToString()) : "no message from FFmpeg"; }
        // The picture has to arrive in the file too. Only the clock of the first one is not enough: it can stop right after it.
        var watch = Stopwatch.StartNew();
        double mixed = 0;
        while (segment.FirstFrameUtc == null || segment.VideoSeconds <= 0)
        {
            if (segment.FirstFrameUtc != null && mixed == 0) mixed = watch.Elapsed.TotalSeconds;
            if (_stopping || _giveUp) throw new OperationCanceledException();
            if (process.HasExited || watch.Elapsed.TotalSeconds > (mixed > 0 ? mixed + 5 : limit))
                throw new InvalidOperationException((segment.FirstFrameUtc == null ? "No picture came from the screen.\n" : "The screen gave a picture, but nothing was recorded.\n") + Said());
            await Task.Delay(50);
        }
    }

    // ------------------------------------------------------------ webcam place

    /// <summary>The webcam goes to this place in the video, at once and without a cut. See <see cref="RecordingSettings.WebcamPlace"/>.</summary>
    public void MoveWebcam(PointF place)
    {
        if (_settings == null) return;
        _settings.WebcamPlace = place;
        if (_current is { } part) PlaceWebcam(part);
    }

    /// <summary>
    /// Tells the running FFmpeg where the webcam is. It reads one command in 0.2 s, so the moment is a little in the future and given in time of the video, so both numbers count
    /// from the same picture on, also when FFmpeg is behind, and the zoom knows the place for every picture.
    /// </summary>
    private void PlaceWebcam(Segment part)
    {
        if (part.Camera == null || part.FirstFrameUtc == null || part.Process is not { } process) return;
        lock (part.Boxes)
        {
            var box = CaptureCommand.WebcamBox(_settings!);
            if (part.Boxes.Count == 0 || part.Boxes[^1].Box.Location == box.Location) return;
            double at = Math.Max(0.1, Math.Max((DateTime.UtcNow - part.VideoStartUtc).TotalSeconds + 0.8, part.Boxes[^1].At + 0.05));
            try
            {
                string when = at.ToString("0.###", CultureInfo.InvariantCulture);
                // "C" = a command for a filter. It is read up to the end of the line.
                process.StandardInput.Write($"Coverlay {when} x {box.X}\nCoverlay {when} y {box.Y}\n");
                process.StandardInput.Flush();
                part.Boxes.Add((at, box));
            }
            catch { /* it has just ended; the next part begins at the right place */ }
        }
    }

    private void StartCamera()
    {
        if (_camera != null) return;
        var s = _settings!;
        var camera = new CameraFeed(_ffmpegPath, s.Webcam!, CaptureCommand.WebcamBox(s).Size, s.WebcamLook, s.Fps, _cameraClosing);
        camera.Arrived += picture => CameraPicture?.Invoke(picture);
        camera.SaveWork = SmallPc;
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
        _settings!.WebcamEnabled = _settings.PlainInputs = false;
        StopCamera();
        Warning = "The webcam could not be added, so recording runs WITHOUT it.";
    }

    public async Task PauseAsync()
    {
        if (!IsRecording || IsPaused) return;
        _giveUp = true; // a repair that is running
        try { while (!TrySwitch()) await Task.Delay(50); } finally { _giveUp = false; }
        try
        {
            if (!IsRecording || IsPaused || _stopping) return;
            await CloseSegmentAsync();
            IsPaused = true;
            PictureStopped = IsFallingBehind = false;
        }
        finally { EndSwitch(); }
    }

    public void Resume()
    {
        if (!IsRecording || !IsPaused || !TrySwitch()) return;
        try
        {
            _current = StartSegment();
            IsPaused = false;
        }
        finally { EndSwitch(); }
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
        if (!IsRecording || IsPaused || _settings == null) return;
        if (_settings.Webcam == null) throw new InvalidOperationException("No webcam was found on this PC.");
        if (IsWebcamOn)
        {
            IsWebcamOn = false; // the pipe sends invisible pictures from now on
            StopCamera();
            return;
        }
        // Something else is being changed: a click must not simply do nothing.
        var wait = Stopwatch.StartNew();
        while (!TrySwitch())
        {
            if (wait.Elapsed.TotalSeconds > 8 || _stopping) throw new InvalidOperationException("The recording is just being repaired. Please press the webcam button again in a moment.");
            await Task.Delay(50);
        }
        try
        {
            if (!IsRecording || IsPaused || _stopping || _current is not { } part) return;
            StartCamera();
            IsWebcamOn = true;
            if (part.Camera != null) return;
            if (!await _camera!.WaitForPictureAsync(TimeSpan.FromSeconds(20)))
            {
                var problem = Cameras.ProblemText(_camera.Error);
                IsWebcamOn = false;
                StopCamera();
                throw new InvalidOperationException(problem + " The recording continues without it.");
            }
            if (!IsRecording || _stopping || _current != part) return;
            // The running part goes on until the new one, with a place for the webcam, really has pictures.
            var (method, plain) = (_method, _settings.PlainInputs);
            _settings.WebcamEnabled = true;
            await FindMethodAsync(_settings);
            FitToPc(_settings);
            while (!await ReplaceAsync(part, running: true))
            {
                if (_stopping || _giveUp) return;
                if (NextWay(markBad: true)) continue;
                (_method, _settings.PlainInputs) = (method, plain);
                IsWebcamOn = _settings.WebcamEnabled = false;
                StopCamera();
                throw new InvalidOperationException("The webcam could not be added on this PC. The recording continues without it.");
            }
        }
        finally { EndSwitch(); }
        _ = Task.Run(ImproveAsync);
    }

    // -------------------------------------------------------------------- stop

    /// <summary>How long the last <see cref="StopAsync"/> took.</summary>
    public TimeSpan SavingTime { get; private set; }
    public TimeSpan VideoLength { get; private set; }

    /// <summary>Stops, adds zooms, mixes audio, joins segments. Returns the final MP4 path.</summary>
    public async Task<string> StopAsync(Action<string>? status = null)
    {
        if (!IsRecording || _settings == null) throw new InvalidOperationException("Not recording.");
        _stopping = true; // a repair that is running gives up
        StopImproving();
        while (!TrySwitch()) await Task.Delay(50);
        var saving = Stopwatch.StartNew();
        if (!IsPaused) await CloseSegmentAsync();
        await Task.WhenAll(_finishing);
        _finishing.Clear();
        foreach (var bad in _segments.Where(x => !HasVideo(x)).ToList())
        {
            Report($"  a part of {bad.Duration.TotalSeconds:0.0} s has no picture and was left out");
            _segments.Remove(bad);
        }
        lock (_report)
        {
            _pictures = _segments.Sum(x => x.Pictures);
            _repeated = _segments.Sum(x => x.Repeated);
            _dropped = _segments.Sum(x => x.Dropped);
        }
        foreach (var x in _segments.Where(x => x.Duration.TotalSeconds - x.VideoSeconds > 1))
            Report($"  in one part the last picture stays for {x.Duration.TotalSeconds - x.VideoSeconds:0.0} s (sound goes on)");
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

        // 1) Smooth zooms (only the zoomed parts are rendered) and sound at the same time: neither has to wait for the other.
        bool hasSound = _settings.RecordMicrophone || _settings.RecordSystemAudio, oneStep = _segments.Count == 1 && _zoomEvents.Count == 0;
        async Task<List<string>> AllAsync(Func<Segment, int, Task<string>> work)
        {
            var files = new List<string>();
            foreach (var segment in _segments) files.Add(await work(segment, files.Count));
            return files;
        }
        double length = _segments.Sum(x => x.Duration.TotalSeconds);
        var clock = new SaveClock(state => Saving?.Invoke(state));
        var zoomWork = clock.Add("Making the zoom", "zoom", 0.25, _segments.Sum(ZoomedSeconds));
        var soundWork = clock.Add("Cleaning and mixing the sound", "sound", 0.1, hasSound ? length : 0);
        var joinWork = clock.Add("Writing the video", "join", 0.02, oneStep ? 0 : length, after: true);
        var pictures = TimedAsync("zoom", async () =>
        {
            zoomWork.Begin();
            var files = new List<ZoomRenderer.Part>();
            double before = 0;
            foreach (var segment in _segments)
            {
                double own = ZoomedSeconds(segment);
                files.AddRange(await AddZoomsAsync(segment, part => zoomWork.At(before + part * own)));
                before += own;
            }
            zoomWork.End();
            return files;
        });
        var sounds = hasSound && !oneStep ? TimedAsync("sound", async () =>
        {
            soundWork.Begin();
            var files = await AllAsync((segment, i) => MuxSegmentAsync(segment, i, Before(segment)));
            soundWork.End();
            return files;
        }) : null;
        Action<double> Before(Segment segment) { double before = _segments.TakeWhile(x => x != segment).Sum(x => x.Duration.TotalSeconds); return sec => soundWork.At(before + sec); }
        try { await Task.WhenAll(new Task[] { pictures }.Concat(sounds != null ? new Task[] { sounds } : Array.Empty<Task>())); }
        catch (Exception ex) when (ex is not InvalidOperationException) { throw new InvalidOperationException("The video could not be finished. " + ex.Message + "\n\nYour parts are safe in:\n" + _sessionFolder, ex); }

        // 2) Put together. The pictures are only copied.
        if (!hasSound && pictures.Result.Count == 1) File.Move(pictures.Result[0].File, finalPath);
        else if (oneStep)
        {
            soundWork.Begin();
            await TimedAsync("sound", async () => { File.Move(await MuxSegmentAsync(_segments[0], 0, soundWork.At), finalPath); return 0; });
            soundWork.End();
        }
        else
        {
            joinWork.Begin();
            await TimedAsync("put together", async () => { await JoinAsync(pictures.Result, sounds?.Result, finalPath, joinWork.At); return 0; });
            joinWork.End();
        }

        try { Directory.Delete(_sessionFolder!, recursive: true); } catch { /* leave temp behind */ }
        SavingTime = saving.Elapsed;
        VideoLength = TimeSpan.FromSeconds(length);
        Ffmpeg.HoldExports = false;
        Report($"  everything: {SavingTime.TotalSeconds:0.0} s, {new FileInfo(finalPath).Length / 1048576.0:0.0} MB");
        SaveReport();
        return finalPath;
    }

    /// <summary>How far the saving is. Comes on another thread, several times a second.</summary>
    public event Action<SaveState>? Saving;

    private double ZoomedSeconds(Segment segment)
    {
        if (_zoomEvents.Count == 0) return 0;
        var (s, start, steps) = Zooms(segment);
        var (w, h) = CaptureCommand.TargetSize(s);
        return ZoomRenderer.ZoomedRanges(start, steps, new RectangleF(0, 0, w, h), segment.Duration.TotalSeconds).Sum(r => r.End - r.Start);
    }

    private (RecordingSettings, RectangleF Start, List<ZoomStep> Steps) Zooms(Segment segment)
    {
        var s = _settings!.Clone();
        s.Fps = segment.Fps;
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
        return (s, start, steps);
    }

    private async Task<List<ZoomRenderer.Part>> AddZoomsAsync(Segment segment, Action<double> progress)
    {
        var untouched = new List<ZoomRenderer.Part> { new(segment.VideoPath, segment.Duration.TotalSeconds) };
        if (_zoomEvents.Count == 0) return untouched;
        var (s, start, steps) = Zooms(segment);
        // The webcam pictures end a moment before the part does, and the last one stays.
        var visible = segment.Camera?.Visible.Select(v => v.To > segment.Duration.TotalSeconds - 1 ? (v.From, v.To + 2) : v).ToList();
        try
        {
            return await ZoomRenderer.RenderAsync(_ffmpegPath, segment.VideoPath, _sessionFolder!,
                segment.Duration.TotalSeconds, start, steps, s, segment.Method,
                segment.Camera != null ? segment.Boxes : null, visible,
                progress, Report);
        }
        catch (Exception ex)
        {
            Warning = "The zoom could not be added, so the video was saved without it. " + Tail(ex.Message);
            return untouched;
        }
    }

    // ---------------------------------------------------------------- segments

    private static readonly Regex ClockLine = new(@"^\[Eval @ [^\]]*\]\s*(\d+\.\d+)\s*$", RegexOptions.Compiled);

    /// <summary>Starts a new part. The caller makes it the running one, and finishes another that still runs.</summary>
    private Segment StartSegment()
    {
        var s = _settings!;
        s.WebcamEnabled = IsWebcamOn;
        int index = _parts++;
        var segment = new Segment
        {
            Fps = s.Fps,
            Method = _method,
            VideoPath = Path.Combine(_sessionFolder!, $"segment{index}-video.mp4"),
            LaunchedUtc = DateTime.UtcNow
        };
        if (IsWebcamOn)
        {
            segment.Camera = new CameraPipe(CaptureCommand.WebcamBox(s).Size, s.Fps, moment => _camera?.At(moment), () => segment.FirstFrameUtc);
        }
        s.WebcamPipeName = segment.Camera?.Name;
        segment.Boxes.Add((0, CaptureCommand.WebcamBox(s)));
        var args = CaptureCommand.Build(s, _method, segment.VideoPath);
        var process = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpegPath, args, redirectInput: true) };
        if (Directory.Exists(Pointers.Folder)) process.StartInfo.WorkingDirectory = Pointers.Folder; // the pointer picture is there
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (ReadPointerReport(segment, e.Data)) return;
            var clock = ClockLine.Match(e.Data);
            if (clock.Success)
            {
                lock (segment.Captured) segment.Captured.Enqueue(Environment.TickCount64);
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
                if (segment.Log.Length < 4000) segment.Log.AppendLine(e.Data);
                _ffmpegLog.AppendLine(e.Data);
                if (_ffmpegLog.Length > 20000) _ffmpegLog.Remove(0, 10000);
            }
        };
        process.OutputDataReceived += (_, e) => ReadProgress(segment, e.Data);
        segment.Process = process;
        process.Start();
        PcFit.Jobs[process.Id] = "recording";
        SystemInterop.DisablePowerThrottling(process);
        // A picture that is late is lost, every other program can wait a moment. But on a PC with 4 threads or fewer "a moment" became the whole
        // recording: browser and network had to wait for us. There everything gets its turn, and the recording takes fewer pictures if needed.
        try
        {
            process.PriorityClass = SmallPc ? ProcessPriorityClass.Normal : ProcessPriorityClass.AboveNormal;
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
                segment.Mic = AudioTrackRecorder.StartMicrophone(s.MicrophoneDeviceId, path);
                segment.MicPath = path;
                segment.MicStartedUtc = segment.Mic.StartedAtUtc;
            }
            catch (Exception ex) { Warning = "Recording without microphone: " + ex.Message; }
        }
        if (s.RecordSystemAudio)
        {
            try
            {
                var path = Path.Combine(_sessionFolder!, $"segment{index}-system.wav");
                segment.System = AudioTrackRecorder.StartSystemAudio(s.SystemDeviceId, path);
                segment.SystemPath = path;
                segment.SystemStartedUtc = segment.System.StartedAtUtc;
            }
            catch (Exception ex) { Warning = "Recording without system audio: " + ex.Message; }
        }
        segment.MovedAt = Environment.TickCount64;
        return segment;
    }

    private static void ReadProgress(Segment segment, string? line)
    {
        if (line == null) return;
        if (!segment.Counted)
        {
            if (line.StartsWith("frame=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(6), out segment.Pictures);
            else if (line.StartsWith("drop_frames=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(12), out segment.Dropped);
            else if (line.StartsWith("dup_frames=", StringComparison.Ordinal)) int.TryParse(line.AsSpan(11), out segment.Repeated);
        }
        if (Ffmpeg.ProgressSeconds(line) is not { } seconds || seconds <= segment.VideoSeconds) return;
        segment.VideoSeconds = seconds;
        Interlocked.Exchange(ref segment.MovedAt, Environment.TickCount64);
    }

    // ------------------------------------------------------- does it really record?

    private const double StallSeconds = 3;   // without a new picture: the user is told
    private const double RepairSeconds = 5;  // and then the capture is started again
    private const double SlowSeconds = 6;    // too slow for so long: fewer pictures per second
    private const double CalmSeconds = 90;   // all well for so long: back to 30 pictures, if it was less
    private const double LowSlowSeconds = 12; // fewer than 30 is no longer smooth, so only when it is really needed
    private int _stalls, _raised;
    private DateTime _lastStallUtc;

    /// <summary>The capture could not be repaired. The recording has to be stopped now; what was recorded is saved. Comes on another thread.</summary>
    public event Action<string>? GaveUp;

    private async Task WatchAsync()
    {
        long before = Environment.TickCount64;
        double slow = 0, calm = 0;
        int normal = Math.Min(30, _settings!.Fps);
        Segment? watched = null, told = null;
        while (IsRecording && !_stopping)
        {
            await Task.Delay(250);
            try
            {
                long now = Environment.TickCount64;
                double step = (now - before) / 1000.0;
                before = now;
                if (!IsRecording || IsPaused || _stopping || _switch == 1 || _current is not { Process: { } process } part) { slow = calm = 0; continue; }
                if (part != watched) (watched, slow, calm) = (part, 0, 0);
                if (process.HasExited) { await RestartEndedAsync(); before = Environment.TickCount64; continue; }
                PlaceWebcam(part); // moved while the part was just being changed
                // This loop was late itself: the whole PC stood still or was in standby. That time does not count, but everything before it does.
                if (step > 1.5) { Interlocked.Add(ref part.MovedAt, (long)(step * 1000)); continue; }

                double quiet = (now - Interlocked.Read(ref part.MovedAt)) / 1000.0, running = (DateTime.UtcNow - part.VideoStartUtc).TotalSeconds;
                double behind = running - part.VideoSeconds, rate = part.CaptureRate();
                // Two signs of a dead capture: the file does not grow, or no picture comes from the screen any more. In the second case FFmpeg
                // may go on with the last picture for ever, so the file alone proves nothing. Neither has anything to do with a slow PC.
                double patience = part.VideoSeconds > 0 ? StallSeconds : 6;
                bool dead = running > 7 && rate == 0;
                if (quiet >= patience || dead)
                {
                    if (told != part)
                    {
                        told = part;
                        PictureStopped = true;
                        Report($"  at {Elapsed:mm\\:ss}: NO NEW PICTURE, the file {(quiet >= 1 ? $"does not grow for {quiet:0} s" : "only repeats the last one")}; the sound {(part.HasSound ? "goes on" : "is off")}");
                        ReportLog(part);
                        _ = ReportLoadAsync();
                        SaveReport();
                        Notice?.Invoke("The picture has stopped. ApnaRecorder is starting it again" + (part.HasSound ? ", your voice is still recorded." : "."), true);
                    }
                    if (dead || quiet >= patience + RepairSeconds - StallSeconds) { await RepairAsync(part); told = null; before = Environment.TickCount64; }
                    continue;
                }
                if (told == part) // it came back by itself
                {
                    told = null;
                    PictureStopped = false;
                    Report($"  at {Elapsed:mm\\:ss}: pictures come again by themselves");
                }

                if (running > 15 && quiet < 1) _proven = (_method, _settings!.PlainInputs);
                bool tooSlow = running > 8 && (behind > 2.5 || rate < part.Fps * 0.75);
                slow = tooSlow ? slow + step : Math.Max(0, slow - step * 2);
                IsFallingBehind = slow >= 2 || IsFallingBehind && slow > 0;
                // Every picture that is missing is filled with a repeated one, which costs time too. So a slow PC falls behind more and more,
                // until nothing comes any more. It has to do less before that.
                if (slow >= (part.Fps > 30 ? SlowSeconds : LowSlowSeconds) || tooSlow && behind > 8)
                {
                    slow = 0;
                    if (PcFit.Lower(part.Fps) is { } lower) await StepDownAsync(part, lower, behind);
                    else if (behind > 15) await RepairAsync(part); // nothing less is possible, but it must not run away from the clock
                    before = Environment.TickCount64;
                    continue;
                }
                // It was only another program for a moment. But not again and again on a PC that cannot do it.
                calm = tooSlow || behind > 1.5 ? 0 : calm + step;
                if (part.Fps < normal && calm >= CalmSeconds && _raised < 2)
                {
                    calm = 0;
                    _raised++;
                    await StepUpAsync(part, normal);
                    before = Environment.TickCount64;
                }
            }
            catch (Exception ex) { Report("  watching: " + ex.Message); }
        }
    }

    private void ReportLog(Segment part)
    {
        string log;
        lock (_ffmpegLog) log = part.Log.ToString();
        foreach (var line in log.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).Distinct().Take(5)) Report("    FFmpeg: " + (line.Length > 200 ? line[..200] : line));
    }

    private async Task StepDownAsync(Segment part, int fps, double behind)
    {
        if (!TrySwitch()) return;
        try
        {
            int from = part.Fps;
            Report($"  at {Elapsed:mm\\:ss}: PC too slow for {from} pictures per second ({part.CaptureRate():0} came, {behind:0.0} s behind), going on with {fps}");
            _ = ReportLoadAsync();
            if (_camera is { } camera) camera.SaveWork = true;
            Ffmpeg.HoldExports = true;
            _settings!.Fps = fps;
            _settings.SaveWork = true;
            if (from > 30) PcFit.Learn(_settings, _method, fps);
            if (!await ReplaceAsync(part, running: true))
            {
                if (_stopping || _giveUp) return;
                // Two at the same time are too much for this PC, or the old one is not healthy. So the old one goes first.
                Report("  the slower capture did not start beside the old one, so the old one is ended first");
                await RepairPartAsync(part, "with " + fps + " pictures per second");
                return;
            }
            IsFallingBehind = false;
            Notice?.Invoke($"PC is slow: now recording {fps} pictures per second, so the picture does not stop.", false);
        }
        finally { EndSwitch(); SaveReport(); }
    }

    private async Task StepUpAsync(Segment part, int fps)
    {
        if (!TrySwitch()) return;
        try
        {
            _settings!.Fps = fps;
            if (!await ReplaceAsync(part, running: true)) { _settings.Fps = part.Fps; return; }
            Report($"  at {Elapsed:mm\\:ss}: the PC has time again, back to {fps} pictures per second");
        }
        finally { EndSwitch(); SaveReport(); }
    }

    private async Task RepairAsync(Segment part)
    {
        if (!TrySwitch()) return;
        try
        {
            if ((DateTime.UtcNow - _lastStallUtc).TotalMinutes > 5) _stalls = 0;
            _stalls++;
            _lastStallUtc = DateTime.UtcNow;
            string how = "the same way"; // the third time in a short while something else is tried, which may be heavier
            if (part.VideoSeconds <= 0 && NextWay(markBad: true)) how = "with " + CaptureCommand.FriendlyName(_method); // it never worked
            else if (_settings!.Fps > 30) { _settings.Fps = 30; PcFit.Learn(_settings, _method, 30); how = "with 30 pictures per second"; }
            else if (_stalls > 2 && NextWay(markBad: false)) how = "with " + CaptureCommand.FriendlyName(_method);
            else if (_stalls > 1 && PcFit.Lower(_settings.Fps) is { } lower) { _settings.Fps = lower; how = $"with {lower} pictures per second"; }
            await RepairPartAsync(part, how);
        }
        finally { EndSwitch(); SaveReport(); }
    }

    private async Task RepairPartAsync(Segment part, string how)
    {
        if (_camera is { } camera) camera.SaveWork = true;
        _settings!.SaveWork = true;
        PictureStopped = true;
        Report($"  at {Elapsed:mm\\:ss}: starting the capture again, {how}");
        if (!await ReplaceAsync(part, running: false)) return;
        PictureStopped = IsFallingBehind = false;
        double missing = Math.Max(0, (DateTime.UtcNow - part.VideoStartUtc).TotalSeconds - part.VideoSeconds);
        Report($"  at {Elapsed:mm\\:ss}: pictures come again, {missing:0.0} s were without; " + (part.HasSound ? "the last picture stays for that time, the sound is complete" : "that time is left out of the video"));
        Notice?.Invoke("The picture is back. " + (part.HasSound ? $"For {missing:0} seconds the video shows the last picture, the sound is complete." : $"{missing:0} seconds are not in the video."), false);
    }

    /// <summary>So many starts in a row without a picture, and the recording is ended. It must never go on for half an hour with nothing in it.</summary>
    private const int MostTries = 6;

    private void GiveUp(Segment? part)
    {
        if (_stopping || _gaveUp) return;
        _gaveUpAt = Elapsed;
        _gaveUp = true;
        Report($"  at {Elapsed:mm\\:ss}: GAVE UP after {MostTries} tries. The recording ends here and everything until now is saved.");
        SaveReport();
        GaveUp?.Invoke("The screen could not be recorded any more, so the recording was stopped. Everything until then is saved.");
    }
    private bool _gaveUp;
    private TimeSpan _gaveUpAt;
    /// <summary>The last way to capture that gave pictures for a while in this recording.</summary>
    private (CaptureMethod Method, bool Plain)? _proven;
    private int _endedInARow;

    /// <summary>
    /// Starts a new part and ends the old one in the moment in which the new one has its first picture. Until then the old part goes on
    /// recording the sound, so no word is lost.
    /// </summary>
    /// <param name="running">The old part still records pictures. If the new one does not start, it simply goes on.</param>
    private async Task<bool> ReplaceAsync(Segment old, bool running)
    {
        if (!running) await KillAsync(old); // it holds the graphics chip
        for (int attempt = 1; !_stopping && !_giveUp; attempt++)
        {
            // While the PC is locked nothing can be captured. That is no error, and it may take an hour.
            if (!running && SystemInterop.IsScreenLocked()) { await Task.Delay(500); attempt = 0; continue; }
            try
            {
                var next = await StartWorkingPartAsync();
                old.Duration = Positive(next.VideoStartUtc - old.VideoStartUtc);
                // Without sound there is nothing to keep from the time without pictures.
                if (!running && !old.HasSound && old.Duration.TotalSeconds > old.VideoSeconds) old.Duration = TimeSpan.FromSeconds(old.VideoSeconds);
                _elapsedBeforeCurrentSegment += old.Duration;
                _segments.Add(old);
                _current = next;
                StopAudio(old, next.VideoStartUtc);
                // Closing the file can take seconds on a busy PC. The new part records already.
                _finishing.Add(FinishAsync(old));
                return true;
            }
            catch (Exception ex)
            {
                if (_stopping || _giveUp) return false;
                Report($"  try {attempt}{(IsWebcamOn ? " with webcam" : "")}, {CaptureCommand.FriendlyName(_method)}, did not work: {Tail(ex.Message).Replace('\n', ' ')}");
                if (running) return false;
                if (attempt >= MostTries) { GiveUp(old); return false; }
                // The webcam must not be the reason that nothing is recorded.
                if (attempt == 3 && IsWebcamOn) { Report("  going on without the webcam"); DropWebcam(); }
                // First back to what already worked in this recording, only then something that was never tried here.
                else if (attempt == 1 && _proven is { } proven && proven != (_method, _settings!.PlainInputs)) (_method, _settings.PlainInputs) = proven;
                else if (attempt >= 2) NextWay(markBad: false);
                for (int i = 0; i < Math.Min(attempt, 4) * 5 && !_stopping && !_giveUp; i++) await Task.Delay(100);
            }
        }
        return false;
    }

    private static TimeSpan Positive(TimeSpan time) => time > TimeSpan.Zero ? time : TimeSpan.Zero;

    private static async Task KillAsync(Segment segment)
    {
        if (segment.Process is not { } process) return;
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        using var limit = new CancellationTokenSource(3000); // one that is stuck in a driver ends later
        try { await process.WaitForExitAsync(limit.Token); } catch { /* goes on without it */ }
        segment.Process = null; // the sound of this part may still be recorded
    }

    /// <summary>What keeps the PC busy, for the report. Only names of programs, and it stays on this PC.</summary>
    private async Task ReportLoadAsync()
    {
        try { Report("    " + await PcFit.LoadAsync()); } catch { /* only information */ }
    }

    /// <summary>
    /// Windows ends screen capture on its own when the PC is locked, the resolution
    /// changes or an administrator prompt appears. Continue in a new segment
    /// instead of silently recording nothing.
    /// </summary>
    private async Task RestartEndedAsync()
    {
        if (DateTime.UtcNow < _nextRestartUtc || SystemInterop.IsScreenLocked() || !TrySwitch()) return;
        try
        {
            if (_current is not { } part) return;
            // While the PC stays locked every try fails, so do not try too often.
            _nextRestartUtc = DateTime.UtcNow.AddSeconds(part.FirstFrameUtc == null ? 3 : 1);
            _endedInARow = part.VideoSeconds > 3 ? 0 : _endedInARow + 1;
            ReportLog(part);
            if (_endedInARow >= MostTries) { await CloseSegmentAsync(); GiveUp(null); return; }
            if (_endedInARow >= 2) NextWay(markBad: false);
            // It never worked with the camera. If it did before, something else is wrong, for example the PC is locked: the webcam stays.
            if (part.Camera != null && part.VideoSeconds > 0) _mixedWebcam = true;
            else if (part.Camera != null && !_mixedWebcam) { Report($"  at {Elapsed:mm\\:ss}: the video did not start with the webcam, going on without it"); DropWebcam(); }
            if (part.FirstFrameUtc != null) Report($"  at {Elapsed:mm\\:ss}: Windows ended the capture, starting it again");
            await CloseSegmentAsync();
            await Task.Delay(500); // give Windows time to bring the desktop back
            if (_stopping) return;
            _current = StartSegment();
            if (part.FirstFrameUtc != null) Notice?.Invoke("Windows interrupted the capture (lock screen, admin prompt or new resolution). Recording continues.", false);
        }
        finally { EndSwitch(); }
    }

    /// <summary>Ends the running part now.</summary>
    private async Task CloseSegmentAsync()
    {
        var segment = _current;
        if (segment == null) return;
        var endedUtc = DateTime.UtcNow;
        try { if (segment.Process is { HasExited: true } process) endedUtc = process.ExitTime.ToUniversalTime(); } catch { /* now */ }
        segment.Duration = Positive(endedUtc - segment.VideoStartUtc);
        _current = null;
        StopAudio(segment, endedUtc);
        await FinishAsync(segment);

        if (!HasVideo(segment) && IsRecording) Report($"  a part of {segment.Duration.TotalSeconds:0.0} s has no picture and was left out");
        if (HasVideo(segment))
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

    private static bool HasVideo(Segment segment) => File.Exists(segment.VideoPath) && new FileInfo(segment.VideoPath).Length > 1000
        && segment.FirstFrameUtc != null && segment.VideoSeconds > 0 && segment.Duration.TotalSeconds > 0.05;

    /// <summary>Closes the file of a part that is no longer the running one.</summary>
    private async Task FinishAsync(Segment segment)
    {
        if (segment.Process is { } process)
        {
            try
            {
                if (!process.HasExited)
                {
                    // "q" asks FFmpeg to finish the MP4 cleanly (writes the index/moov atom).
                    await Task.Run(() => { lock (segment.Boxes) { process.StandardInput.WriteLine("q"); process.StandardInput.Flush(); } });
                }
            }
            catch { /* process may already have exited */ }
            // Pictures that are still waiting are written. But one that hangs is not worth waiting for: the file is complete up to the last seconds.
            Interlocked.Exchange(ref segment.MovedAt, Environment.TickCount64);
            var watch = Stopwatch.StartNew();
            while (true)
            {
                using var turn = new CancellationTokenSource(250);
                try { await process.WaitForExitAsync(turn.Token); break; }
                catch (OperationCanceledException)
                {
                    if (Environment.TickCount64 - Interlocked.Read(ref segment.MovedAt) < 5000 && watch.Elapsed.TotalSeconds < 30) continue;
                    Report($"  the capture did not end by itself and was stopped after {watch.Elapsed.TotalSeconds:0.0} s; the file is complete up to the last 2 seconds");
                    await KillAsync(segment);
                    break;
                }
            }
            process.Dispose();
            segment.Process = null;
        }
        if (segment.Camera is { } pipe)
        {
            if (segment.VideoSeconds > 0) _mixedWebcam = true;
            if (pipe.TimesLate > 0) Report($"  The recording was too busy for the webcam pictures {pipe.TimesLate} time(s), at most {pipe.MostLate:0.0} s; the old ones were left out, the webcam stayed in the video.");
            if (pipe.Longest.Seconds > 1) Report($"  Longest time without a new webcam picture in the video: {pipe.Longest.Seconds:0.0} s, until {TimeSpan.FromSeconds(pipe.Longest.Until):mm\\:ss} of this part");
            pipe.Dispose();
        }
    }

    private static void StopAudio(Segment segment, DateTime endedUtc)
    {
        try { segment.Mic?.Stop(endedUtc - segment.MicStartedUtc); } catch { /* what is there stays */ }
        try { segment.System?.Stop(endedUtc - segment.SystemStartedUtc); } catch { /* what is there stays */ }
        segment.Mic?.Dispose();
        segment.System?.Dispose();
        segment.Mic = segment.System = null;
    }

    private static void Abort(Segment segment)
    {
        try { segment.Process?.Kill(entireProcessTree: true); } catch { /* already gone */ }
        segment.Process = null;
        segment.Camera?.Dispose();
        StopAudio(segment, DateTime.UtcNow);
    }

    private Process? AbortCurrent()
    {
        var segment = _current;
        _current = null;
        var process = segment?.Process;
        if (segment != null) Abort(segment);
        return process;
    }

    /// <summary>Throws away a recording that was cancelled in its first moment.</summary>
    public void Discard()
    {
        _stopping = true;
        StopImproving();
        var process = AbortCurrent();
        IsRecording = false;
        Ffmpeg.HoldExports = false;
        if (_sessionFolder == null) return;
        try { process?.WaitForExit(2000); Directory.Delete(_sessionFolder, recursive: true); } catch { /* leave temp behind */ }
    }

    // ------------------------------------------------------------------- muxing

    /// <summary>
    /// Copies the pictures of all parts one after the other and adds the sound. The sound is joined before it is encoded: each encoded
    /// piece begins with about 20 ms of silence, and after some parts that could be heard.
    /// </summary>
    private async Task JoinAsync(List<ZoomRenderer.Part> pictures, List<string>? sounds, string output, Action<double> progress)
    {
        string List(string name, List<ZoomRenderer.Part> files)
        {
            // The length is given for each part: its picture may end before its sound, and then the last picture has to stay.
            var path = Path.Combine(_sessionFolder!, name);
            File.WriteAllLines(path, files.SelectMany(p => new[]
            {
                $"file '{p.File.Replace("'", "'\\''")}'",
                string.Create(CultureInfo.InvariantCulture, $"duration {p.Seconds:0.######}")
            }).Prepend("ffconcat version 1.0"));
            return $"-f concat -safe 0 -i {Ffmpeg.Quote(path)} ";
        }
        var args = "-hide_banner -loglevel error -nostats -progress pipe:1 -y " + List("pictures.txt", pictures) +
                   // One part: its sound is encoded already, at the same time as the zoom was made.
                   (sounds is { Count: 1 } ? $"-i {Ffmpeg.Quote(sounds[0])} " : sounds != null ? List("sounds.txt", sounds.Select((x, i) => new ZoomRenderer.Part(x, _segments[i].Duration.TotalSeconds)).ToList()) : "") +
                   "-map 0:v -c:v copy " + (sounds != null ? "-map 1:a " + (sounds.Count == 1 ? "-c:a copy " : SoundCodec) : "") + $"-movflags +faststart {Ffmpeg.Quote(output)}";
        var (exit, log) = await Ffmpeg.RunAsync(_ffmpegPath, args, TimeSpan.FromHours(6), default, progress);
        if (exit != 0 || !File.Exists(output))
            throw new InvalidOperationException("Joining the parts failed. Your parts are safe in:\n" + _sessionFolder + "\n\n" + Tail(log));
    }

    private const string SoundCodec = "-c:a aac -b:a 160k -ar 48000 -ac 2 ";

    /// <summary>
    /// The sound of a part, as long as the part. For a recording of one part without zoom the finished video is made in the same step.
    /// </summary>
    private async Task<string> MuxSegmentAsync(Segment segment, int index, Action<double> progress)
    {
        var s = _settings!;
        bool whole = _segments.Count == 1 && _zoomEvents.Count == 0, alone = _segments.Count == 1;
        bool hasMic = segment.MicPath != null && File.Exists(segment.MicPath);
        bool hasSystem = segment.SystemPath != null && File.Exists(segment.SystemPath);

        var output = Path.Combine(_sessionFolder!, $"segment{index}-{(whole ? "final.mp4" : alone ? "sound.m4a" : "sound.wav")}");
        string cleaned = hasMic && s.ClearVoice ? await VoiceCleaner.CleanAsync(_ffmpegPath, segment.MicPath!, segment.Duration.TotalSeconds, _sessionFolder!, part => progress(part * segment.Duration.TotalSeconds * 0.6)) : "";
        var sb = new StringBuilder("-hide_banner -loglevel error -nostats -progress pipe:1 -y ");
        sb.Append($"-i {Ffmpeg.Quote(segment.VideoPath)} "); // for a sound file only its place in the list counts
        if (hasMic) sb.Append(cleaned.Length > 0 ? cleaned : $"-i {Ffmpeg.Quote(segment.MicPath!)} ");
        if (hasSystem) sb.Append($"-i {Ffmpeg.Quote(segment.SystemPath!)} ");

        var filters = new List<string>();
        var labels = new List<string>();
        int inputIndex = 1;
        if (hasMic)
        {
            filters.Add(AudioFilter(inputIndex++, s.MicrophoneVolume, (segment.MicStartedUtc - segment.VideoStartUtc).TotalSeconds, "mic",
                !s.ClearVoice ? "" : cleaned.Length > 0 ? VoiceCleaner.Shape : VoiceCleaner.Prepare(_sessionFolder!)));
            labels.Add("[mic]");
        }
        if (hasSystem)
        {
            filters.Add(AudioFilter(inputIndex++, s.SystemVolume, (segment.SystemStartedUtc - segment.VideoStartUtc).TotalSeconds, "sys"));
            labels.Add("[sys]");
        }
        // Silent if nothing was recorded: every part has to have a sound of its own length.
        if (labels.Count == 0)
        {
            filters.Add("anullsrc=r=48000:cl=stereo[none]");
            labels.Add("[none]");
        }

        // Silence up to the end of the video and not a moment more: endless padding could keep FFmpeg busy long after the end.
        string pad = string.Create(CultureInfo.InvariantCulture, $"apad=whole_dur={segment.Duration.TotalSeconds:0.######}");
        if (labels.Count == 2)
            filters.Add($"{labels[0]}{labels[1]}amix=inputs=2:duration=longest:dropout_transition=0:normalize=0,{pad}[aout]");
        else
            filters.Add($"{labels[0]}{pad}[aout]");

        sb.Append($"-filter_complex \"{string.Join(";", filters)}\" ");
        sb.Append((whole ? "-map 0:v -c:v copy " : "") + "-map \"[aout]\" " + (whole ? SoundCodec + "-movflags +faststart " : alone ? SoundCodec : "-c:a pcm_s16le -ar 48000 -ac 2 -rf64 auto "));
        sb.Append(CultureInfo.InvariantCulture, $"-t {segment.Duration.TotalSeconds:0.######} {Ffmpeg.Quote(output)}");

        var (exit, log) = await Ffmpeg.RunAsync(_ffmpegPath, sb.ToString(), TimeSpan.FromHours(6), default,
            sec => progress(cleaned.Length > 0 ? segment.Duration.TotalSeconds * 0.6 + sec * 0.4 : sec), _sessionFolder);
        if ((exit != 0 || !File.Exists(output)) && s.ClearVoice && hasMic)
        {
            Warning = "The voice could not be cleaned, so it was saved as it was recorded.";
            s.ClearVoice = false;
            return await MuxSegmentAsync(segment, index, progress);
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
        _stopping = true;
        StopImproving();
        Ffmpeg.HoldExports = false;
        AbortCurrent();
        StopCamera();
    }
}

/// <summary>How far the saving is.</summary>
/// <param name="Part">0 to 1, never goes back.</param>
/// <param name="SecondsLeft">Negative while nobody can know it.</param>
public sealed record SaveState(double Part, double SecondsLeft, string Step);

/// <summary>
/// One number for several works that run side by side and one after the other. Each work learns from its own speed how long it still needs, and the
/// PC remembers that speed for the beginning of the next time.
/// </summary>
internal sealed class SaveClock
{
    private readonly Action<SaveState> _tell;
    private readonly Stopwatch _watch = Stopwatch.StartNew();
    private readonly List<Work> _works = new();
    private double _shown;
    private long _toldAt = -1000;

    public SaveClock(Action<SaveState> tell) => _tell = tell;

    public sealed class Work
    {
        public required SaveClock Clock;
        public required string Name, Key;
        public required double Amount, Speed; // seconds of video / seconds of work for one of them
        public bool After;
        private double _begun = -1, _done;
        private bool _ended;

        public double Left
        {
            get
            {
                if (Amount <= 0 || _ended) return 0;
                double needed = Amount * Speed, ran = _begun < 0 ? 0 : Clock._watch.Elapsed.TotalSeconds - _begun, part = Math.Min(1, _done / Amount);
                // The real speed counts more and more; after a tenth only that one.
                if (part > 0) needed += (ran / part - needed) * Math.Min(1, part * 10);
                return Math.Max(0, needed - ran);
            }
        }

        public void Begin() { _begun = Clock._watch.Elapsed.TotalSeconds; Clock.Tell(); }
        public void At(double seconds) { if (seconds > _done) _done = seconds; Clock.Tell(); }
        public void End()
        {
            if (Amount > 5) StartCache.Set("speed", Key, ((Clock._watch.Elapsed.TotalSeconds - _begun) / Amount).ToString("0.####", CultureInfo.InvariantCulture));
            _ended = true;
            Clock.Tell();
        }
    }

    /// <param name="after">Begins when the others are finished.</param>
    public Work Add(string name, string key, double speed, double amount, bool after = false)
    {
        if (double.TryParse(StartCache.Get("speed", key), NumberStyles.Float, CultureInfo.InvariantCulture, out var known) && known > 0) speed = known;
        var work = new Work { Clock = this, Name = name, Key = key, Speed = speed, Amount = amount, After = after };
        _works.Add(work);
        return work;
    }

    private void Tell()
    {
        SaveState state;
        lock (_works)
        {
            if (_watch.ElapsedMilliseconds - _toldAt < 150) return;
            _toldAt = _watch.ElapsedMilliseconds;
            var longest = _works.Where(w => !w.After).MaxBy(w => w.Left);
            double side = longest?.Left ?? 0, left = side + _works.Where(w => w.After).Sum(w => w.Left), ran = _watch.Elapsed.TotalSeconds;
            _shown = Math.Max(_shown, Math.Min(0.99, ran / Math.Max(0.1, ran + left)));
            state = new SaveState(_shown, ran < 1.5 ? -1 : left, side > 0 ? longest!.Name : _works.Find(w => w.After)?.Name ?? "");
        }
        _tell(state);
    }
}

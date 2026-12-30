using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// Recording engine. Video is captured by FFmpeg (gdigrab) and encoded with
/// the probed hardware/software H.264 encoder; microphone and system audio
/// are captured by NAudio to WAV files and mixed in at the end.
///
/// Pause works by closing the current segment and starting a new one on
/// resume; segments are joined losslessly (stream copy) on stop. A side
/// benefit: if the app or PC crashes mid-recording, finished segments in the
/// session folder are normal playable MP4 files, not one corrupt file.
/// </summary>
public sealed class RecorderEngine : IDisposable
{
    private sealed class Segment
    {
        public required string VideoPath;
        public string? MicPath;
        public string? SystemPath;
        public double MicDelaySeconds;
        public double SystemDelaySeconds;
        public TimeSpan Duration;
    }

    private readonly string _ffmpegPath;
    private RecordingSettings? _settings;
    private RecordingSettings? _segmentSettings; // differs from _settings while zoomed in
    private Rectangle _zoomArea;
    private string? _sessionFolder;
    private readonly List<Segment> _segments = new();

    private Process? _videoProcess;
    private AudioTrackRecorder? _mic;
    private AudioTrackRecorder? _system;
    private Segment? _current;
    private DateTime _segmentVideoStartedUtc;
    private readonly StringBuilder _ffmpegLog = new();

    public bool IsRecording { get; private set; }
    public bool IsPaused { get; private set; }
    public bool IsZoomed { get; private set; }
    public bool IsWebcamOn { get; private set; }
    private bool _useDesktopDuplication;
    private bool _useGpuQsvChain;
    public string CaptureMethod => _useGpuQsvChain ? "GPU (Desktop Duplication + Quick Sync)"
        : _useDesktopDuplication ? "GPU capture + CPU scale" : "GDI capture";
    public float MicLevel => _mic?.PeakLevel ?? 0;
    public float SystemLevel => _system?.PeakLevel ?? 0;
    public TimeSpan Elapsed => _elapsedBeforeCurrentSegment +
        (IsRecording && !IsPaused ? DateTime.UtcNow - _segmentVideoStartedUtc : TimeSpan.Zero);
    private TimeSpan _elapsedBeforeCurrentSegment = TimeSpan.Zero;

    public RecorderEngine(string ffmpegPath) => _ffmpegPath = ffmpegPath;

    public async Task StartAsync(RecordingSettings settings)
    {
        if (IsRecording) throw new InvalidOperationException("Already recording.");
        _settings = settings;
        settings.Encoder ??= await Ffmpeg.ProbeEncoderAsync(_ffmpegPath)
            ?? throw new InvalidOperationException(
                "No H.264 encoder worked on this PC. Please check that FFmpeg is the bundled LGPL build.");

        _useDesktopDuplication = settings.Kind is CaptureKind.Monitor or CaptureKind.Region
            && await Ffmpeg.ProbeDesktopDuplicationAsync(_ffmpegPath);
        _useGpuQsvChain = _useDesktopDuplication
            && settings.Kind == CaptureKind.Monitor
            && settings.Encoder == "h264_qsv"
            && !settings.WebcamEnabled
            && await Ffmpeg.ProbeGpuQsvChainAsync(_ffmpegPath);

        Directory.CreateDirectory(settings.OutputFolder);
        _sessionFolder = Path.Combine(settings.OutputFolder, ".apna-temp",
            "session-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(_sessionFolder);
        _segments.Clear();
        _elapsedBeforeCurrentSegment = TimeSpan.Zero;
        _segmentSettings = settings;
        IsZoomed = false;
        IsWebcamOn = settings.WebcamEnabled && !string.IsNullOrEmpty(settings.WebcamDeviceName);

        StartSegment();
        // Fail fast: if FFmpeg died instantly (bad device/option), say so now
        // instead of showing a running timer over an empty recording.
        await Task.Delay(900);
        if (_videoProcess is { HasExited: true })
        {
            string log;
            lock (_ffmpegLog) log = _ffmpegLog.ToString();
            _mic?.Dispose(); _system?.Dispose(); _mic = null; _system = null;
            _current = null;
            throw new InvalidOperationException("Recording could not start.\n\n" + Tail(log));
        }
        IsRecording = true;
        IsPaused = false;
    }

    public async Task PauseAsync()
    {
        if (!IsRecording || IsPaused) return;
        await CloseSegmentAsync();
        IsPaused = true;
    }

    public void Resume()
    {
        if (!IsRecording || !IsPaused) return;
        StartSegment();
        IsPaused = false;
    }

    /// <summary>
    /// Zoom in on the area around the mouse (big screens: viewers can read
    /// small text), or zoom back out to the full area. Uses the segment
    /// model: the current segment closes and a new one starts capturing the
    /// smaller area, scaled up to the same output size, so the joined video
    /// keeps one resolution. There is a brief (~1s) switch moment; smooth
    /// animated zoom arrives with the Stage 3 capture engine.
    /// </summary>
    public async Task ToggleZoomAsync(Point mousePosition)
    {
        if (!IsRecording || IsPaused || _settings == null) return;
        if (_settings.Kind == CaptureKind.Window)
            throw new InvalidOperationException(
                "Zoom works with monitor / all-monitors / area recording. For a window, record its monitor instead.");

        await CloseSegmentAsync();
        if (IsZoomed)
        {
            _segmentSettings = _settings;
            IsZoomed = false;
        }
        else
        {
            _zoomArea = ZoomAreaAround(mousePosition, _settings.ZoomFactor);
            _segmentSettings = ZoomSettings(_zoomArea);
            IsZoomed = true;
        }
        StartSegment();
    }

    /// <summary>
    /// While zoomed in with follow enabled: if the mouse leaves the zoom
    /// area, re-center the zoom on it so viewers never lose the cursor.
    /// Returns true when a re-center happened.
    /// </summary>
    public async Task<bool> RecenterZoomIfMouseOutsideAsync(Point mousePosition)
    {
        if (!IsRecording || IsPaused || !IsZoomed || _settings == null) return false;
        var margin = new Rectangle(
            _zoomArea.X - _zoomArea.Width / 4, _zoomArea.Y - _zoomArea.Height / 4,
            _zoomArea.Width * 3 / 2, _zoomArea.Height * 3 / 2);
        if (margin.Contains(mousePosition)) return false;

        await CloseSegmentAsync();
        _zoomArea = ZoomAreaAround(mousePosition, _settings.ZoomFactor);
        _segmentSettings = ZoomSettings(_zoomArea);
        StartSegment();
        return true;
    }

    /// <summary>Turn the webcam picture-in-picture on/off mid-recording
    /// (segment switch, same as zoom).</summary>
    public async Task ToggleWebcamAsync()
    {
        if (!IsRecording || IsPaused || _settings == null) return;
        if (string.IsNullOrEmpty(_settings.WebcamDeviceName))
            throw new InvalidOperationException("No webcam detected on this PC.");
        await CloseSegmentAsync();
        IsWebcamOn = !IsWebcamOn;
        StartSegment();
    }

    private RecordingSettings ZoomSettings(Rectangle area)
    {
        var zoomed = _settings!.Clone();
        zoomed.Kind = CaptureKind.Region;
        zoomed.Area = area;
        // SourceSize stays the full-area size: the zoomed picture is scaled
        // up to the same output canvas as the rest of the video.
        return zoomed;
    }

    private Rectangle ZoomAreaAround(Point mouse, double factor)
    {
        var full = _settings!.Area;
        int width = Even((int)Math.Round(full.Width / Math.Max(1.1, factor)));
        int height = Even((int)Math.Round(full.Height / Math.Max(1.1, factor)));
        int x = Math.Clamp(mouse.X - width / 2, full.X, full.Right - width);
        int y = Math.Clamp(mouse.Y - height / 2, full.Y, full.Bottom - height);
        return new Rectangle(x, y, width, height);
    }

    /// <summary>Stops, joins segments, mixes audio. Returns the final MP4 path.</summary>
    public async Task<string> StopAsync()
    {
        if (!IsRecording || _settings == null) throw new InvalidOperationException("Not recording.");
        if (!IsPaused) await CloseSegmentAsync();
        IsRecording = false;
        IsPaused = false;
        if (_segments.Count == 0)
            throw new InvalidOperationException("Nothing was recorded, so there is no video to save.");

        var stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        var finalPath = Path.Combine(_settings.OutputFolder, $"Recording {stamp}.mp4");
        int suffix = 1;
        while (File.Exists(finalPath))
            finalPath = Path.Combine(_settings.OutputFolder, $"Recording {stamp} ({++suffix}).mp4");

        // 1) Mix audio into each segment (video stream copied, no quality loss).
        var finished = new List<string>();
        for (int i = 0; i < _segments.Count; i++)
            finished.Add(await MuxSegmentAsync(_segments[i], i));

        // 2) One segment: just move it. Several: join with stream copy.
        if (finished.Count == 1)
        {
            File.Move(finished[0], finalPath);
        }
        else
        {
            var listPath = Path.Combine(_sessionFolder!, "concat.txt");
            await File.WriteAllLinesAsync(listPath,
                finished.Select(p => $"file '{p.Replace("'", "'\\''")}'"));
            var args = $"-hide_banner -loglevel error -y -f concat -safe 0 -i {Ffmpeg.Quote(listPath)} " +
                       $"-c copy -movflags +faststart {Ffmpeg.Quote(finalPath)}";
            var (exit, output) = await Ffmpeg.RunAsync(_ffmpegPath, args, TimeSpan.FromMinutes(10));
            if (exit != 0 || !File.Exists(finalPath))
                throw new InvalidOperationException(
                    "Joining the paused parts failed. Your parts are safe in:\n" + _sessionFolder + "\n\n" + Tail(output));
        }

        try { Directory.Delete(_sessionFolder!, recursive: true); } catch { /* leave temp behind */ }
        return finalPath;
    }

    // ---------------------------------------------------------------- segments

    private void StartSegment()
    {
        var s = _segmentSettings ?? _settings!;
        s.WebcamEnabled = IsWebcamOn;
        int index = _segments.Count;
        _current = new Segment
        {
            VideoPath = Path.Combine(_sessionFolder!, $"segment{index}-video.mp4")
        };

        var args = BuildCaptureArgs(s, _current.VideoPath);
        _videoProcess = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpegPath, args, redirectInput: true) };
        _videoProcess.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            lock (_ffmpegLog) { _ffmpegLog.AppendLine(e.Data); if (_ffmpegLog.Length > 20000) _ffmpegLog.Remove(0, 10000); }
        };
        _segmentVideoStartedUtc = DateTime.UtcNow;
        _videoProcess.Start();
        try { _videoProcess.PriorityClass = ProcessPriorityClass.Normal; } catch { /* keep default */ }
        _videoProcess.BeginErrorReadLine();
        _videoProcess.BeginOutputReadLine();

        // Audio starts a moment after video; the offset is measured and
        // corrected with adelay during mixing, so lip-sync stays right.
        if (s.RecordMicrophone)
        {
            _current.MicPath = Path.Combine(_sessionFolder!, $"segment{index}-mic.wav");
            _mic = AudioTrackRecorder.StartMicrophone(s.MicrophoneDeviceId, _current.MicPath);
            _current.MicDelaySeconds = Math.Max(0, (_mic.StartedAtUtc - _segmentVideoStartedUtc).TotalSeconds);
        }
        if (s.RecordSystemAudio)
        {
            _current.SystemPath = Path.Combine(_sessionFolder!, $"segment{index}-system.wav");
            _system = AudioTrackRecorder.StartSystemAudio(s.SystemDeviceId, _current.SystemPath);
            _current.SystemDelaySeconds = Math.Max(0, (_system.StartedAtUtc - _segmentVideoStartedUtc).TotalSeconds);
        }
    }

    private async Task CloseSegmentAsync()
    {
        var segment = _current;
        if (segment == null) return;
        _current = null;
        segment.Duration = DateTime.UtcNow - _segmentVideoStartedUtc;
        _elapsedBeforeCurrentSegment += segment.Duration;

        // "q" asks FFmpeg to finish the MP4 cleanly (writes the index/moov atom).
        var process = _videoProcess;
        _videoProcess = null;
        if (process != null)
        {
            try
            {
                if (!process.HasExited)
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

        _mic?.Stop(segment.Duration);
        _system?.Stop(segment.Duration);
        _mic?.Dispose();
        _system?.Dispose();
        _mic = null;
        _system = null;

        if (File.Exists(segment.VideoPath) && new FileInfo(segment.VideoPath).Length > 0)
        {
            _segments.Add(segment);
        }
        else if (_segments.Count == 0)
        {
            // Nothing recorded at all: tell the user why, with FFmpeg's words.
            string log;
            lock (_ffmpegLog) log = _ffmpegLog.ToString();
            throw new InvalidOperationException(
                "Video capture did not start. If you picked a window, make sure it is still open.\n\n" + Tail(log));
        }
        // Otherwise: a later segment failed (e.g. zoom/webcam switch) -
        // keep the good segments so Stop still saves the recording.
    }

    private string BuildCaptureArgs(RecordingSettings s, string outputPath)
    {
        var sb = new StringBuilder();
        sb.Append("-hide_banner -loglevel error -y ");
        bool gpuChain = _useGpuQsvChain && s.Kind == CaptureKind.Monitor && !s.WebcamEnabled;
        if (gpuChain) sb.Append("-init_hw_device qsv=qs ");

        // Fast path: Desktop Duplication (GPU) - smooth mouse, low CPU.
        // Fallback: GDI capture for windows / all-monitors / old PCs.
        bool dda = _useDesktopDuplication && s.Kind is CaptureKind.Monitor or CaptureKind.Region;
        string crop = "";
        if (dda)
        {
            sb.Append(CultureInfo.InvariantCulture,
                $"-f lavfi -i \"ddagrab=output_idx={s.MonitorIndex}:framerate={s.Fps}:" +
                $"draw_mouse={(s.RecordCursor ? 1 : 0)}\" ");
            if (s.Kind == CaptureKind.Region)
            {
                // Crop inside the monitor picture (offsets relative to it).
                var monitor = Screen.AllScreens.ElementAtOrDefault(s.MonitorIndex)?.Bounds
                              ?? Screen.PrimaryScreen!.Bounds;
                int cx = Math.Max(0, s.Area.X - monitor.X);
                int cy = Math.Max(0, s.Area.Y - monitor.Y);
                crop = $"crop={Even(s.Area.Width)}:{Even(s.Area.Height)}:{cx}:{cy},";
            }
        }
        else
        {
            sb.Append("-f gdigrab ");
            sb.Append(CultureInfo.InvariantCulture, $"-framerate {s.Fps} ");
            sb.Append(s.RecordCursor ? "-draw_mouse 1 " : "-draw_mouse 0 ");
            string input;
            if (s.Kind == CaptureKind.Window)
            {
                input = $"hwnd={s.WindowHandle.ToInt64()}";
            }
            else
            {
                sb.Append(CultureInfo.InvariantCulture,
                    $"-offset_x {s.Area.X} -offset_y {s.Area.Y} -video_size {Even(s.Area.Width)}x{Even(s.Area.Height)} ");
                input = "desktop";
            }
            sb.Append($"-i {input} ");
        }

        var (targetW, targetH) = TargetSize(s);
        string screenChain = gpuChain
            ? $"hwmap=derive_device=qsv,scale_qsv=w={targetW}:h={targetH}:format=nv12"
            : (dda ? "hwdownload,format=bgra," + crop : "") +
              $"scale={targetW}:{targetH}:flags=bilinear,format=yuv420p";
        if (s.WebcamEnabled && !string.IsNullOrEmpty(s.WebcamDeviceName))
        {
            // Webcam picture-in-picture, bottom-right corner of the same video.
            sb.Append("-f dshow -video_size 640x360 -framerate 30 ");
            sb.Append($"-i video={Ffmpeg.Quote(s.WebcamDeviceName)} ");
            int camW = Math.Clamp(targetW / 5, 240, 480);
            int camH = Even(camW * 9 / 16);
            sb.Append(CultureInfo.InvariantCulture,
                $"-filter_complex \"[0:v]{screenChain}[bg];" +
                $"[1:v]scale={camW}:{camH}:force_original_aspect_ratio=decrease," +
                $"pad={camW}:{camH}:(ow-iw)/2:(oh-ih)/2,format=yuv420p[cam];" +
                $"[bg][cam]overlay=W-w-16:H-h-16[v]\" -map \"[v]\" ");
        }
        else
        {
            sb.Append($"-vf \"{screenChain}\" ");
        }

        int kbps = Ffmpeg.BitrateKbps(targetW, targetH, s.Fps, s.Quality);
        sb.Append($"-c:v {s.Encoder} {Ffmpeg.PresetArgs(s.Encoder!)} ");
        sb.Append(CultureInfo.InvariantCulture,
            $"-b:v {kbps}k -maxrate {kbps * 3 / 2}k -bufsize {kbps * 2}k -g {s.Fps * 2} ");
        sb.Append("-an ");
        sb.Append(Ffmpeg.Quote(outputPath));
        return sb.ToString();
    }

    private static (int W, int H) TargetSize(RecordingSettings s)
    {
        int w = s.SourceSize.Width, h = s.SourceSize.Height;
        if (w <= 0 || h <= 0) { w = 1920; h = 1080; }
        if (s.MaxHeight > 0 && h > s.MaxHeight)
        {
            w = (int)Math.Round(w * (double)s.MaxHeight / h);
            h = s.MaxHeight;
        }
        return (Even(w), Even(h));
    }

    private static int Even(int v) => Math.Max(2, v - (v % 2));

    // ------------------------------------------------------------------- muxing

    private async Task<string> MuxSegmentAsync(Segment segment, int index)
    {
        var s = _settings!;
        bool hasMic = segment.MicPath != null && File.Exists(segment.MicPath);
        bool hasSystem = segment.SystemPath != null && File.Exists(segment.SystemPath);
        if (!hasMic && !hasSystem) return segment.VideoPath;

        var output = Path.Combine(_sessionFolder!, $"segment{index}-final.mp4");
        var sb = new StringBuilder("-hide_banner -loglevel error -y ");
        sb.Append($"-i {Ffmpeg.Quote(segment.VideoPath)} ");
        if (hasMic) sb.Append($"-i {Ffmpeg.Quote(segment.MicPath!)} ");
        if (hasSystem) sb.Append($"-i {Ffmpeg.Quote(segment.SystemPath!)} ");

        var filters = new List<string>();
        var labels = new List<string>();
        int inputIndex = 1;
        if (hasMic)
        {
            filters.Add(AudioFilter(inputIndex++, s.MicrophoneVolume, segment.MicDelaySeconds, "mic"));
            labels.Add("[mic]");
        }
        if (hasSystem)
        {
            filters.Add(AudioFilter(inputIndex++, s.SystemVolume, segment.SystemDelaySeconds, "sys"));
            labels.Add("[sys]");
        }

        if (labels.Count == 2)
            filters.Add($"{labels[0]}{labels[1]}amix=inputs=2:duration=longest:dropout_transition=0:normalize=0,apad[aout]");
        else
            filters.Add($"{labels[0]}apad[aout]");

        sb.Append($"-filter_complex \"{string.Join(";", filters)}\" ");
        sb.Append("-map 0:v -map \"[aout]\" -c:v copy -c:a aac -b:a 160k -ar 48000 -ac 2 ");
        sb.Append(CultureInfo.InvariantCulture, $"-t {segment.Duration.TotalSeconds:0.###} ");
        sb.Append(Ffmpeg.Quote(output));

        var (exit, log) = await Ffmpeg.RunAsync(_ffmpegPath, sb.ToString(), TimeSpan.FromMinutes(10));
        if (exit != 0 || !File.Exists(output))
            throw new InvalidOperationException("Mixing audio failed. Video parts are safe in:\n" +
                                                _sessionFolder + "\n\n" + Tail(log));
        return output;
    }

    private static string AudioFilter(int input, double volume, double delaySeconds, string label)
    {
        int delayMs = (int)Math.Round(delaySeconds * 1000);
        // aformat forces stereo so adelay always gets two channels (mic may be mono).
        return string.Create(CultureInfo.InvariantCulture,
            $"[{input}:a]aresample=48000,aformat=channel_layouts=stereo,volume={volume:0.00},adelay={delayMs}|{delayMs}[{label}]");
    }

    private static string Tail(string text) =>
        text.Length <= 1500 ? text : text[^1500..];

    public void Dispose()
    {
        try { _videoProcess?.Kill(entireProcessTree: true); } catch { /* ignore */ }
        _mic?.Dispose();
        _system?.Dispose();
    }
}

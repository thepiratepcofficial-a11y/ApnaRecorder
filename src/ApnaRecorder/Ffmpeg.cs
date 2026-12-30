using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>
/// Finds and runs the bundled FFmpeg (LGPL build, shipped as a separate program
/// in the "ffmpeg" folder next to ApnaRecorder.exe) and probes which H.264
/// encoder this PC can actually use.
/// </summary>
public static class Ffmpeg
{
    public static string? Locate()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "ApnaRecorder", "ffmpeg", "ffmpeg.exe")
        };

        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        // Last resort: ffmpeg on PATH.
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var c = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>
    /// Hardware first (NVENC, Quick Sync, AMF, Media Foundation), then software.
    /// libx264 only exists in GPL FFmpeg builds; the bundled LGPL build uses
    /// libopenh264 as the software fallback, so both are probed.
    /// </summary>
    private static readonly string[] EncoderCandidates =
    {
        "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf", "libx264", "libopenh264", "h264_mf_sw"
    };

    public static bool IsHardwareEncoder(string? encoder) =>
        encoder is "h264_nvenc" or "h264_qsv" or "h264_amf" or "h264_mf";

    public static string FriendlyEncoderName(string encoder) => encoder switch
    {
        "h264_nvenc" => "NVIDIA NVENC (hardware)",
        "h264_qsv" => "Intel Quick Sync (hardware)",
        "h264_amf" => "AMD AMF (hardware)",
        "h264_mf" => "Windows Media Foundation (hardware)",
        "libx264" => "x264 (software)",
        "libopenh264" => "OpenH264 (software)",
        "h264_mf_sw" => "Windows Media Foundation (software)",
        _ => encoder
    };

    /// <summary>Test-encodes half a second of black video with each candidate. Returns the first that works.</summary>
    public static async Task<string?> ProbeEncoderAsync(string ffmpegPath, CancellationToken ct = default)
    {
        foreach (var encoder in EncoderCandidates)
        {
            ct.ThrowIfCancellationRequested();
            var args = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r=30 " +
                       $"-t 0.5 -vf format={InputPixelFormat(encoder)} {CodecArgs(encoder)} -f null -";
            var (exitCode, _) = await RunAsync(ffmpegPath, args, TimeSpan.FromSeconds(15), ct);
            if (exitCode == 0) return encoder;
        }
        return null;
    }

    /// <summary>
    /// Bitrate from picture size, frame rate and quality preset, so a 720p
    /// recording is not given a 4K bitrate (small files) and 4K is not starved.
    /// Balanced 1080p30 works out to about 5 Mbps.
    /// </summary>
    public static int BitrateKbps(int width, int height, int fps, QualityPreset quality)
    {
        double bitsPerPixel = quality switch
        {
            QualityPreset.High => 0.22,       // ~13.7 Mbps at 1080p30
            QualityPreset.SmallFile => 0.032, // ~2.0 Mbps at 1080p30
            _ => 0.08                        // ~5.0 Mbps at 1080p30
        };
        double kbps = width * (double)height * fps * bitsPerPixel / 1000.0;
        return (int)Math.Clamp(kbps, 400, 40000);
    }

    /// <summary>
    /// Encoder name plus its speed options. No B-frames: less delay and memory
    /// on small graphics chips, and parts can be cut and joined without trouble.
    /// </summary>
    public static string CodecArgs(string encoder) => encoder switch
    {
        "h264_nvenc" => "-c:v h264_nvenc -preset p4 -bf 0",
        "h264_qsv" => "-c:v h264_qsv -preset veryfast -async_depth 4 -bf 0",
        "h264_amf" => "-c:v h264_amf -quality speed",
        // Without -hw_encoding 1 Media Foundation silently uses its slow software encoder.
        "h264_mf" => "-c:v h264_mf -hw_encoding 1",
        "h264_mf_sw" => "-c:v h264_mf",
        "libx264" => "-c:v libx264 -preset veryfast -bf 0",
        _ => "-c:v " + encoder
    };

    /// <summary>
    /// Picture format the encoder reads directly. Quick Sync only takes NV12:
    /// handing it yuv420p makes FFmpeg convert every frame a second time on the CPU.
    /// </summary>
    public static string InputPixelFormat(string encoder) =>
        encoder is "libx264" or "libopenh264" ? "yuv420p" : "nv12";

    /// <summary>Can the encoder read pictures straight from graphics memory (D3D11)?
    /// Quick Sync is not listed on purpose, see ARCHITECTURE.md.</summary>
    public static bool AcceptsGpuFrames(string encoder) => encoder is "h264_nvenc" or "h264_amf" or "h264_mf";

    public static ProcessStartInfo StartInfo(string ffmpegPath, string arguments, bool redirectInput = false) =>
        new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8 // device names in any language
        };

    /// <summary>Runs FFmpeg to completion, returns exit code and combined output (for error messages).</summary>
    /// <param name="progress">Gets the finished video time in seconds; needs "-progress pipe:1" in the arguments.</param>
    public static async Task<(int ExitCode, string Output)> RunAsync(
        string ffmpegPath, string arguments, TimeSpan timeout, CancellationToken ct = default, Action<double>? progress = null)
    {
        using var process = new Process { StartInfo = StartInfo(ffmpegPath, arguments) };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (progress != null) { if (ProgressSeconds(e.Data) is { } seconds) progress(seconds); }
            else lock (output) output.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };

        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (ct.IsCancellationRequested) throw;
            return (-1, "FFmpeg timed out.\n" + output);
        }
        return (process.ExitCode, output.ToString());
    }

    /// <summary>"out_time_us=1234567" -> 1.234567, anything else -> null.</summary>
    public static double? ProgressSeconds(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal)
        && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) ? us / 1e6 : null;

    /// <summary>Records a handful of frames with exactly the settings of the real recording.</summary>
    public static async Task<(bool Works, string Log)> ProbeCaptureAsync(string ffmpegPath, RecordingSettings settings, CaptureMethod method)
    {
        var file = Path.Combine(Path.GetTempPath(), $"apna-probe-{Guid.NewGuid():N}.mp4");
        try
        {
            var s = settings.Clone();
            s.WebcamEnabled = false;
            var (exit, log) = await RunAsync(ffmpegPath, CaptureCommand.Build(s, method, file, seconds: 0.4),
                TimeSpan.FromSeconds(12), default, _ => { });
            bool ok = exit == 0 && File.Exists(file) && new FileInfo(file).Length > 1000;
            return (ok, log);
        }
        catch (Exception ex) { return (false, ex.Message); }
        finally { try { File.Delete(file); } catch { /* temp file */ } }
    }

    private static readonly Dictionary<string, CaptureMethod> WorkingMethods = new();

    /// <summary>First capture method that works for these settings. Remembered, so only the first start waits for it.</summary>
    public static async Task<CaptureMethod> FindCaptureMethodAsync(string ffmpegPath, RecordingSettings s)
    {
        var candidates = CaptureCommand.Candidates(s);
        if (candidates.Contains(s.PreferredMethod)) // winner of the smoothness test goes first
        {
            candidates.Remove(s.PreferredMethod);
            candidates.Insert(0, s.PreferredMethod);
        }
        var (w, h) = CaptureCommand.TargetSize(s);
        var key = $"{s.Encoder}|{s.Kind}|{s.MonitorIndex}|{s.Area}|{w}x{h}|{s.WebcamEnabled}|{s.PreferredMethod}";
        if (s.Kind != CaptureKind.Window && WorkingMethods.TryGetValue(key, out var known)) return known;
        foreach (var method in candidates)
        {
            if (method == CaptureMethod.Gdi || (await ProbeCaptureAsync(ffmpegPath, s, method)).Works)
                return WorkingMethods[key] = method;
        }
        return CaptureMethod.Gdi;
    }

    public static void ForgetCaptureMethods() => WorkingMethods.Clear();

    // -------------------------------------------------------------- webcams

    /// <summary>Lists webcams through DirectShow (ffmpeg -list_devices).</summary>
    public static async Task<List<string>> ListWebcamsAsync(string ffmpegPath)
    {
        try
        {
            var (_, output) = await RunAsync(ffmpegPath,
                "-hide_banner -list_devices true -f dshow -i dummy", TimeSpan.FromSeconds(15));
            return ParseWebcams(output);
        }
        catch { return new List<string>(); }
    }

    /// <summary>
    /// FFmpeg 5 and newer print one line per device: "Name" (video). The old
    /// "DirectShow video devices" headline is gone, so looking for it finds nothing.
    /// Both styles are understood here.
    /// </summary>
    public static List<string> ParseWebcams(string output)
    {
        var result = new List<string>();
        bool oldVideoSection = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Contains("DirectShow video devices")) { oldVideoSection = true; continue; }
            if (line.Contains("DirectShow audio devices")) { oldVideoSection = false; continue; }
            if (line.Contains("Alternative name")) continue;
            var match = Regex.Match(line, "\"(?<name>.+)\"\\s*(?:\\((?<types>[^()]*)\\))?$");
            if (!match.Success) continue;
            bool isVideo = match.Groups["types"].Success ? match.Groups["types"].Value.Contains("video") : oldVideoSection;
            if (isVideo && !result.Contains(match.Groups["name"].Value)) result.Add(match.Groups["name"].Value);
        }
        return result;
    }

    private static readonly Dictionary<string, string> WebcamOptions = new();

    /// <summary>
    /// Not every webcam offers 640x360 at 30 fps, and asking for a missing size makes
    /// it fail completely. Try common sizes, then the camera's own default.
    /// </summary>
    public static async Task<(string? Options, string Error)> FindWebcamOptionsAsync(string ffmpegPath, string name)
    {
        if (WebcamOptions.TryGetValue(name, out var known)) return (known, "");
        string error = "";
        foreach (var options in new[] { "-video_size 640x360 -framerate 30", "-video_size 640x480 -framerate 30",
                                        "-video_size 1280x720 -framerate 30", "-video_size 640x480", "" })
        {
            var (exit, log) = await RunAsync(ffmpegPath,
                $"-hide_banner -loglevel error -rtbufsize 64M -f dshow {options} -i video={Quote(name)} -frames:v 5 -f null -",
                TimeSpan.FromSeconds(12));
            if (exit == 0) return (WebcamOptions[name] = options, "");
            error = log;
        }
        return (null, error);
    }

    public static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";
}

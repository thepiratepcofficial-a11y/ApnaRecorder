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
            Path.Combine(baseDir, "ffmpeg.exe")
        };

        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        if (StorePackage.IsStore) return null; // only the ffmpeg.exe that Microsoft has checked and signed

        var own = Path.Combine(StorePackage.DataFolder, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(own)) return own;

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

    private static readonly StringBuilder Tests = new();
    private static void Note(string line) { lock (Tests) { if (Tests.Length > 4000) Tests.Clear(); Tests.AppendLine("  " + line); } }

    /// <summary>What was tried since the last report, and how it went.</summary>
    public static string TakeTestNotes() { lock (Tests) { var text = Tests.ToString(); Tests.Clear(); return text; } }

    /// <summary>
    /// Test-encodes half a second of black video with each candidate. Returns the first that works. A busy graphics chip can
    /// refuse once (right after Windows started, or while another program encodes), and that must not mean the slow software
    /// encoder for the whole day. So hardware gets a second chance.
    /// </summary>
    public static async Task<string?> ProbeEncoderAsync(string ffmpegPath, CancellationToken ct = default)
    {
        var first = await ProbeEncodersAsync(ffmpegPath, EncoderCandidates, ct);
        if (first == null || IsHardwareEncoder(first)) return first;
        await Task.Delay(1000, ct);
        return await ProbeEncodersAsync(ffmpegPath, EncoderCandidates.Where(IsHardwareEncoder), ct) ?? first;
    }

    private static async Task<string?> ProbeEncodersAsync(string ffmpegPath, IEnumerable<string> candidates, CancellationToken ct)
    {
        foreach (var encoder in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var args = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r=30 " +
                       $"-t 0.5 -vf format={InputPixelFormat(encoder)} {CodecArgs(encoder)} -f null -";
            var (exitCode, _) = await RunAsync(ffmpegPath, args, TimeSpan.FromSeconds(15), ct);
            Note($"encoder {encoder}: {(exitCode == 0 ? "works" : "not here")}");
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
        string ffmpegPath, string arguments, TimeSpan timeout, CancellationToken ct = default, Action<double>? progress = null, string? folder = null)
    {
        using var process = new Process { StartInfo = StartInfo(ffmpegPath, arguments) };
        if (folder != null && Directory.Exists(folder)) process.StartInfo.WorkingDirectory = folder;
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
            s.WebcamPipeName = null; // same screen command as with a webcam, only without its picture
            var (exit, log) = await RunAsync(ffmpegPath, CaptureCommand.Build(s, method, file, seconds: 0.4),
                TimeSpan.FromSeconds(12), default, _ => { }, folder: Pointers.Folder);
            bool ok = exit == 0 && File.Exists(file) && new FileInfo(file).Length > 1000;
            return (ok, log);
        }
        catch (Exception ex) { return (false, ex.Message); }
        finally { try { File.Delete(file); } catch { /* temp file */ } }
    }

    private static readonly Dictionary<string, CaptureMethod> WorkingMethods = new();

    private static readonly Dictionary<string, bool> PointerFilters = new();

    /// <summary>Does our pointer filter run with exactly these options? (It is missing in other FFmpeg builds.)</summary>
    private static async Task<bool> PointerWorksAsync(string ffmpegPath, RecordingSettings s)
    {
        string filter = Pointers.Filter(s, CaptureMethod.GpuCopy);
        if (PointerFilters.TryGetValue(filter, out bool known)) return known;
        try
        {
            var (exit, _) = await RunAsync(ffmpegPath, $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r={s.Fps} -t 0.2 -vf \"format=nv12,{filter}\" -f null -",
                TimeSpan.FromSeconds(10), folder: Pointers.Folder);
            Note($"even pointer: {(exit == 0 ? "works" : "FAILED")}");
            return PointerFilters[filter] = exit == 0;
        }
        catch (Exception ex) { Note("even pointer: " + ex.Message); return false; }
    }

    /// <summary>Switches back to the pointer of the capture when our filter does not work.</summary>
    public static async Task CheckPointerAsync(string ffmpegPath, RecordingSettings s)
    {
        if (s.RecordCursor && s.EvenPointer) s.EvenPointer = await PointerWorksAsync(ffmpegPath, s);
    }

    /// <summary>
    /// First capture method that works for these settings. The best one is remembered, so only the first start waits for it.
    /// A slower one is never remembered: a fast method can fail once (another program is just using it, or Windows shows an
    /// administrator prompt), and then the next recording should be fast again.
    /// </summary>
    public static async Task<CaptureMethod> FindCaptureMethodAsync(string ffmpegPath, RecordingSettings s)
    {
        await CheckPointerAsync(ffmpegPath, s);
        var candidates = CaptureCommand.Candidates(s);
        // Winner of the smoothness test goes first, but only among the light methods.
        if (candidates.Contains(s.PreferredMethod) && s.PreferredMethod is (CaptureMethod.GpuDirect or CaptureMethod.GpuCopy or CaptureMethod.WgcCopy) && candidates.Remove(s.PreferredMethod))
            candidates.Insert(0, s.PreferredMethod);
        var (w, h) = CaptureCommand.TargetSize(s);
        var key = $"{s.Encoder}|{s.Kind}|{s.MonitorAdapter}|{s.MonitorIndex}|{s.Area}|{w}x{h}|{s.WebcamEnabled}|{s.PreferredMethod}|{s.RecordCursor && s.EvenPointer}|{CaptureCommand.PointerInPicture}";
        if (s.Kind != CaptureKind.Window && WorkingMethods.TryGetValue(key, out var known)) return known;
        foreach (var method in candidates)
        {
            if (method == CaptureMethod.Gdi) break;
            for (int attempt = 1; attempt <= 2; attempt++)
            {
                var (works, log) = await ProbeCaptureAsync(ffmpegPath, s, method);
                Note($"{CaptureCommand.FriendlyName(method)}: {(works ? "works" : "failed, " + (log.Trim().Split('\n').LastOrDefault() ?? "").Trim())}");
                if (works)
                {
                    if (method == candidates[0]) WorkingMethods[key] = method;
                    return method;
                }
                if (attempt == 1) await Task.Delay(400);
            }
        }
        return CaptureMethod.Gdi;
    }

    public static void ForgetCaptureMethods() { WorkingMethods.Clear(); PointerFilters.Clear(); }

    public static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";
}

using System.Diagnostics;
using System.Text;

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
        "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf", "libx264", "libopenh264"
    };

    public static string FriendlyEncoderName(string encoder) => encoder switch
    {
        "h264_nvenc" => "NVIDIA NVENC (hardware)",
        "h264_qsv" => "Intel Quick Sync (hardware)",
        "h264_amf" => "AMD AMF (hardware)",
        "h264_mf" => "Windows Media Foundation (hardware)",
        "libx264" => "x264 (software)",
        "libopenh264" => "OpenH264 (software)",
        _ => encoder
    };

    /// <summary>Test-encodes half a second of black video with each candidate. Returns the first that works.</summary>
    public static async Task<string?> ProbeEncoderAsync(string ffmpegPath, CancellationToken ct = default)
    {
        foreach (var encoder in EncoderCandidates)
        {
            ct.ThrowIfCancellationRequested();
            var args = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r=30 " +
                       $"-t 0.5 -c:v {encoder} -pix_fmt yuv420p -f null -";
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

    /// <summary>Speed preset name differs per encoder; empty = encoder default.</summary>
    public static string PresetArgs(string encoder) => encoder switch
    {
        "h264_nvenc" => "-preset p4",
        "h264_qsv" => "-preset veryfast",
        "h264_amf" => "-quality speed",
        "libx264" => "-preset veryfast",
        _ => ""
    };

    public static ProcessStartInfo StartInfo(string ffmpegPath, string arguments, bool redirectInput = false) =>
        new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

    /// <summary>Runs FFmpeg to completion, returns exit code and combined output (for error messages).</summary>
    public static async Task<(int ExitCode, string Output)> RunAsync(
        string ffmpegPath, string arguments, TimeSpan timeout, CancellationToken ct = default)
    {
        using var process = new Process { StartInfo = StartInfo(ffmpegPath, arguments) };
        var output = new StringBuilder();
        process.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };

        process.Start();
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

    /// <summary>
    /// Desktop Duplication (ddagrab) captures on the GPU - far smoother mouse
    /// and far less CPU than GDI capture. Probe one frame to see if this PC
    /// and FFmpeg build support it; otherwise the engine falls back to gdigrab.
    /// </summary>
    public static async Task<bool> ProbeDesktopDuplicationAsync(string ffmpegPath)
    {
        try
        {
            var (exitCode, _) = await RunAsync(ffmpegPath,
                "-hide_banner -loglevel error -f lavfi -i ddagrab=output_idx=0:framerate=30 " +
                "-frames:v 1 -vf hwdownload,format=bgra -f null -",
                TimeSpan.FromSeconds(15));
            return exitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>
    /// Can frames stay on the GPU from Desktop Duplication straight into
    /// Quick Sync (hwmap + scale_qsv), avoiding the CPU hwdownload + scale +
    /// format conversion that makes the mouse cut-cut on weak iGPUs?
    /// </summary>
    public static async Task<bool> ProbeGpuQsvChainAsync(string ffmpegPath)
    {
        try
        {
            var (exitCode, _) = await RunAsync(ffmpegPath,
                "-hide_banner -loglevel error -init_hw_device qsv=qs " +
                "-f lavfi -i ddagrab=output_idx=0:framerate=30 " +
                "-frames:v 5 -vf \"hwmap=derive_device=qsv,scale_qsv=w=1280:h=720:format=nv12\" " +
                "-c:v h264_qsv -f null -",
                TimeSpan.FromSeconds(20));
            return exitCode == 0;
        }
        catch { return false; }
    }

    /// <summary>Lists webcams through DirectShow (ffmpeg -list_devices).</summary>
    public static async Task<List<string>> ListWebcamsAsync(string ffmpegPath)
    {
        var result = new List<string>();
        try
        {
            var (_, output) = await RunAsync(ffmpegPath,
                "-hide_banner -list_devices true -f dshow -i dummy", TimeSpan.FromSeconds(15));
            bool inVideo = false;
            foreach (var raw in output.Split('\n'))
            {
                var line = raw.Trim();
                if (line.Contains("DirectShow video devices")) { inVideo = true; continue; }
                if (line.Contains("DirectShow audio devices")) break;
                if (!inVideo) continue;
                int first = line.IndexOf('"'), last = line.LastIndexOf('"');
                if (first >= 0 && last > first && !line.Contains("Alternative name"))
                    result.Add(line.Substring(first + 1, last - first - 1));
            }
        }
        catch { /* no webcam / dshow unavailable: empty list */ }
        return result;
    }

    public static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";
}

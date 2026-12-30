using System.Runtime.InteropServices;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// "Check my PC": detects Windows version, CPU, RAM, monitors, encoder,
/// capture method and audio/webcam devices, then says plainly whether this
/// PC is supported and which settings to use on it.
/// </summary>
public static class SystemCheck
{
    public sealed record Result(string Report, int QualityIndex, int FpsIndex, int ResolutionIndex);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    private static double TotalRamGb()
    {
        var status = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        return GlobalMemoryStatusEx(ref status) ? status.ullTotalPhys / 1073741824.0 : 0;
    }

    public static async Task<Result> RunAsync(
        string? ffmpegPath, string encoderLabel, bool encoderIsHardware,
        int micCount, int speakerCount, int webcamCount)
    {
        var sb = new StringBuilder();
        var os = Environment.OSVersion.Version;
        bool windowsOk = os.Major >= 10;
        sb.AppendLine($"Windows: {os} {(windowsOk ? "✔ supported" : "✘ needs Windows 10 or 11")}");
        sb.AppendLine($"CPU cores: {Environment.ProcessorCount}");
        double ram = TotalRamGb();
        sb.AppendLine(ram > 0 ? $"RAM: {ram:0.#} GB" : "RAM: could not detect");

        foreach (var screen in Screen.AllScreens)
            sb.AppendLine($"Monitor: {screen.Bounds.Width}x{screen.Bounds.Height}" +
                          (screen.Primary ? " (main)" : ""));

        sb.AppendLine($"Video encoder: {encoderLabel}");
        string capture = "GDI capture (slower)";
        bool gpuChain = false;
        if (ffmpegPath is not null && await Ffmpeg.ProbeDesktopDuplicationAsync(ffmpegPath))
        {
            capture = "GPU capture (Desktop Duplication)";
            if (encoderLabel.Contains("Quick Sync"))
            {
                gpuChain = await Ffmpeg.ProbeGpuQsvChainAsync(ffmpegPath);
                if (gpuChain) capture = "GPU capture + Quick Sync (fastest, smoothest)";
            }
        }
        sb.AppendLine($"Capture method: {capture}");
        sb.AppendLine($"Microphones found: {micCount}");
        sb.AppendLine($"Speakers / system audio found: {speakerCount}");
        sb.AppendLine($"Webcams found: {webcamCount}");
        sb.AppendLine();

        // Recommendation tiers for this class of hardware.
        int quality, fps, resolution;
        string verdict;
        if (!windowsOk)
        {
            verdict = "✘ This PC is NOT supported (Windows 10/11 needed).";
            quality = 1; fps = 2; resolution = 1;
        }
        else if (encoderIsHardware && gpuChain && ram >= 7)
        {
            verdict = "✔ Supported. Hardware encoding + GPU capture: smooth recording expected.";
            quality = 1; fps = 2; resolution = 1; // Balanced, 30 fps, up to 1080p
        }
        else if (encoderIsHardware && ram >= 4)
        {
            verdict = "✔ Supported. Use Balanced quality at 30 fps for smoothness; " +
                      "High + 60 fps will lag on this PC.";
            quality = 1; fps = 2; resolution = 2; // Balanced, 30 fps, up to 720p
        }
        else
        {
            verdict = "⚠ Weak PC: no hardware encoder found. Use Small file quality, " +
                      "24 fps, 720p, and close other apps while recording.";
            quality = 2; fps = 1; resolution = 2;
        }
        sb.AppendLine(verdict);
        sb.AppendLine();
        sb.AppendLine("Recommended settings for this PC are ready to apply.");
        return new Result(sb.ToString(), quality, fps, resolution);
    }
}

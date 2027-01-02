using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;

namespace ApnaRecorder;

/// <summary>
/// How many pictures per second this PC can really record. A PC that is asked for too much does not just record a jerky video: it falls
/// behind more and more until no new picture comes at all. So the limit is known before the start, from the last recording that was too
/// slow, from "Check my PC", or from the way the screen is captured.
/// </summary>
public static class PcFit
{
    /// <summary>A processor with 4 threads or fewer: recording, webcam and the programs of the user need all of it.</summary>
    public static bool Small { get; set; } = Environment.ProcessorCount <= 4;

    /// <summary>The next lower number of pictures per second, null = there is none that would still be a video.</summary>
    public static int? Lower(int fps) => fps > 30 ? 30 : fps > 20 ? 20 : fps > 15 ? 15 : null;

    private const int RememberDays = 14; // drivers and habits change, so it is tried again some day

    private static string Key(RecordingSettings s, CaptureMethod method, bool webcam)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        return $"{method} {w}x{h}{(webcam ? " webcam" : "")}";
    }

    private static int Today => (int)(DateTime.UtcNow - DateTime.UnixEpoch).TotalDays;

    private static int? Known(RecordingSettings s, CaptureMethod method, bool webcam) =>
        StartCache.Get("fit", Key(s, method, webcam))?.Split(' ') is { Length: 2 } p && int.TryParse(p[0], out var fps) && int.TryParse(p[1], out var day)
        && Today - day <= RememberDays ? fps : null;

    /// <summary>Measured: so many pictures per second work with this way to capture, more do not.</summary>
    public static void Learn(RecordingSettings s, CaptureMethod method, int fps) => StartCache.Set("fit", Key(s, method, s.WebcamEnabled), $"{fps} {Today}");

    /// <summary>"Check my PC" measures again, so everything that was learned before does not count any more.</summary>
    public static void Forget() => StartCache.Forget("fit");

    /// <summary>
    /// The height to record with: the chosen one, or a smaller one that fits the processor and the encoder. It has to be known before the
    /// webcam starts and stays for the whole recording. 0 = as large as the screen.
    /// </summary>
    public static int Height(RecordingSettings s) => Height(s, Environment.ProcessorCount, !Ffmpeg.IsHardwareEncoder(s.Encoder));

    public static int Height(RecordingSettings s, int threads, bool software)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        double pixels = (double)w * h;
        if (threads > 4) return s.MaxHeight;
        // Without a video encoder in the graphics chip the processor also has to compress every picture.
        if (software && s.Encoder != null && pixels > 1280 * 800) return Math.Min(h, 720);
        return pixels > 1920 * 1200 ? Math.Min(h, 1080) : s.MaxHeight;
    }

    /// <summary>The pictures per second to record with: the chosen ones, or fewer when this PC cannot hold them.</summary>
    public static int Fps(RecordingSettings s, CaptureMethod method)
    {
        int? without = Known(s, method, false), with = s.WebcamEnabled ? Known(s, method, true) : null;
        if (with is { } a && a < s.Fps) return a;
        if (without is { } b) return Math.Min(b, s.Fps);
        // Not measured yet. Without the graphics chip the processor converts or compresses every picture, and a small one cannot do that 60 times a second.
        var (w, h) = CaptureCommand.TargetSize(s);
        bool software = s.Encoder != null && !Ffmpeg.IsHardwareEncoder(s.Encoder);
        bool small = Small;
        if (software && small) return Math.Min(30, s.Fps);
        // GDI at 30 pictures of 1080p takes a third of such a processor, and then every other program is slow.
        if (method == CaptureMethod.Gdi && small && (double)w * h > 1400 * 800) return Math.Min(20, s.Fps);
        bool byProcessor = software || method is CaptureMethod.CpuConvert or CaptureMethod.WgcConvert or CaptureMethod.Gdi;
        double perSecond = (double)w * h * s.Fps;
        bool heavy = byProcessor && perSecond > 1920 * 1080 * (small ? 33.0 : 66.0);
        return heavy && s.Fps > 30 ? 30 : s.Fps;
    }

    // ------------------------------------------------------ what keeps the PC busy

    /// <summary>What an own FFmpeg program is there for, by process number.</summary>
    public static readonly ConcurrentDictionary<int, string> Jobs = new();

    /// <summary>
    /// One line for the report: work of the whole processor in one second and the programs that do most of it.
    /// It is only written into the report on this PC.
    /// </summary>
    public static async Task<string> LoadAsync()
    {
        static Dictionary<int, (string Name, double Seconds)> Look()
        {
            var all = new Dictionary<int, (string, double)>();
            foreach (var p in Process.GetProcesses())
                using (p)
                    try { all[p.Id] = (p.ProcessName, p.TotalProcessorTime.TotalSeconds); } catch { /* a protected program of Windows */ }
            return all;
        }
        var before = await Task.Run(Look);
        var watch = Stopwatch.StartNew();
        double total = await SystemCheck.CpuLoadAsync();
        var after = await Task.Run(Look);
        double unit = watch.Elapsed.TotalSeconds * Environment.ProcessorCount / 100;
        var busy = after.Where(p => before.TryGetValue(p.Key, out var old) && old.Name == p.Value.Name)
            .Select(p => (p.Key, p.Value.Name, Percent: (p.Value.Seconds - before[p.Key].Seconds) / unit))
            .Where(p => p.Percent >= 2 && p.Key != 0).OrderByDescending(p => p.Percent).Take(6)
            .Select(p => string.Create(CultureInfo.InvariantCulture, $"{(Jobs.TryGetValue(p.Key, out var job) ? job : p.Name)} {p.Percent:0} %"));
        return string.Create(CultureInfo.InvariantCulture, $"processor {total:0} % busy: ") + string.Join(", ", busy);
    }
}

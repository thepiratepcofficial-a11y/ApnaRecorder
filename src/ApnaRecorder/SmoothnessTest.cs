using System.Diagnostics;
using System.Globalization;

namespace ApnaRecorder;

/// <summary>
/// Measures instead of guessing: shows a small moving bar, records it for a few
/// seconds with every capture method this PC offers, then counts how many
/// different pictures really ended up in the video.
/// </summary>
public static class SmoothnessTest
{
    public sealed record Result(CaptureMethod Method, double UniquePercent, double CpuPercent)
    {
        public override string ToString() =>
            $"{CaptureCommand.FriendlyName(Method)}: {UniquePercent:0}% of frames captured, CPU {CpuPercent:0}%";
    }

    private const double Seconds = 4;
    private const int BarWindowWidth = 640, BarWindowHeight = 48;

    /// <summary>Tries every capture method. Call on the UI thread, so the bar can move.</summary>
    public static Task<List<Result>> RunAsync(string ffmpeg, RecordingSettings settings, Action<string> status) =>
        RunAsync(ffmpeg, settings, CaptureCommand.Candidates(settings), status);

    public static async Task<Result?> RunOneAsync(string ffmpeg, RecordingSettings settings, CaptureMethod method, Action<string> status) =>
        (await RunAsync(ffmpeg, settings, new List<CaptureMethod> { method }, status)).FirstOrDefault();

    private static async Task<List<Result>> RunAsync(string ffmpeg, RecordingSettings settings,
        List<CaptureMethod> methods, Action<string> status)
    {
        var s = settings.Clone();
        s.WebcamEnabled = false;
        await Ffmpeg.CheckPointerAsync(ffmpeg, s); // the test runs the same command as a recording
        var results = new List<Result>();
        var area = Screen.AllScreens.FirstOrDefault(x => x.Bounds == s.MonitorBounds)?.WorkingArea ?? s.MonitorBounds;
        using var bar = new MovingBar { Location = new Point(area.X + 60, area.Y + 60) };
        bar.Show();
        await Task.Delay(400);
        foreach (var method in methods)
        {
            status($"Smoothness test, {s.Fps} fps: {CaptureCommand.FriendlyName(method)}...");
            if (await MeasureAsync(ffmpeg, s, method, bar.Bounds) is { } result) results.Add(result);
        }
        return results;
    }

    /// <summary>
    /// Most frames wins; when it is nearly equal, the one that leaves the CPU alone wins. But Windows Graphics Capture
    /// never has a second mouse pointer in the picture, so another way must be clearly better.
    /// </summary>
    public static Result? Best(List<Result> results)
    {
        if (results.Count == 0) return null;
        double top = results.Max(r => r.UniquePercent), light = results.Min(r => r.CpuPercent);
        if (results.Find(r => r.Method is CaptureMethod.WgcCopy or CaptureMethod.WgcConvert) is { } clean && clean.UniquePercent >= top - 4 && clean.CpuPercent <= light + 12) return clean;
        return results.Where(r => r.UniquePercent >= top - 4).OrderBy(r => r.CpuPercent).First();
    }

    private static async Task<Result?> MeasureAsync(string ffmpeg, RecordingSettings s, CaptureMethod method, Rectangle bar)
    {
        var file = Path.Combine(Path.GetTempPath(), $"apna-smooth-{Guid.NewGuid():N}.mp4");
        try
        {
            using var process = new Process
            {
                StartInfo = Ffmpeg.StartInfo(ffmpeg, CaptureCommand.Build(s, method, file, Seconds))
            };
            if (Directory.Exists(Pointers.Folder)) process.StartInfo.WorkingDirectory = Pointers.Folder;
            process.OutputDataReceived += (_, _) => { };
            process.ErrorDataReceived += (_, _) => { };
            process.Start();
            SystemInterop.DisablePowerThrottling(process);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(Seconds * 5));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                return new Result(method, 0, 100);
            }
            if (process.ExitCode != 0 || !File.Exists(file)) return null;
            double cpu = process.TotalProcessorTime.TotalSeconds / Seconds / Environment.ProcessorCount * 100;
            return new Result(method, await UniqueFramesPercentAsync(ffmpeg, file, s, bar), cpu);
        }
        catch { return null; }
        finally { try { File.Delete(file); } catch { /* temp file */ } }
    }

    private static async Task<double> UniqueFramesPercentAsync(string ffmpeg, string file, RecordingSettings s, Rectangle bar)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        double sx = w / (double)s.Area.Width, sy = h / (double)s.Area.Height;
        int cw = CaptureCommand.Even((int)(bar.Width * sx)), ch = CaptureCommand.Even((int)(bar.Height * sy));
        int cx = CaptureCommand.Even((int)((bar.X - s.Area.X) * sx)), cy = CaptureCommand.Even((int)((bar.Y - s.Area.Y) * sy));
        const int width = 160;
        using var process = new Process
        {
            StartInfo = Ffmpeg.StartInfo(ffmpeg, string.Create(CultureInfo.InvariantCulture,
                $"-hide_banner -loglevel error -i {Ffmpeg.Quote(file)} -vf crop={cw}:{ch}:{cx}:{cy},scale={width}:1:flags=area,format=gray -f rawvideo pipe:1"))
        };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        process.BeginErrorReadLine();
        using var data = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(data);
        await process.WaitForExitAsync();
        return UniquePercent(data.ToArray(), width, (int)(Seconds * s.Fps));
    }

    public static double UniquePercent(byte[] frames, int frameSize, int expected)
    {
        int count = frames.Length / frameSize, unique = count > 0 ? 1 : 0;
        for (int i = 1; i < count; i++)
        {
            int difference = 0;
            for (int x = 0; x < frameSize; x++)
                difference += Math.Abs(frames[i * frameSize + x] - frames[(i - 1) * frameSize + x]);
            if (difference > frameSize * 2) unique++; // more than coding noise
        }
        return Math.Min(100, unique * 100.0 / Math.Max(1, expected));
    }

    /// <summary>White bar running over black; its place depends only on the clock.</summary>
    private sealed class MovingBar : Form
    {
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 5 };
        private readonly Stopwatch _clock = Stopwatch.StartNew();

        public MovingBar()
        {
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            Size = new Size(BarWindowWidth, BarWindowHeight);
            BackColor = Color.Black;
            TopMost = true;
            ShowInTaskbar = false;
            DoubleBuffered = true;
            _timer.Tick += (_, _) => Invalidate();
            _timer.Start();
        }

        protected override bool ShowWithoutActivation => true;

        protected override void OnPaint(PaintEventArgs e)
        {
            int x = (int)(_clock.Elapsed.TotalSeconds * 900 % (Width + 80)) - 80;
            e.Graphics.FillRectangle(Brushes.White, x, 0, 80, Height);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }
}

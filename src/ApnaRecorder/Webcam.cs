using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>A camera, and how each of the two Windows camera systems calls it (null = not listed there).</summary>
public sealed record CameraDevice(string Name, string? DirectShowId, string? MediaFoundationId)
{
    public override string ToString() => Name;
}

/// <summary>One picture format a camera really offers.</summary>
public sealed record CameraMode(string? VideoCodec, string? PixelFormat, int Width, int Height, double MinFps, double MaxFps)
{
    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"{Width}x{Height} {(VideoCodec ?? PixelFormat)?.ToUpperInvariant()} {MaxFps:0.#} fps");

    private string Format => VideoCodec != null ? $"-vcodec {VideoCodec} " : PixelFormat != null ? $"-pixel_format {PixelFormat} " : "";

    /// <summary>
    /// Ways to ask for this mode. The frame rate is only named when the camera offers a
    /// range: for a fixed rate such as 30.00003 even a tiny rounding makes DirectShow refuse the
    /// whole mode, so the camera is left to use its own.
    /// </summary>
    public IEnumerable<string> InputOptions()
    {
        if (MaxFps - MinFps > 1 && MaxFps > 31 && MinFps <= 30) yield return $"{Format}-video_size {Width}x{Height} -framerate 30 ";
        yield return $"{Format}-video_size {Width}x{Height} ";
    }
}

/// <summary>Finds cameras and reads their real formats.</summary>
public static class Cameras
{
    public static async Task<List<CameraDevice>> ListAsync(string ffmpegPath)
    {
        var directShow = Task.Run(async () =>
        {
            try
            {
                var (_, output) = await Ffmpeg.RunAsync(ffmpegPath,
                    "-hide_banner -list_devices true -f dshow -i dummy", TimeSpan.FromSeconds(15));
                return ParseDevices(output);
            }
            catch { return new List<CameraDevice>(); }
        });
        var mediaFoundation = Task.Run(MediaFoundationCamera.List);
        await Task.WhenAny(mediaFoundation, Task.Delay(8000)); // a broken driver may hang
        return Merge(await directShow, mediaFoundation.IsCompletedSuccessfully ? mediaFoundation.Result : new());
    }

    /// <summary>
    /// Current FFmpeg prints one line per device, "Name" (video), then its unique
    /// "Alternative name". Older versions used headlines instead; both are understood.
    /// </summary>
    public static List<CameraDevice> ParseDevices(string output)
    {
        var result = new List<CameraDevice>();
        bool oldVideoSection = false, lastWasVideo = false;
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Contains("DirectShow video devices")) { oldVideoSection = true; continue; }
            if (line.Contains("DirectShow audio devices")) { oldVideoSection = lastWasVideo = false; continue; }
            var alternative = Regex.Match(line, "Alternative name \"(?<id>.+)\"$");
            if (alternative.Success)
            {
                if (lastWasVideo) result[^1] = result[^1] with { DirectShowId = alternative.Groups["id"].Value };
                lastWasVideo = false;
                continue;
            }
            var match = Regex.Match(line, "\"(?<name>.+)\"\\s*(?:\\((?<types>[^()]*)\\))?$");
            if (!match.Success) continue;
            lastWasVideo = match.Groups["types"].Success ? match.Groups["types"].Value.Contains("video") : oldVideoSection;
            var name = match.Groups["name"].Value;
            if (lastWasVideo) result.Add(new CameraDevice(name, name, null));
        }
        return result;
    }

    public static List<CameraDevice> Merge(List<CameraDevice> directShow, List<CameraDevice> mediaFoundation)
    {
        var result = directShow.ToList();
        foreach (var mf in mediaFoundation)
        {
            // The same USB path is part of both names.
            int same = result.FindIndex(d => d.MediaFoundationId == null && d.DirectShowId != null &&
                d.DirectShowId.EndsWith(mf.MediaFoundationId!, StringComparison.OrdinalIgnoreCase));
            if (same < 0) same = result.FindIndex(d => d.MediaFoundationId == null && d.Name == mf.Name);
            if (same >= 0) result[same] = result[same] with { MediaFoundationId = mf.MediaFoundationId };
            else result.Add(mf);
        }
        // Two cameras of the same model: number them, so the user can tell them apart.
        for (int i = 0; i < result.Count; i++)
        {
            int before = result.Take(i).Count(d => d.Name == result[i].Name || d.Name.StartsWith(result[i].Name + " (", StringComparison.Ordinal));
            if (before > 0) result[i] = result[i] with { Name = $"{result[i].Name} ({before + 1})" };
        }
        return result;
    }

    /// <summary>Reads the answer of "-list_options true".</summary>
    public static List<CameraMode> ParseModes(string output)
    {
        var modes = new List<CameraMode>();
        foreach (Match m in Regex.Matches(output,
                     @"(?:vcodec=(?<codec>\S+)|pixel_format=(?<pix>\S+))\s+min s=\d+x\d+ fps=(?<min>[\d.e+]+) max s=(?<w>\d+)x(?<h>\d+) fps=(?<max>[\d.e+]+)"))
        {
            double Number(string name) => double.TryParse(m.Groups[name].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
            var mode = new CameraMode(m.Groups["codec"].Success ? m.Groups["codec"].Value : null,
                m.Groups["pix"].Success ? m.Groups["pix"].Value : null,
                (int)Number("w"), (int)Number("h"), Number("min"), Number("max"));
            if (mode.Width > 0 && mode.Height > 0 && !modes.Contains(mode)) modes.Add(mode);
        }
        return modes;
    }

    /// <summary>Tells the user what to do when a camera does not start.</summary>
    public static string ProblemText(string error)
    {
        if (DeviceHelp.IsBlocked("webcam"))
            return "Windows is blocking the camera. Turn on Settings > Privacy & security > Camera > \"Let desktop apps access your camera\".";
        if (error.Contains("already in use", StringComparison.OrdinalIgnoreCase) || error.Contains("0xC00D3704", StringComparison.OrdinalIgnoreCase))
            return "The camera is used by another app. Close Zoom, Teams, WhatsApp, Camera or the browser tab that uses it.";
        return "The camera gives no picture. Open its cover, close other apps that use it, or plug it in again.";
    }

    /// <summary>
    /// Best mode for a small picture first: fluent, big enough, and not needlessly large,
    /// because every camera pixel costs processor time.
    /// </summary>
    public static List<CameraMode> Ranked(IEnumerable<CameraMode> modes) => modes.OrderBy(Cost).ToList();

    public static double Cost(CameraMode m)
    {
        double cost = m.MaxFps >= 24 ? 0 : m.MaxFps >= 14 ? 40 : 100;           // jerky picture
        if (m.Height < 360) cost += 60 * (360 - m.Height) / 360.0;               // too blurry
        cost += m.Width * (double)m.Height / (1280 * 720) * 10;                  // work for USB and processor
        if (m.Width * 9 != m.Height * 16) cost += 3;                             // 16:9 fills the box without bars
        if (m.MaxFps > 31) cost += 4;                                            // more frames than needed
        if (m.VideoCodec is not (null or "mjpeg")) cost += 30;                   // H.264 cameras start slowly
        return cost;
    }
}

public enum CameraState { Starting, Running, Failed }

/// <summary>
/// Keeps one camera running and always holds its newest picture. Works
/// completely apart from the screen recording: a camera that is slow, busy, broken
/// or pulled out can never stop or delay the video.
///
/// It tries, until pictures arrive: the camera's own DirectShow modes (best first),
/// DirectShow without any wish, then Media Foundation. If all fail it tries
/// again later, for example after another app has let the camera go.
/// </summary>
public sealed class CameraFeed : IDisposable
{
    private readonly string _ffmpeg;
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource<bool> _firstRound = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _worker;
    private volatile byte[]? _latest;

    /// <summary>What worked last time, so the next start is quick.</summary>
    private static readonly Dictionary<string, string> WorkingOptions = new();
    private const string UseMediaFoundation = "mf";

    public CameraDevice Device { get; }
    public Size Size { get; }
    public CameraState State { get; private set; } = CameraState.Starting;
    public string Description { get; private set; } = "";
    public string Error { get; private set; } = "";

    /// <summary>Newest picture, 4 bytes per pixel (blue, green, red, 255). Null while there is none.</summary>
    public byte[]? Latest => _latest;

    public CameraFeed(string ffmpeg, CameraDevice device, Size size)
    {
        _ffmpeg = ffmpeg;
        Device = device;
        Size = size;
        _worker = Task.Run(RunAsync);
    }

    /// <summary>True as soon as the camera delivers; false when everything failed or the time is over.</summary>
    public async Task<bool> WaitForPictureAsync(TimeSpan limit)
    {
        await Task.WhenAny(_firstRound.Task, Task.Delay(limit));
        return State == CameraState.Running;
    }

    private async Task RunAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            bool delivered = false;
            try
            {
                await foreach (var options in WaysToOpenAsync())
                {
                    if (_stop.IsCancellationRequested) return;
                    delivered = options == UseMediaFoundation ? await PlayMediaFoundationAsync() : await PlayDirectShowAsync(options);
                    if (delivered) { lock (WorkingOptions) WorkingOptions[Device.Name] = options; break; }
                }
            }
            catch (Exception ex) { Error = ex.Message; }
            _latest = null;
            if (_stop.IsCancellationRequested) return;
            State = delivered ? CameraState.Starting : CameraState.Failed; // delivered = it ran and then stopped (cable pulled)
            _firstRound.TrySetResult(false);
            try { await Task.Delay(delivered ? 1500 : 8000, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private async IAsyncEnumerable<string> WaysToOpenAsync()
    {
        string? known;
        lock (WorkingOptions) WorkingOptions.TryGetValue(Device.Name, out known);
        if (known != null) yield return known;
        if (Device.DirectShowId != null)
        {
            var (_, text) = await Ffmpeg.RunAsync(_ffmpeg,
                $"-hide_banner -list_options true -f dshow -i video={Ffmpeg.Quote(Device.DirectShowId)}", TimeSpan.FromSeconds(10), _stop.Token);
            foreach (var options in Cameras.Ranked(Cameras.ParseModes(text)).Take(5).SelectMany(m => m.InputOptions()).Append(""))
                if (options != known) yield return options;
        }
        if (Device.MediaFoundationId != null && known != UseMediaFoundation) yield return UseMediaFoundation;
    }

    /// <summary>Runs until the camera stops. False if it never gave a picture.</summary>
    private async Task<bool> PlayDirectShowAsync(string options)
    {
        using var process = new Process
        {
            StartInfo = Ffmpeg.StartInfo(_ffmpeg,
                $"-hide_banner -loglevel error -nostdin -fflags nobuffer -rtbufsize 64M -f dshow {options}-i video={Ffmpeg.Quote(Device.DirectShowId!)} " +
                $"-an -vf scale={Size.Width}:{Size.Height}:force_original_aspect_ratio=decrease:flags=bilinear," +
                $"pad={Size.Width}:{Size.Height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=bgra -fps_mode passthrough -f rawvideo pipe:1")
        };
        var log = new System.Text.StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) if (log.Length < 2000) log.AppendLine(e.Data); };
        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        process.BeginErrorReadLine();
        bool any = false;
        using var watch = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        watch.CancelAfter(TimeSpan.FromSeconds(9)); // some cameras need several seconds to wake up
        using var kill = watch.Token.Register(() => { try { process.Kill(); } catch { /* gone */ } });
        try
        {
            var stream = process.StandardOutput.BaseStream;
            while (true)
            {
                var picture = new byte[Size.Width * Size.Height * 4];
                int got = 0;
                while (got < picture.Length)
                {
                    int read = await stream.ReadAsync(picture.AsMemory(got));
                    if (read <= 0) break;
                    got += read;
                }
                if (got < picture.Length) break;
                watch.CancelAfter(TimeSpan.FromSeconds(6)); // frozen camera: start it again
                any = true;
                Show(picture, "DirectShow" + (options.Length > 0 ? ", " + options.Trim() : ""));
            }
        }
        catch (Exception) { /* process was stopped */ }
        try { if (!process.HasExited) process.Kill(); process.WaitForExit(3000); } catch { /* gone */ }
        if (!any) lock (log) if (log.Length > 0) Error = log.ToString().Trim();
        return any;
    }

    private Task<bool> PlayMediaFoundationAsync()
    {
        // The camera calls block, so they get a thread of their own.
        var done = new TaskCompletionSource<bool>();
        new Thread(() =>
        {
            bool any = false;
            try
            {
                MediaFoundationCamera.Play(Device.MediaFoundationId!, Size, picture =>
                {
                    any = true;
                    Show(picture, "Media Foundation");
                }, () => _stop.IsCancellationRequested);
            }
            catch (Exception ex) { if (!any) Error = "Media Foundation: " + ex.Message; }
            done.TrySetResult(any);
        }) { IsBackground = true, Name = "Camera" }.Start();
        return done.Task;
    }

    private void Show(byte[] picture, string how)
    {
        if (_stop.IsCancellationRequested) return;
        _latest = picture;
        if (State == CameraState.Running) return;
        Description = how;
        Error = "";
        State = CameraState.Running;
        _firstRound.TrySetResult(true);
    }

    /// <summary>Lets the camera go (its light turns off) before returning, so it can be opened again at once.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _latest = null;
        try { _worker.Wait(3000); } catch { /* stopped */ }
    }
}

/// <summary>
/// Hands the camera picture to the recording FFmpeg through a named pipe, 25 times
/// a second by the clock. While there is no camera picture it sends an invisible one, so FFmpeg
/// never waits for the camera.
/// </summary>
public sealed class CameraPipe : IDisposable
{
    public const int Fps = 25;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[] _blank;

    public string Name { get; } = "ApnaRecorder-camera-" + Guid.NewGuid().ToString("N");

    /// <summary>When the camera was visible, in seconds of the video.</summary>
    public List<(double From, double To)> Visible { get; } = new();

    /// <param name="picture">Newest camera picture or null.</param>
    /// <param name="videoStart">Clock time of the first video frame, null while unknown.</param>
    public CameraPipe(Size size, Func<byte[]?> picture, Func<DateTime?> videoStart)
    {
        _blank = new byte[size.Width * size.Height * 4];
        _pipe = new NamedPipeServerStream(Name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, _blank.Length * 2);
        _ = Task.Run(() => FeedAsync(picture, videoStart));
    }

    private async Task FeedAsync(Func<byte[]?> newest, Func<DateTime?> videoStart)
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token);
            // FFmpeg reports the first screen picture before it opens this pipe.
            for (int i = 0; i < 50 && videoStart() == null; i++) await Task.Delay(10, _stop.Token);
            var start = videoStart() ?? DateTime.UtcNow;
            for (long n = 0; ; n++)
            {
                // One picture ahead, so the screen picture never has to wait for this one.
                var wait = start.AddSeconds((n - 1) / (double)Fps) - DateTime.UtcNow;
                if (wait > TimeSpan.Zero) await Task.Delay(wait, _stop.Token);
                var picture = wait < TimeSpan.FromMilliseconds(-300) ? null : newest(); // catching up with the start
                if (picture != null) MarkVisible(n / (double)Fps);
                await _pipe.WriteAsync(picture ?? _blank, _stop.Token);
            }
        }
        catch { /* recording ended, or FFmpeg closed the pipe */ }
    }

    private void MarkVisible(double second)
    {
        lock (Visible)
        {
            double end = second + 1.0 / Fps;
            if (Visible.Count > 0 && second - Visible[^1].To < 0.3) Visible[^1] = (Visible[^1].From, end);
            else Visible.Add((second, end));
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pipe.Dispose();
    }
}

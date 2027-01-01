using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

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
    /// <param name="fps">Frame rate of the recording: more pictures than that are of no use.</param>
    public IEnumerable<string> InputOptions(int fps = 30)
    {
        int wanted = fps >= 50 && MaxFps >= 60 ? 60 : 30;
        if (MaxFps - MinFps > 1 && MaxFps > 31 && MinFps <= wanted) yield return $"{Format}-video_size {Width}x{Height} -framerate {wanted} ";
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
            return "Windows is blocking the camera. Turn on Settings > Privacy & security > Camera > " + DeviceHelp.Switch("camera") + ".";
        if (error.Contains("already in use", StringComparison.OrdinalIgnoreCase) || error.Contains("0xC00D3704", StringComparison.OrdinalIgnoreCase))
            return "The camera is used by another app. Close Zoom, Teams, WhatsApp, Camera or the browser tab that uses it.";
        return "The camera gives no picture. Open its cover, close other apps that use it, or plug it in again.";
    }

    /// <summary>
    /// Best mode for a small picture first: fluent, big enough, and not needlessly large,
    /// because every camera pixel costs processor time.
    /// </summary>
    public static List<CameraMode> Ranked(IEnumerable<CameraMode> modes, int fps = 30) => modes.OrderBy(m => Cost(m, fps)).ToList();

    public static double Cost(CameraMode m, int fps = 30)
    {
        double cost = m.MaxFps >= 24 ? 0 : m.MaxFps >= 14 ? 40 : 100;           // jerky picture
        if (m.Height < 360) cost += 60 * (360 - m.Height) / 360.0;               // too blurry
        cost += m.Width * (double)m.Height / (1280 * 720) * 10;                  // work for USB and processor
        if (m.Width * 9 != m.Height * 16) cost += 3;                             // 16:9 fills the box without bars
        if (fps < 50 && m.MaxFps > 31) cost += 4;                                // more frames than needed
        if (fps >= 50 && m.MaxFps < 50) cost += 6;                               // a 60 fps recording gains from a 60 fps camera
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
    private readonly int _fps;

    // Pictures are written in turn into a few fixed buffers. A picture stays untouched for at least
    // four more pictures, much longer than the pipe or the preview need to copy it.
    private readonly byte[][] _raw, _finished;
    private int _nextRaw, _nextFinished;
    private readonly Size _rawSize;
    private readonly int _reduce;
    // Cameras give wide pictures. For a circle or square a wide picture is read and its middle is used.
    private readonly Size _wide;
    private readonly byte[]? _wideBuffer;
    private CameraOutline? _outline;

    // The background effect runs on a thread of its own and always takes the newest picture: if the PC
    // is too slow for every picture some are left out, but none can queue up and arrive late.
    private readonly AutoResetEvent _effectWork = new(false);
    private volatile byte[]? _waiting;
    private string _how = "";

    private const string UseMediaFoundation = "mf";

    public CameraDevice Device { get; }
    public Size Size { get; }
    public CameraState State { get; private set; } = CameraState.Starting;
    public string Description { get; private set; } = "";
    public string Error { get; private set; } = "";

    /// <summary>Newest picture, 4 bytes per pixel (blue, green, red, 255). Null while there is none.</summary>
    public byte[]? Latest => _latest;

    // The last pictures with the time each one belongs to. Pictures arrive a few milliseconds early or late;
    // these times follow the even rhythm of the camera, so movements stay even in the video.
    private readonly (byte[]? Picture, DateTime Time)[] _recent = new (byte[]?, DateTime)[4];
    private double _period = 1 / 30.0; // seconds between two pictures of this camera

    /// <summary>The picture that belongs to this moment. Null while the camera gives none.</summary>
    public byte[]? At(DateTime moment)
    {
        if (_latest is not { } newest) return null;
        moment = moment.AddMilliseconds(-10); // room for a picture that comes a little late
        lock (_finished)
        {
            foreach (var (picture, time) in _recent)
                if (picture != null && time <= moment) return picture;
        }
        return newest;
    }

    private void Remember(byte[] picture)
    {
        var now = DateTime.UtcNow;
        var (last, before) = _recent[0];
        double gap = (now - before).TotalSeconds;
        var time = now;
        if (last != null && gap < _period * 1.6)
        {
            _period = Math.Clamp(_period + (gap - _period) * 0.05, 0.008, 0.2);
            time = before.AddSeconds(_period + (gap - _period) * 0.1);
        }
        else if (last != null && gap < 0.2) _period += (gap - _period) * 0.2; // slower camera, or a picture was left out
        Array.Copy(_recent, 0, _recent, 1, _recent.Length - 1);
        _recent[0] = (picture, time);
    }

    /// <summary>The camera stopped, came back or had to be started again; for the report.</summary>
    public event Action<string>? Happened;
    private long _readAt, _shownAt; // when the camera gave its last picture / when it was ready for the video (TickCount64)
    private long _gone;             // when it stopped, 0 = never
    private int _quickTries;        // since it last ran for a while

    /// <summary>A camera that gives no picture for this time while it was running has hung; it is started again.</summary>
    private const int HangingMs = 3000;

    /// <summary>A new picture is there. Comes on another thread; the picture is valid only for a moment, so copy it.</summary>
    public event Action<byte[]>? Arrived;

    /// <summary>Background of the picture. Can be changed at any time.</summary>
    public CameraLook Look { get => _look; set => _look = value; }
    private volatile CameraLook _look;

    /// <summary>Set when the background cannot be blurred or replaced on this PC.</summary>
    public string? EffectProblem { get; private set; }

    public CameraFeed(string ffmpeg, CameraDevice device, Size size, CameraLook? look = null, int fps = 30, Task? after = null)
    {
        _look = look ?? CameraLook.Original;
        _fps = fps;
        // Persons are found more reliably in a bigger picture, so a small one is read larger and reduced at the end.
        _wide = _look.IsEqualSided ? new Size(CaptureCommand.Even(size.Height * 16 / 9 + 1), size.Height) : size;
        if (_wide != size) _wideBuffer = new byte[_wide.Width * _wide.Height * 4];
        _reduce = (PersonMask.Width + _wide.Width - 1) / _wide.Width;
        _rawSize = new Size(_wide.Width * _reduce, _wide.Height * _reduce);
        static byte[][] Buffers(Size s) => Enumerable.Range(0, 6).Select(_ => new byte[s.Width * s.Height * 4]).ToArray();
        _raw = Buffers(_rawSize);
        _finished = Buffers(size);
        _ffmpeg = ffmpeg;
        Device = device;
        Size = size;
        StartEffects();
        var before = _closing;
        _worker = Task.Run(async () =>
        {
            await Task.WhenAny(Task.WhenAll(after ?? Task.CompletedTask, before), Task.Delay(5000)); // the same camera is still being closed
            await RunAsync();
        });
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
            long begun = Environment.TickCount64;
            try
            {
                await foreach (var options in WaysToOpenAsync())
                {
                    if (_stop.IsCancellationRequested) return;
                    delivered = options == UseMediaFoundation ? await PlayMediaFoundationAsync() : await PlayDirectShowAsync(options);
                    if (delivered) { StartCache.Set("camera", Device.Name, options); break; } // so the next start is quick
                }
            }
            catch (Exception ex) { Error = ex.Message; }
            _waiting = _latest = null;
            if (_stop.IsCancellationRequested) return;
            State = delivered ? CameraState.Starting : CameraState.Failed; // delivered = it ran and then stopped (cable pulled, driver hung)
            _firstRound.TrySetResult(false);
            if (delivered)
            {
                long ran = Environment.TickCount64 - begun;
                if (ran > 20000) _quickTries = 0;
                Interlocked.Exchange(ref _gone, Environment.TickCount64);
                if (_quickTries < 5) Happened?.Invoke($"the webcam stopped after {ran / 1000} s{(Error.Length > 0 ? " (" + Error.ReplaceLineEndings(" ") + ")" : "")}; starting it again");
            }
            // It worked before: it is probably back in a moment. Every further try waits longer.
            int pause = _gone == 0 ? 8000 : Math.Min(8000, 300 << Math.Min(5, _quickTries++));
            try { await Task.Delay(pause, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private async IAsyncEnumerable<string> WaysToOpenAsync()
    {
        string? known = StartCache.Get("camera", Device.Name);
        if (known != null) yield return known;
        if (Device.DirectShowId != null)
        {
            var (_, text) = await Ffmpeg.RunAsync(_ffmpeg,
                $"-hide_banner -list_options true -f dshow -i video={Ffmpeg.Quote(Device.DirectShowId)}", TimeSpan.FromSeconds(10), _stop.Token);
            foreach (var options in Cameras.Ranked(Cameras.ParseModes(text), _fps).Take(5).SelectMany(m => m.InputOptions(_fps)).Append(""))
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
                $"-hide_banner -loglevel error -nostdin -fflags nobuffer -flags low_delay -threads 1 -rtbufsize 64M -f dshow {options}-i video={Ffmpeg.Quote(Device.DirectShowId!)} " +
                $"-an -vf scale={_rawSize.Width}:{_rawSize.Height}:force_original_aspect_ratio={(_look.HasOutline ? "increase" : "decrease")}:flags=bilinear," +
                // An outline has no place for black bars, so there the picture is cut to fit.
                $"{(_look.HasOutline ? $"crop={_rawSize.Width}:{_rawSize.Height}" : $"pad={_rawSize.Width}:{_rawSize.Height}:(ow-iw)/2:(oh-ih)/2")},setsar=1,format=bgra -fps_mode passthrough -f rawvideo pipe:1")
        };
        var log = new System.Text.StringBuilder();
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (log) if (log.Length < 2000) log.AppendLine(e.Data); };
        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        try { process.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { /* keep default */ } // little work, but on time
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
                var picture = _raw[_nextRaw++ % _raw.Length];
                int got = 0;
                while (got < picture.Length)
                {
                    int read = await stream.ReadAsync(picture.AsMemory(got));
                    if (read <= 0) break;
                    got += read;
                }
                if (got < picture.Length) break;
                watch.CancelAfter(HangingMs); // frozen camera: start it again
                any = true;
                Show(picture, "DirectShow" + (options.Length > 0 ? ", " + options.Trim() : ""));
            }
        }
        catch (Exception) { /* process was stopped */ }
        try { if (!process.HasExited) process.Kill(); process.WaitForExit(3000); } catch { /* gone */ }
        lock (log) if (log.Length > 0) Error = log.ToString().Trim();
        else if (any && !_stop.IsCancellationRequested && watch.IsCancellationRequested) Error = $"no picture for {HangingMs / 1000} s";
        return any;
    }

    private Task<bool> PlayMediaFoundationAsync()
    {
        // The camera calls block, so they get a thread of their own. A driver that hangs never comes back from them by itself.
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? end = null;
        bool any = false, over = false;
        long begun = Environment.TickCount64, last = 0;
        new Thread(() =>
        {
            try
            {
                MediaFoundationCamera.Play(Device.MediaFoundationId!, _rawSize, picture =>
                {
                    if (Volatile.Read(ref over)) return;
                    any = true;
                    Interlocked.Exchange(ref last, Environment.TickCount64);
                    Show(picture, "Media Foundation");
                }, () => _stop.IsCancellationRequested || Volatile.Read(ref over), turnOff => Volatile.Write(ref end, turnOff));
            }
            catch (Exception ex) { if (!Volatile.Read(ref over)) Error = "Media Foundation: " + ex.Message; }
            done.TrySetResult(any);
        }) { IsBackground = true, Name = "Camera" }.Start();
        return WatchAsync();

        async Task<bool> WatchAsync()
        {
            while (await Task.WhenAny(done.Task, Task.Delay(250)) != done.Task)
            {
                long now = Environment.TickCount64, heard = Interlocked.Read(ref last);
                bool hangs = heard > 0 ? now - heard > HangingMs : now - begun > 12000;
                if (!hangs && !_stop.IsCancellationRequested) continue;
                if (await Task.WhenAny(done.Task, Task.Delay(300)) == done.Task) break; // it stops by itself
                if (hangs) Error = heard > 0 ? $"no picture for {HangingMs / 1000} s" : "Media Foundation: the camera gives no picture";
                Volatile.Write(ref over, true);
                // Turning the camera off from here makes the waiting call return.
                if (Volatile.Read(ref end) is { } turnOff) new Thread(() => { try { turnOff(); } catch { /* gone */ } }) { IsBackground = true }.Start();
                await Task.WhenAny(done.Task, Task.Delay(3000));
                return any;
            }
            return await done.Task;
        }
    }

    private void Show(byte[] picture, string how)
    {
        _how = how;
        long now = Environment.TickCount64;
        Interlocked.Exchange(ref _readAt, now);
        if (_look.Background == CameraBackground.Original) Publish(picture);
        else
        {
            _waiting = picture;
            _effectWork.Set();
            // The background thread hangs, for example in the graphics driver: another one takes over.
            if (State != CameraState.Running || now - Interlocked.Read(ref _shownAt) < 15000) return;
            Interlocked.Exchange(ref _shownAt, now);
            Happened?.Invoke("the webcam background stood still; started again");
            StartEffects();
        }
    }

    private int _effects; // number of the background thread that is in charge

    private void StartEffects()
    {
        int number = Interlocked.Increment(ref _effects);
        new Thread(() =>
        {
            // An error must not freeze the webcam for the rest of the recording. Until it works again there is no picture:
            // better than one with the room in it.
            for (int errors = 0; errors < 20 && !_stop.IsCancellationRequested && number == Volatile.Read(ref _effects); errors++)
            {
                if (EffectLoop(number) is not { } problem) return;
                EffectProblem = problem.Message;
                _latest = null;
                if (errors == 0) Happened?.Invoke("webcam background: " + problem.Message);
                Thread.Sleep(1000);
            }
        }) { IsBackground = true, Name = "Camera background", Priority = ThreadPriority.BelowNormal }.Start();
    }

    /// <summary>Null = ended as wanted.</summary>
    private Exception? EffectLoop(int number)
    {
        CameraEffect? effect = null; // the person finder is only loaded when it is needed
        byte[]? changed = null;
        try
        {
            while (true)
            {
                if (!_effectWork.WaitOne(500)) effect?.Reset();
                if (_stop.IsCancellationRequested || number != Volatile.Read(ref _effects)) return null;
                var picture = Interlocked.Exchange(ref _waiting, null);
                var look = _look;
                if (picture == null || look.Background == CameraBackground.Original) continue;
                effect ??= new CameraEffect();
                changed ??= new byte[picture.Length];
                effect.Apply(picture, changed, _rawSize, look);
                EffectProblem = effect.Problem;
                if (number == Volatile.Read(ref _effects)) Publish(changed);
            }
        }
        catch (Exception ex) { return ex; }
    }

    private void Publish(byte[] large)
    {
        if (_stop.IsCancellationRequested) return;
        byte[] picture;
        lock (_finished) // the background may just have been switched on or off
        {
            picture = _finished[_nextFinished++ % _finished.Length];
            Reduce(large, _wideBuffer ?? picture, _wide, _reduce);
            if (_wideBuffer != null) // the middle part
                for (int y = 0, left = (_wide.Width - Size.Width) / 2 * 4; y < Size.Height; y++)
                    Buffer.BlockCopy(_wideBuffer, y * _wide.Width * 4 + left, picture, y * Size.Width * 4, Size.Width * 4);
            var look = _look;
            if (look.HasOutline)
            {
                if (_outline == null || !_outline.Look.SameOutline(look)) _outline = new CameraOutline(look, Size);
                _outline.Apply(picture);
            }
            Remember(picture);
            _latest = picture;
        }
        Interlocked.Exchange(ref _shownAt, Environment.TickCount64);
        try { Arrived?.Invoke(picture); } catch { /* the preview was just closed */ }
        if (State == CameraState.Running) return;
        if (Interlocked.Read(ref _gone) is > 0 and var gone) Happened?.Invoke($"the webcam is back after {(Environment.TickCount64 - gone) / 1000.0:0.0} s");
        Description = _how;
        Error = "";
        State = CameraState.Running;
        _firstRound.TrySetResult(true);
    }

    /// <summary>Every pixel becomes the average of <paramref name="by"/> x <paramref name="by"/> pixels.</summary>
    public static void Reduce(byte[] from, byte[] to, Size size, int by)
    {
        if (by == 1) { Buffer.BlockCopy(from, 0, to, 0, to.Length); return; }
        int line = size.Width * by * 4, half = by * by / 2;
        for (int y = 0, i = 0; y < size.Height; y++)
            for (int x = 0; x < size.Width; x++)
                for (int c = 0; c < 4; c++, i++)
                {
                    int sum = half;
                    for (int dy = 0; dy < by; dy++)
                        for (int dx = 0; dx < by; dx++)
                            sum += from[(y * by + dy) * line + (x * by + dx) * 4 + c];
                    to[i] = (byte)(sum / (by * by));
                }
    }

    private static volatile Task _closing = Task.CompletedTask;

    /// <summary>For a window: turning a camera off can take seconds. The next one waits for it, the window does not.</summary>
    public void DisposeLater() => _closing = Task.Run(Dispose);

    /// <summary>Lets the camera go (its light turns off) before returning, so it can be opened again at once.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        _effectWork.Set();
        _latest = null;
        try { _worker.Wait(3000); } catch { /* stopped */ }
    }
}

/// <summary>
/// Hands the camera picture to the recording FFmpeg through a named pipe, at a fixed rate
/// by the clock. While there is no camera picture it sends an invisible one, so FFmpeg
/// never waits for the camera.
///
/// A camera picture reaches the app some time after the moment it shows. The screen picture and
/// the sound have no such delay, so lips would move after the voice. Therefore every picture is
/// put into the video <see cref="CameraDelay"/> earlier than it arrived. FFmpeg holds the screen
/// pictures back for that short time; nothing is lost.
/// </summary>
public sealed class CameraPipe : IDisposable
{
    /// <summary>
    /// Usual time from the movement to the finished picture in the app: exposure and USB about 50 ms,
    /// plus the age of the newest picture (half a frame), 10 ms reserve and the background effect.
    /// </summary>
    public static readonly TimeSpan CameraDelay = TimeSpan.FromMilliseconds(110);

    /// <summary>Pictures per second in the pipe: twice the video, so each video picture gets a fresh one.</summary>
    public static int Rate(int videoFps) => Math.Min(60, videoFps * 2);

    private readonly int _rate;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[] _blank;

    public string Name { get; } = "ApnaRecorder-camera-" + Guid.NewGuid().ToString("N");

    /// <summary>When the camera was visible, in seconds of the video.</summary>
    public List<(double From, double To)> Visible { get; } = new();

    /// <param name="picture">Gives the camera picture of a moment, or null.</param>
    /// <param name="videoStart">Clock time of the first video frame, null while unknown.</param>
    public CameraPipe(Size size, int videoFps, Func<DateTime, byte[]?> picture, Func<DateTime?> videoStart)
    {
        _rate = Rate(videoFps);
        _blank = new byte[size.Width * size.Height * 4];
        _pipe = new NamedPipeServerStream(Name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous, 0, _blank.Length * 2);
        _ = Task.Run(() => FeedAsync(picture, videoStart));
    }

    private async Task FeedAsync(Func<DateTime, byte[]?> pictureAt, Func<DateTime?> videoStart)
    {
        try
        {
            await _pipe.WaitForConnectionAsync(_stop.Token);
            // FFmpeg reports the first screen picture before it opens this pipe.
            for (int i = 0; i < 50 && videoStart() == null; i++) await Task.Delay(10, _stop.Token);
            var start = videoStart() ?? DateTime.UtcNow;
            using var timer = new FineTimer();
            for (long n = 0; ; n++)
            {
                var moment = start.AddSeconds(n / (double)_rate) + CameraDelay;
                var wait = moment - DateTime.UtcNow;
                // The very first picture goes at once: FFmpeg does not continue with the screen before it has one.
                if (n > 0 && wait > TimeSpan.Zero) await timer.WaitAsync(wait, _stop.Token);
                var picture = wait < TimeSpan.FromMilliseconds(-300) ? null : pictureAt(moment); // catching up with the start
                if (picture != null) MarkVisible(n / (double)_rate);
                await _pipe.WriteAsync(picture ?? _blank, _stop.Token);
            }
        }
        catch { /* recording ended, or FFmpeg closed the pipe */ }
    }

    private void MarkVisible(double second)
    {
        lock (Visible)
        {
            double end = second + 1.0 / _rate;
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

/// <summary>
/// Waits to about a millisecond. The normal Windows timer ticks only every 15.6 ms, which is
/// as long as a whole picture at 60 pictures per second.
/// </summary>
internal sealed class FineTimer : IDisposable
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr security, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr routine, IntPtr argument, bool resume);

    private sealed class Handle : WaitHandle { }
    private readonly Handle? _timer;

    public FineTimer()
    {
        try
        {
            var timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, 0x2, 0x1F0003); // high resolution, Windows 10 1803 or newer
            if (!timer.IsInvalid) _timer = new Handle { SafeWaitHandle = timer };
        }
        catch { /* the normal timer is used */ }
    }

    public async Task WaitAsync(TimeSpan time, CancellationToken stop)
    {
        long due = -Math.Max(1, time.Ticks); // negative = from now on
        if (_timer == null || !SetWaitableTimer(_timer.SafeWaitHandle, ref due, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            await Task.Delay(time, stop);
            return;
        }
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(_timer, (_, _) => done.TrySetResult(), null, 1000, true);
        try { await done.Task; } finally { wait.Unregister(null); }
        stop.ThrowIfCancellationRequested();
    }

    public void Dispose() => _timer?.Dispose();
}

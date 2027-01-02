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
///
/// Once there was a picture there always is one: while the camera pauses, hangs or is opened again the last
/// picture stays, in the video and on the screen.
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
    private volatile CameraState _state = CameraState.Starting;

    /// <summary>A short pause of a camera that works is not worth a message: only after 5 s it is "starting", after 20 s "failed".</summary>
    public CameraState State
    {
        get
        {
            long shown = Interlocked.Read(ref _shownAt), quiet = Environment.TickCount64 - shown;
            return shown == 0 ? _state : quiet < 5000 ? CameraState.Running : quiet < 20000 ? CameraState.Starting : CameraState.Failed;
        }
    }
    public string Description { get; private set; } = "";
    public string Error { get; private set; } = "";

    /// <summary>Newest picture, 4 bytes per pixel (blue, green, red, 255). Null before the first one.</summary>
    public byte[]? Latest => MustHide ? null : _latest;

    /// <summary>
    /// The user wants the room hidden, but the picture that stays shows it: the camera stopped before the background was changed.
    /// Only then no picture is better.
    /// </summary>
    private bool MustHide => _look.Background != CameraBackground.Original && _latestBackground == CameraBackground.Original &&
        Environment.TickCount64 - Interlocked.Read(ref _shownAt) > 2000;
    private volatile CameraBackground _latestBackground;

    // The last pictures with the time each one belongs to. Pictures arrive a few milliseconds early or late;
    // these times follow the even rhythm of the camera, so movements stay even in the video. There are so many because a busy
    // recording may ask for a moment that is a second ago: lips and voice stay together then too.
    private readonly (byte[]? Picture, DateTime Time)[] _recent;
    private double _period = 1 / 30.0; // seconds between two pictures of this camera

    /// <summary>The picture that belongs to this moment, or the nearest one there is. Null only before the first picture. Copy it at once.</summary>
    public byte[]? At(DateTime moment)
    {
        if (_latest == null || MustHide) return null;
        moment = moment.AddMilliseconds(-10); // room for a picture that comes a little late
        lock (_finished)
        {
            byte[]? nearest = null;
            foreach (var (picture, time) in _recent)
            {
                if (picture == null) break;
                nearest = picture;
                if (time <= moment) break;
            }
            return nearest ?? _latest;
        }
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
    private long _readAt, _shownAt; // when the camera gave its last picture / when one was ready for the video (TickCount64), 0 = never
    private long _pictures;
    private int _pauses, _restarts, _reopened; // longer than a second / the camera was opened again / since the last picture
    private double _longest;

    /// <summary>For the report: how steady the camera was.</summary>
    public string Summary => Interlocked.Read(ref _pictures) == 0 ? "the webcam never gave a picture. " + Error.ReplaceLineEndings(" ")
        : $"{Description}, {_pictures} pictures, {_pauses} pause(s) over 1 s, longest {_longest:0.0} s, opened again {_restarts} time(s). In every pause the last picture stayed.";

    private int _notes;
    private void Note(string text)
    {
        int n = Interlocked.Increment(ref _notes);
        if (n <= 60) Happened?.Invoke(text + (n == 60 ? " (more like this is only counted)" : ""));
    }

    /// <summary>
    /// Opening a camera again takes seconds and it may not come back at all, so this is the last resort. Many cameras pause for
    /// some seconds (USB power saving, changing light, a busy PC) and go on by themselves. If a camera hangs again and again the limit grows.
    /// </summary>
    private int _patience = FirstPatience;
    private const int FirstPatience = 8000, MostPatience = 16000;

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
        static byte[][] Buffers(Size s, int count = 6) => Enumerable.Range(0, count).Select(_ => new byte[s.Width * s.Height * 4]).ToArray();
        _raw = Buffers(_rawSize);
        int keep = Math.Clamp(30_000_000 / (size.Width * size.Height * 4), 4, 45); // about 1.5 s, and never much memory
        _recent = new (byte[]?, DateTime)[keep];
        _finished = Buffers(size, keep + 5);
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
        string? working = null; // the way that gave pictures
        int tries = 0;          // to open it again
        while (!_stop.IsCancellationRequested)
        {
            bool delivered = false;
            long begun = Environment.TickCount64;
            try
            {
                // The same format again first: another one would change the picture.
                await foreach (var options in working != null && tries is > 0 and < 4 ? Only(working) : WaysToOpenAsync())
                {
                    if (_stop.IsCancellationRequested) return;
                    delivered = options == UseMediaFoundation ? await PlayMediaFoundationAsync() : await PlayDirectShowAsync(options);
                    if (!delivered) continue;
                    working = options;
                    StartCache.Set("camera", Device.Name, options); // so the next start is quick
                    break;
                }
            }
            catch (Exception ex) { Error = ex.Message; }
            _waiting = null;
            if (_stop.IsCancellationRequested) return;
            _firstRound.TrySetResult(false);
            int pause = 8000;
            string why = Error.Length > 0 ? " (" + Error.ReplaceLineEndings(" ") + ")" : "";
            if (working == null) _state = CameraState.Failed;
            else
            {
                long ran = Environment.TickCount64 - begun;
                if (delivered)
                {
                    if (ran > 20000) tries = 0;
                    if (ran > 300000) _patience = FirstPatience;
                    Note($"the webcam stopped after {ran / 1000} s{why}. Its last picture stays; opening it again");
                }
                else Note($"the webcam does not open yet{why}");
                _restarts++;
                _reopened++;
                pause = Math.Min(8000, 300 << Math.Min(5, tries++)); // probably back in a moment, every further try waits longer
            }
            try { await Task.Delay(pause, _stop.Token); } catch (OperationCanceledException) { return; }
        }
    }

    private static async IAsyncEnumerable<string> Only(string way) { yield return way; await Task.CompletedTask; }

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
        SystemInterop.EndWithApp(process);
        PcFit.Jobs[process.Id] = "webcam";
        try { process.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { /* keep default */ } // little work, but on time
        process.BeginErrorReadLine();
        var session = new Session { End = () => { try { process.Kill(); } catch { /* gone */ } } };
        // A thread of its own: the shared threads of the app may all be busy for a moment, and then a healthy camera looked as if it hung.
        new Thread(() =>
        {
            try
            {
                var stream = process.StandardOutput.BaseStream;
                while (true)
                {
                    var picture = _raw[_nextRaw++ % _raw.Length];
                    int got = 0;
                    while (got < picture.Length)
                    {
                        int read = stream.Read(picture, got, picture.Length - got);
                        if (read <= 0) break;
                        got += read;
                    }
                    if (got < picture.Length || session.Over) break;
                    session.Heard();
                    Show(picture, "DirectShow" + (options.Length > 0 ? ", " + options.Trim() : ""));
                }
            }
            catch { /* process was stopped */ }
            session.Done.TrySetResult();
        }) { IsBackground = true, Name = "Camera", Priority = ThreadPriority.AboveNormal }.Start();
        string? hung = await WatchAsync(session, 9000, 0); // some cameras need several seconds to wake up
        try { if (!process.HasExited) process.Kill(); process.WaitForExit(3000); } catch { /* gone */ }
        lock (log) Error = hung ?? (log.Length > 0 ? log.ToString().Trim() : "the camera ended by itself");
        return session.Pictures > 0;
    }

    private async Task<bool> PlayMediaFoundationAsync()
    {
        // The camera calls block. A driver that hangs never comes back from them by itself.
        var session = new Session();
        string problem = "the camera ended by itself";
        new Thread(() =>
        {
            try
            {
                MediaFoundationCamera.Play(Device.MediaFoundationId!, _rawSize, picture =>
                {
                    if (session.Over) return;
                    session.Heard();
                    Show(picture, "Media Foundation");
                }, () => _stop.IsCancellationRequested || session.Over, turnOff => session.End = turnOff);
            }
            catch (Exception ex) { problem = ex.Message; }
            session.Done.TrySetResult();
        }) { IsBackground = true, Name = "Camera", Priority = ThreadPriority.AboveNormal }.Start();
        string? hung = await WatchAsync(session, 12000, 300);
        Error = "Media Foundation: " + (hung ?? problem);
        return session.Pictures > 0;
    }

    /// <summary>One time that the camera is open.</summary>
    private sealed class Session
    {
        public readonly TaskCompletionSource Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Turns the camera off from another thread, so a waiting call returns.</summary>
        public volatile Action? End;
        /// <summary>Given up; what still comes is not for the video.</summary>
        public volatile bool Over;
        private int _pictures;
        public int Pictures => Volatile.Read(ref _pictures);
        public void Heard() => Interlocked.Increment(ref _pictures);
    }

    /// <summary>Waits until the camera ends, hangs or is no longer wanted.</summary>
    /// <param name="first">Milliseconds it may take to the first picture.</param>
    /// <param name="grace">Milliseconds it gets to stop by itself.</param>
    /// <returns>What is wrong if it hangs, otherwise null.</returns>
    private async Task<string?> WatchAsync(Session session, int first, int grace)
    {
        _sameSince = 0;
        long before = Environment.TickCount64, quiet = 0;
        int seen = 0;
        string? hangs = null;
        while (await Task.WhenAny(session.Done.Task, Task.Delay(250, _stop.Token)) != session.Done.Task)
        {
            long now = Environment.TickCount64;
            int pictures = session.Pictures;
            // If this loop itself was late the whole PC stood still. That is not the fault of the camera.
            quiet = pictures != seen ? 0 : quiet + Math.Min(500, now - before);
            (before, seen) = (now, pictures);
            int limit = pictures > 0 ? _patience : first;
            long same = Interlocked.Read(ref _sameSince);
            bool frozen = same > 0 && now - same > FrozenAfter && _frozen < 2;
            if (quiet < limit && !frozen && !_stop.IsCancellationRequested) continue;
            if (frozen)
            {
                _frozen++;
                hangs = $"it sent the same picture for {FrozenAfter / 1000} s";
            }
            else if (quiet >= limit)
            {
                hangs = $"no picture for {limit / 1000} s";
                if (pictures > 0) _patience = Math.Min(MostPatience, _patience * 2);
            }
            if (await Task.WhenAny(session.Done.Task, Task.Delay(grace)) == session.Done.Task) break;
            session.Over = true;
            if (session.End is { } end) new Thread(() => { try { end(); } catch { /* gone */ } }) { IsBackground = true }.Start();
            await Task.WhenAny(session.Done.Task, Task.Delay(3000));
            break;
        }
        return hangs;
    }

    // Some cameras go on sending pictures, but always the same one, and only opening them again helps. A living picture is never the same twice:
    // the sensor has noise. A covered lens or a virtual camera may stand still on purpose, so after two tries it is left alone until it moves.
    private const int FrozenAfter = 4000;
    private byte[]? _previous;
    private long _sameSince;
    private int _frozen;

    private void LookForFreeze(byte[] picture)
    {
        bool same = _previous != null && !ReferenceEquals(_previous, picture) && _previous.Length == picture.Length && _previous.AsSpan().SequenceEqual(picture);
        _previous = picture;
        if (!same) { Interlocked.Exchange(ref _sameSince, 0); if (_moving == 0) _moving = Environment.TickCount64; else if (Environment.TickCount64 - _moving > 20000) _frozen = 0; return; }
        _moving = 0;
        if (Interlocked.Read(ref _sameSince) == 0) Interlocked.Exchange(ref _sameSince, Environment.TickCount64);
    }
    private long _moving; // since when

    private void Show(byte[] picture, string how)
    {
        LookForFreeze(picture);
        _how = how;
        long now = Environment.TickCount64, last = Interlocked.Exchange(ref _readAt, now);
        Interlocked.Increment(ref _pictures);
        if (last > 0 && now - last > 1000)
        {
            double pause = (now - last) / 1000.0;
            _pauses++;
            _longest = Math.Max(_longest, pause);
            Note($"the webcam goes on after {pause:0.0} s without a new picture{(_reopened > 0 ? ", opened again" : "")}; its last picture stayed meanwhile");
        }
        _reopened = 0;
        if (_look.Background == CameraBackground.Original) Publish(picture, CameraBackground.Original);
        else
        {
            _waiting = picture;
            _effectWork.Set();
            // The background thread hangs, for example in the graphics driver: another one takes over.
            if (last == 0 || now - last > 1000 || _shownAt == 0 || now - Interlocked.Read(ref _shownAt) < 15000) return;
            Interlocked.Exchange(ref _shownAt, now);
            Note("the webcam background stood still; started again");
            StartEffects();
        }
    }

    private int _effects; // number of the background thread that is in charge

    private void StartEffects()
    {
        int number = Interlocked.Increment(ref _effects);
        new Thread(() =>
        {
            // An error must not freeze the webcam for the rest of the recording. Until it works again the last picture stays;
            // if that one shows the room, MustHide takes it away.
            for (int errors = 0; errors < 20 && !_stop.IsCancellationRequested && number == Volatile.Read(ref _effects); errors++)
            {
                if (EffectLoop(number) is not { } problem) return;
                EffectProblem = problem.Message;
                if (errors == 0) Note("webcam background: " + problem.Message);
                Thread.Sleep(1000);
            }
        }) { IsBackground = true, Name = "Camera background" }.Start();
    }

    /// <summary>Less work for the background, because the recording of the screen needs the processor.</summary>
    public volatile bool SaveWork;

    /// <summary>Null = ended as wanted.</summary>
    private Exception? EffectLoop(int number)
    {
        CameraEffect? effect = null; // the person finder is only loaded when it is needed
        byte[]? changed = null;
        long personAt = 0; // when a person was found last
        long workedAt = 0, foundAt = 0;
        try
        {
            while (true)
            {
                if (!_effectWork.WaitOne(500)) effect?.Reset();
                if (_stop.IsCancellationRequested || number != Volatile.Read(ref _effects)) return null;
                var picture = Interlocked.Exchange(ref _waiting, null);
                var look = _look;
                if (picture == null || look.Background == CameraBackground.Original) continue;
                // The PC is too slow for everything. Half as many webcam pictures look fine, a screen that stands still does not.
                if (SaveWork && Environment.TickCount64 - workedAt < 60) continue;
                workedAt = Environment.TickCount64;
                effect ??= new CameraEffect();
                changed ??= new byte[picture.Length];
                // Finding the person is most of the work. Nine times a second is enough for somebody who talks.
                effect.Apply(picture, changed, _rawSize, look, keepPerson: SaveWork && workedAt - foundAt < 105);
                if (!effect.Kept) foundAt = workedAt;
                EffectProblem = effect.Problem;
                // For a moment nobody is found (a quick turn, a hand in front of the camera): without this the person would vanish and
                // come back. After a second nobody is there, and only the background is shown.
                long now = Environment.TickCount64;
                if (effect.PersonFound) personAt = now;
                else if (effect.Problem == null && now - personAt < 1200 && _latestBackground == look.Background) continue;
                if (number == Volatile.Read(ref _effects)) Publish(changed, look.Background);
            }
        }
        catch (Exception ex) { return ex; }
    }

    private void Publish(byte[] large, CameraBackground background)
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
            (_latestBackground, _latest) = (background, picture);
        }
        Interlocked.Exchange(ref _shownAt, Environment.TickCount64);
        try { Arrived?.Invoke(picture); } catch { /* the preview was just closed */ }
        if (_state == CameraState.Running) return;
        Description = _how;
        Error = "";
        _state = CameraState.Running;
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
        try { _worker.Wait(3000); } catch { /* stopped */ }
    }
}

/// <summary>
/// Hands the camera picture to the recording FFmpeg through a named pipe, at a fixed rate
/// by the clock. Before the first camera picture it sends an invisible one, so FFmpeg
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

    /// <summary>
    /// The pipe never carries more than this much old time. Each picture says itself to which moment it belongs, so when a busy PC takes
    /// them too slowly, the old ones are simply left out. Before v0.7.7 every one had to be sent, and the webcam came up to 220 s late.
    /// </summary>
    private const double OldestSeconds = 0.3;

    private readonly int _rate;
    private readonly Size _size;
    private readonly NamedPipeServerStream _pipe;
    private readonly CancellationTokenSource _stop = new();
    private readonly byte[] _blank;

    public string Name { get; } = "ApnaRecorder-camera-" + Guid.NewGuid().ToString("N");

    /// <summary>How often the recording took the pictures more than 0.3 s late, and the longest delay in seconds; for the report.</summary>
    public int TimesLate { get; private set; }
    public double MostLate { get; private set; }

    /// <summary>The longest time in which the video got no new webcam picture while the webcam was on, and when it ended (seconds of the video).</summary>
    public (double Seconds, double Until) Longest { get; private set; }

    /// <summary>When the camera was visible, in seconds of the video.</summary>
    public List<(double From, double To)> Visible { get; } = new();

    /// <param name="picture">Gives the camera picture of a moment, or null.</param>
    /// <param name="videoStart">Clock time of the first video frame, null while unknown.</param>
    public CameraPipe(Size size, int videoFps, Func<DateTime, byte[]?> picture, Func<DateTime?> videoStart)
    {
        _rate = Rate(videoFps);
        _size = size;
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
            var send = new byte[_blank.Length]; // the camera uses its memory again while FFmpeg still reads
            var block = CameraStream.Block(_size);
            await _pipe.WriteAsync(CameraStream.Head(_size), _stop.Token);
            bool late = false, visible = false;
            byte[]? shown = null;
            double since = 0;
            for (long n = 0; ; n++)
            {
                double behind = (DateTime.UtcNow - start - CameraDelay).TotalSeconds - n / (double)_rate;
                if (n > 0 && behind > OldestSeconds)
                {
                    double from = n / (double)_rate;
                    n += (long)(behind * _rate);
                    if (visible) MarkVisible(from, n / (double)_rate); // the last picture stays meanwhile
                }
                if (n > _rate && behind > MostLate) MostLate = behind;
                bool isLate = n > _rate && behind > OldestSeconds;
                if (isLate && !late) TimesLate++;
                late = isLate;
                var moment = start.AddSeconds(n / (double)_rate) + CameraDelay;
                var wait = moment - DateTime.UtcNow;
                // The very first picture goes at once: FFmpeg does not continue with the screen before it has one.
                if (n > 0 && wait > TimeSpan.Zero) await timer.WaitAsync(wait, _stop.Token);
                var picture = pictureAt(moment);
                visible = picture != null;
                double second = n / (double)_rate;
                if (picture == null || !ReferenceEquals(picture, shown)) (shown, since) = (picture, second);
                else if (second - since > Longest.Seconds) Longest = (second - since, second);
                if (picture != null)
                {
                    Buffer.BlockCopy(picture, 0, send, 0, send.Length);
                    MarkVisible(n / (double)_rate, (n + 1) / (double)_rate);
                }
                CameraStream.SetTime(block, n * 1000 / _rate);
                await _pipe.WriteAsync(block, _stop.Token);
                await _pipe.WriteAsync(picture != null ? send : _blank, _stop.Token);
            }
        }
        catch { /* recording ended, or FFmpeg closed the pipe */ }
    }

    private void MarkVisible(double second, double end)
    {
        lock (Visible)
        {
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
/// Raw pictures with a time each, as a Matroska stream: the simplest format FFmpeg reads in which a picture can say when it was made.
/// </summary>
internal static class CameraStream
{
    private static readonly byte[] Open = { 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }; // length not known, it has no end

    private static byte[] Item(string id, params byte[][] parts)
    {
        var length = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(length, parts.Sum(p => (long)p.Length) | 1L << 56);
        return parts.Prepend(length).Prepend(Convert.FromHexString(id)).SelectMany(p => p).ToArray();
    }

    private static byte[] Number(string id, int value)
    {
        var bytes = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        return Item(id, bytes);
    }

    private static byte[] Text(string id, string text) => Item(id, System.Text.Encoding.ASCII.GetBytes(text));

    public static byte[] Head(Size size) => new[]
    {
        Item("1A45DFA3", Number("4286", 1), Number("42F7", 1), Number("42F2", 4), Number("42F3", 8), Text("4282", "matroska"), Number("4287", 4), Number("4285", 2)),
        Convert.FromHexString("18538067"), Open,
        Item("1549A966", Number("2AD7B1", 1000000), Text("4D80", "ApnaRecorder"), Text("5741", "ApnaRecorder")), // times in milliseconds
        Item("1654AE6B", Item("AE", Number("D7", 1), Number("73C5", 1), Number("83", 1), Text("86", "V_UNCOMPRESSED"),
            Item("E0", Number("B0", size.Width), Number("BA", size.Height), Text("2EB524", "BGRA"))))
    }.SelectMany(p => p).ToArray();

    /// <summary>What comes before each picture. Only its time changes.</summary>
    public static byte[] Block(Size size)
    {
        var length = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(length, 4L + size.Width * size.Height * 4 | 1L << 56);
        return new[] { Convert.FromHexString("1F43B675"), Open, Item("E7", new byte[8]), Convert.FromHexString("A3"), length, new byte[] { 0x81, 0, 0, 0x80 } }
            .SelectMany(p => p).ToArray();
    }

    public static void SetTime(byte[] block, long milliseconds) =>
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(block.AsSpan(4 + 8 + 1 + 8), milliseconds);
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

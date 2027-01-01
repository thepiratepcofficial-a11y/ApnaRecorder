using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing.Imaging;
using NAudio.Wave;

namespace ApnaRecorder;

/// <summary>
/// Shows single pictures and plays the edit with sound. FFmpeg calculates the pictures with the same
/// filters as the export, already in the size in which they appear on the screen, so nothing is scaled twice.
/// </summary>
public sealed class EditorPreview : IDisposable
{
    public const int MaxFps = 30;
    private readonly string _ffmpeg;
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "ApnaRecorder-editor-" + Guid.NewGuid().ToString("N"));
    private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    private CancellationTokenSource? _playing;
    private (EditState State, double Time)? _wanted;
    private bool _loadingFrame;
    private int _number;

    /// <summary>Raised on the UI thread with the time of the picture. The receiver owns the picture.</summary>
    public event Action<Bitmap, double>? FrameReady;
    /// <summary>The first picture of a playback is on the screen.</summary>
    public event Action? Started;
    /// <summary>A playback had to be given up; text for the user.</summary>
    public event Action<string>? Failed;
    public event Action? Stopped;

    public bool IsPlaying => _playing != null;
    /// <summary>Size in real screen pixels.</summary>
    public Size PictureSize { get; set; } = new(640, 360);

    public EditorPreview(string ffmpeg) => _ffmpeg = ffmpeg;

    private string NewFolder()
    {
        var folder = Path.Combine(_folder, Interlocked.Increment(ref _number).ToString());
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Remove(string folder) { try { Directory.Delete(folder, true); } catch { /* removed on close */ } }

    // ---------------------------------------------------------- single picture

    /// <summary>While the user drags something only the newest wish is calculated.</summary>
    public async void ShowFrame(EditState state, double time)
    {
        _wanted = (state, time);
        if (_loadingFrame) return;
        _loadingFrame = true;
        try
        {
            while (_wanted is { } next)
            {
                _wanted = null;
                if (next.State.Clips.Count == 0) continue;
                var size = PictureSize;
                Bitmap? picture = null;
                try { picture = await Task.Run(() => LoadFrame(next.State, next.Time, size)); } catch { /* file is gone, or closing */ }
                if (picture == null) continue;
                if (IsPlaying) picture.Dispose(); else FrameReady?.Invoke(picture, next.Time);
            }
        }
        finally { _loadingFrame = false; }
    }

    private Bitmap? LoadFrame(EditState state, double time, Size size)
    {
        int fps = state.Fps;
        // The very last instant has no picture any more; step back one frame.
        double from = Math.Clamp(Math.Floor(time * fps + 0.001) / fps, 0, Math.Max(0, state.Length - 1.0 / fps));
        var folder = NewFolder();
        try
        {
            var graph = new EditorGraph(state, folder);
            graph.Video(from, from + 1.0 / fps, 1, size, fps, "bgr0", pictures: false, scaler: "lanczos");
            using var process = Start("-hide_banner -loglevel error " + graph.Inputs + graph.FilterArgs("f.txt") + "-map \"[v]\" -frames:v 1 -an -f rawvideo pipe:1", folder);
            // One that hangs would block every later picture.
            using var limit = new System.Threading.Timer(_ => { Diary.Add("Editor: a single picture took more than 15 s and was given up"); Kill(process); }, null, 15000, Timeout.Infinite);
            var data = new byte[size.Width * size.Height * 4];
            bool complete = ReadFull(process.StandardOutput.BaseStream, data) == data.Length;
            process.WaitForExit(2000);
            return complete ? ToBitmap(data, size) : null;
        }
        finally { Remove(folder); }
    }

    // ---------------------------------------------------------------- playing

    /// <param name="until">Stop there; null = at the end.</param>
    public void Play(EditState state, double from, bool sound = true, double? until = null)
    {
        Stop();
        if (state.Clips.Count == 0) return;
        var cancel = _playing = new CancellationTokenSource();
        var size = PictureSize;
        var before = _player;
        _player = new Thread(() =>
        {
            string? problem = null;
            try
            {
                // Many quick clicks must not leave many FFmpeg programs running beside each other.
                before?.Join(3000);
                before = null;
                double end = Math.Min(state.Length, until ?? state.Length);
                bool started = false;
                // On a PC that cannot calculate the pictures fast enough it goes on with fewer pictures per second.
                while (!cancel.IsCancellationRequested && PlayAll(state, from, end, size, sound, ref started, cancel) is { } next) from = next;
            }
            catch (OperationCanceledException) { /* stopped */ }
            catch (Exception ex) { problem = ex.Message; }
            if (problem != null && !cancel.IsCancellationRequested) Diary.Add("Editor: playing was given up. " + problem);
            _ui.Post(_ =>
            {
                if (_playing != cancel) return;
                _playing = null;
                Stopped?.Invoke();
                if (problem != null) Failed?.Invoke("The preview stopped: " + problem);
            }, null);
        }) { IsBackground = true, Name = "Editor preview" };
        _player.Start();
    }

    private Thread? _player;

    /// <summary>The time line is played in parts of a few clips, so a video with 100 cuts does not open 100 files at once.</summary>
    private static List<(double From, double To)> Parts(EditState state, double from, double until)
    {
        var result = new List<(double, double)>();
        double at = from;
        int clips = 0;
        for (int i = 0; i < state.Clips.Count; i++)
        {
            double start = state.StartOf(i);
            if (start >= until) break;
            if (start <= at || ++clips < 6) continue;
            result.Add((at, start));
            at = start;
            clips = 0;
        }
        result.Add((at, until));
        return result;
    }

    private sealed record Shown(Bitmap Picture, double Time);

    /// <summary>
    /// A slow PC shows fewer pictures per second, never smaller ones: text stays readable, and a transition is still seen as a movement.
    /// 1 = all pictures, 2 = every second, 3 = every third.
    /// </summary>
    public static int Every { get; private set; } = 1;
    private const int MostLeftOut = 3;

    // Only the newest picture waits for the window. If painting is slow, others are left out, but none can pile up.
    private Shown? _next;
    private int _told;       // 1 = a message about a picture is on its way
    private long _windowFree; // before this moment (Stopwatch) the window has to do other things

    /// <summary>
    /// Windows gives a program its messages before the clicks of the user. If painting a picture takes longer than the time to the next
    /// picture, there is always another message, no click ever arrives, and after five seconds Windows says "not responding". So
    /// after each picture the window gets time for everything else, half as long as the picture needed.
    /// </summary>
    private void Display(Shown picture, CancellationTokenSource playing)
    {
        Interlocked.Exchange(ref _next, picture)?.Picture.Dispose();
        double rest = (Interlocked.Read(ref _windowFree) - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
        if (rest > 12) return;
        if (rest > 0) Thread.Sleep((int)Math.Ceiling(rest));
        if (Interlocked.Exchange(ref _told, 1) == 1) return;
        _ui.Post(_ =>
        {
            long begin = Stopwatch.GetTimestamp();
            try
            {
                var now = Interlocked.Exchange(ref _next, null);
                if (now == null) return;
                if (_playing != playing) now.Picture.Dispose(); else FrameReady?.Invoke(now.Picture, now.Time);
            }
            finally
            {
                long end = Stopwatch.GetTimestamp();
                Interlocked.Exchange(ref _windowFree, end + Math.Max((end - begin) / 2, Stopwatch.Frequency / 250));
                Volatile.Write(ref _told, 0);
            }
        }, null);
    }

    /// <summary>
    /// Plays until the end. Every picture is shown at its time. When the pictures do not come fast enough, picture, sound and red line wait
    /// together until some are there again: nothing is jumped over, or a short transition would never be seen.
    /// </summary>
    /// <returns>Where it has to go on with fewer pictures per second. Null = finished.</returns>
    private double? PlayAll(EditState state, double from, double until, Size size, bool withSound, ref bool started, CancellationTokenSource cancel)
    {
        var ct = cancel.Token;
        int fps = Math.Max(1, (int)Math.Round(Math.Min(MaxFps, state.Fps) / (double)Every));
        from = Math.Round(from * fps) / fps;
        var parts = Parts(state, from, until);
        var processes = new ConcurrentBag<Process>();
        var folders = new ConcurrentBag<string>();
        Process Open(Action<EditorGraph> build, string output)
        {
            var folder = NewFolder();
            folders.Add(folder);
            var graph = new EditorGraph(state, folder);
            build(graph);
            var process = Start("-hide_banner -loglevel error " + graph.Inputs + graph.FilterArgs("f.txt") + output, folder);
            processes.Add(process);
            if (ct.IsCancellationRequested) Kill(process);
            return process;
        }
        Process OpenPart(int i) => Open(g => g.Video(parts[i].From, parts[i].To, Count(parts[i], fps), size, fps, "bgr0", pictures: false),
            "-map \"[v]\" -an -f rawvideo pipe:1");

        // Pictures are prepared up to two seconds ahead, so a slow moment does not become visible. At most 200 MB.
        int bytes = size.Width * size.Height * 4, ahead = (int)Math.Clamp(200_000_000L / Math.Max(1, bytes), 10, fps * 2);
        int all = parts.Sum(p => Count(p, fps)), made = 0;
        var making = new Stopwatch(); // runs while pictures are made, not while there is no room for them
        using var ready = new BlockingCollection<Shown>(ahead);
        using var stopAll = ct.Register(() => { foreach (var p in processes) Kill(p); });
        var reader = new Thread(() =>
        {
            try
            {
                var next = OpenPart(0);
                double start = from;
                for (int i = 0; i < parts.Count && !ct.IsCancellationRequested; i++)
                {
                    var current = next;
                    if (i + 1 < parts.Count) next = OpenPart(i + 1); // starts now and waits until it is needed
                    var data = new byte[bytes];
                    for (int n = 0; ReadFull(current.StandardOutput.BaseStream, data) == data.Length; n++)
                    {
                        var picture = new Shown(ToBitmap(data, size), start + n / (double)fps);
                        if (making.IsRunning) Interlocked.Increment(ref made);
                        making.Stop();
                        ready.Add(picture, ct);
                        making.Start();
                    }
                    start += Count(parts[i], fps) / (double)fps;
                    Kill(current);
                }
            }
            catch { /* stopped */ }
            finally { try { ready.CompleteAdding(); } catch (ObjectDisposedException) { } }
        }) { IsBackground = true, Name = "Editor preview reader" };
        reader.Start();

        // Pictures per second this PC makes. Unknown at the beginning.
        double Speed() => Volatile.Read(ref made) < 5 ? 0 : made / Math.Max(0.001, making.Elapsed.TotalSeconds);

        WaveOutEvent? speaker = null;
        try
        {
            if (withSound && EditorGraph.HasSound(state))
            {
                var sound = Open(g => g.Audio(from, until), "-map \"[a]\" -vn -ac 2 -ar 48000 -c:a pcm_s16le -f s16le pipe:1");
                speaker = TryOpenSpeaker(sound.StandardOutput.BaseStream);
            }
            var clock = new Stopwatch();
            int taken = 0, waits = 0, late = 0;

            // Fewer pictures per second from now on? Not for the last second.
            bool Fewer()
            {
                if (Every >= MostLeftOut || all - taken <= fps) return false;
                Every++;
                return true;
            }

            // Collects as many pictures as are needed to go on without another stop. False = this PC is too slow for so many.
            bool Collect()
            {
                var limit = Stopwatch.StartNew();
                while (!ready.IsAddingCompleted && limit.Elapsed.TotalSeconds < 8)
                {
                    ct.ThrowIfCancellationRequested();
                    double missing = Speed() is > 0 and var speed ? Math.Max(0, 1 - speed * 0.85 / fps) : 0.5;
                    int wanted = Math.Clamp((int)Math.Ceiling((all - taken) * missing), 8, ahead - 1);
                    if (ready.Count >= wanted) break;
                    if (Volatile.Read(ref made) >= 8 && Speed() < fps * 0.95 && Fewer()) return false;
                    Thread.Sleep(10);
                }
                return true;
            }

            if (!Collect()) return from;
            var nothing = Stopwatch.StartNew(); // since the last picture came
            while (!ready.IsCompleted)
            {
                ct.ThrowIfCancellationRequested();
                double due = taken / (double)fps - clock.Elapsed.TotalSeconds; // until the next picture has to be on the screen
                if (!ready.TryTake(out var picture, Math.Max(1, (int)(due * 1000) + 25)))
                {
                    if (ready.IsCompleted) break;
                    if (nothing.Elapsed.TotalSeconds > 20) throw new TimeoutException("for 20 seconds no picture came");
                    // Too slow. Everything waits together.
                    try { speaker?.Pause(); } catch { /* unplugged */ }
                    clock.Stop();
                    if (++waits >= 3 && Fewer()) return from + taken / (double)fps;
                    if (!Collect()) return from + taken / (double)fps;
                    try { speaker?.Play(); } catch { /* unplugged */ }
                    clock.Start();
                    continue;
                }
                nothing.Restart();
                if (!clock.IsRunning)
                {
                    try { speaker?.Play(); } catch { speaker = null; }
                    // The speaker needs a moment. Start the clock when sound is really heard, or lips are ahead of the voice.
                    for (int i = 0; speaker != null && i < 60 && speaker.GetPosition() == 0 && !ct.IsCancellationRequested; i++) Thread.Sleep(10);
                    clock.Start();
                    if (!started) _ui.Post(_ => { if (_playing == cancel) Started?.Invoke(); }, null);
                    started = true;
                }
                double wait = taken++ / (double)fps - clock.Elapsed.TotalSeconds;
                if (wait > 0.001) Thread.Sleep((int)(wait * 1000));
                // This thread was held up: catches up by leaving out every second picture, never more.
                if (wait < -0.08 && ready.Count > 0 && ++late % 2 == 1) { picture.Picture.Dispose(); continue; }
                Display(picture, cancel);
            }
            ct.ThrowIfCancellationRequested();
            if (taken == 0) throw new InvalidOperationException(_lastError.Length > 0 ? _lastError : "FFmpeg gave no picture");
            return null;
        }
        finally
        {
            // Plenty of time left: next time more pictures per second again.
            if (Every > 1 && Volatile.Read(ref made) > fps * 2 && Speed() > fps * 1.25 * Every / (Every - 1)) Every--;
            foreach (var p in processes) Kill(p);
            try { speaker?.Dispose(); } catch { /* unplugged */ }
            var limit = Stopwatch.StartNew();
            while (reader.IsAlive && !ready.IsAddingCompleted && limit.Elapsed.TotalSeconds < 5) { if (ready.TryTake(out var rest, 20)) rest.Picture.Dispose(); }
            reader.Join(3000);
            while (ready.TryTake(out var rest)) rest.Picture.Dispose();
            foreach (var p in processes) { try { p.WaitForExit(1000); p.Dispose(); } catch { /* gone */ } }
            foreach (var f in folders) Remove(f);
        }
    }

    private static int Count((double From, double To) part, int fps) => Math.Max(1, (int)Math.Round(part.To * fps) - (int)Math.Round(part.From * fps));

    private static WaveOutEvent? TryOpenSpeaker(Stream samples)
    {
        try
        {
            var speaker = new WaveOutEvent { DesiredLatency = 200 };
            speaker.Init(new PipeSound(samples));
            return speaker;
        }
        catch { return null; } // no speakers: silent preview
    }

    /// <summary>A pipe hands out sound in small pieces; the speaker wants full buffers.</summary>
    private sealed class PipeSound : IWaveProvider
    {
        private readonly Stream _samples;
        public PipeSound(Stream samples) => _samples = samples;
        public WaveFormat WaveFormat { get; } = new(48000, 16, 2);
        public int Read(byte[] buffer, int offset, int count)
        {
            int total = 0;
            try
            {
                while (total < count)
                {
                    int read = _samples.Read(buffer, offset + total, count - total);
                    if (read <= 0) break;
                    total += read;
                }
            }
            catch { /* stopped */ }
            return total;
        }
    }

    public void Stop()
    {
        var playing = _playing;
        _playing = null;
        if (playing == null) return;
        _ = Task.Run(playing.Cancel); // ends the FFmpeg programs, and the window does not wait for that
        Interlocked.Exchange(ref _next, null)?.Picture.Dispose();
        Stopped?.Invoke();
    }

    private Process Start(string args, string folder)
    {
        var process = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpeg, args) };
        process.StartInfo.WorkingDirectory = folder;
        process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _lastError = e.Data.Length > 200 ? e.Data[..200] : e.Data; };
        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        SystemInterop.EndWithApp(process);
        process.BeginErrorReadLine();
        return process;
    }

    private volatile string _lastError = "";

    private static void Kill(Process process) { try { process.Kill(); } catch { /* finished already */ } }

    private static int ReadFull(Stream stream, byte[] data)
    {
        int total = 0;
        while (total < data.Length)
        {
            int read = stream.Read(data, total, data.Length - total);
            if (read <= 0) break;
            total += read;
        }
        return total;
    }

    private static Bitmap ToBitmap(byte[] data, Size size)
    {
        var picture = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        var locked = picture.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        System.Runtime.InteropServices.Marshal.Copy(data, 0, locked.Scan0, data.Length); // 4 bytes per pixel: no row padding
        picture.UnlockBits(locked);
        return picture;
    }

    public void Dispose()
    {
        Stop();
        var folder = _folder;
        _ = Task.Run(async () => { await Task.Delay(1500); Remove(folder); });
    }
}

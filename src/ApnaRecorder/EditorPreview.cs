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
        new Thread(() =>
        {
            try { PlayAll(state, from, Math.Min(state.Length, until ?? state.Length), size, sound, cancel); }
            catch { /* preview only */ }
            _ui.Post(_ =>
            {
                if (_playing != cancel) return;
                _playing = null;
                Stopped?.Invoke();
            }, null);
        }) { IsBackground = true, Name = "Editor preview" }.Start();
    }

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

    private void PlayAll(EditState state, double from, double until, Size size, bool withSound, CancellationTokenSource cancel)
    {
        var ct = cancel.Token;
        int fps = Math.Min(MaxFps, state.Fps);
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

        // Pictures are prepared a little ahead, so a slow moment does not become visible.
        using var ready = new BlockingCollection<Shown>(8);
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
                    var data = new byte[size.Width * size.Height * 4];
                    for (int n = 0; ReadFull(current.StandardOutput.BaseStream, data) == data.Length; n++)
                        ready.Add(new Shown(ToBitmap(data, size), start + n / (double)fps), ct);
                    start += Count(parts[i], fps) / (double)fps;
                    Kill(current);
                }
            }
            catch { /* stopped */ }
            finally { try { ready.CompleteAdding(); } catch (ObjectDisposedException) { } }
        }) { IsBackground = true, Name = "Editor preview reader" };
        reader.Start();

        WaveOutEvent? speaker = null;
        try
        {
            if (withSound && EditorGraph.HasSound(state))
            {
                var sound = Open(g => g.Audio(from, until), "-map \"[a]\" -vn -ac 2 -ar 48000 -c:a pcm_s16le -f s16le pipe:1");
                speaker = TryOpenSpeaker(sound.StandardOutput.BaseStream);
            }
            Stopwatch? clock = null;
            foreach (var picture in ready.GetConsumingEnumerable(ct))
            {
                if (clock == null)
                {
                    speaker?.Play();
                    // The speaker needs a moment. Start the clock when sound is really heard, or lips are ahead of the voice.
                    for (int i = 0; speaker != null && i < 60 && speaker.GetPosition() == 0 && !ct.IsCancellationRequested; i++) Thread.Sleep(10);
                    clock = Stopwatch.StartNew();
                    _ui.Post(_ => { if (!ct.IsCancellationRequested) Started?.Invoke(); }, null);
                }
                double wait = picture.Time - from - clock.Elapsed.TotalSeconds;
                if (wait > 0.001) Thread.Sleep((int)(wait * 1000));
                else if (wait < -0.12) { picture.Picture.Dispose(); continue; } // slow PC: leave pictures out, keep the sound running
                _ui.Post(_ =>
                {
                    if (ct.IsCancellationRequested) picture.Picture.Dispose();
                    else FrameReady?.Invoke(picture.Picture, picture.Time);
                }, null);
            }
        }
        finally
        {
            try { speaker?.Dispose(); } catch { /* unplugged */ }
            foreach (var p in processes) Kill(p);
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
        playing.Cancel();
        Stopped?.Invoke();
    }

    private Process Start(string args, string folder)
    {
        var process = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpeg, args) };
        process.StartInfo.WorkingDirectory = folder;
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
        SystemInterop.DisablePowerThrottling(process);
        process.BeginErrorReadLine();
        return process;
    }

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

using System.Diagnostics;
using System.Drawing.Imaging;
using System.Globalization;
using NAudio.Wave;

namespace ApnaRecorder;

/// <summary>Shows single frames and plays the edit with sound, both decoded by FFmpeg.</summary>
public sealed class EditorPreview : IDisposable
{
    private const int PlayFps = 20;
    private readonly string _ffmpeg;
    private readonly SynchronizationContext _ui = SynchronizationContext.Current!;
    private CancellationTokenSource? _playing;
    private (Clip Clip, double Time)? _wanted;
    private bool _loadingFrame;

    /// <summary>Raised on the UI thread. The receiver owns the picture.</summary>
    public event Action<Bitmap>? FrameReady;
    public event Action<double>? PositionChanged;
    public event Action? Stopped;

    public bool IsPlaying => _playing != null;
    public Size PictureSize { get; set; } = new(640, 360);

    public EditorPreview(string ffmpeg) => _ffmpeg = ffmpeg;

    /// <summary>While the user drags along the timeline only the newest position is loaded.</summary>
    public async void ShowFrame(Clip clip, double fileTime)
    {
        _wanted = (clip, fileTime);
        if (_loadingFrame) return;
        _loadingFrame = true;
        try
        {
            while (_wanted is { } next)
            {
                _wanted = null;
                // The very last instant has no picture any more; step back one frame.
                double time = Math.Max(0, Math.Min(next.Time, next.Clip.Media.Duration - 1.5 / next.Clip.Media.Fps));
                var picture = await Task.Run(() => LoadFrame(next.Clip.Media.File, time, PictureSize));
                if (picture == null) continue;
                if (IsPlaying) picture.Dispose(); else FrameReady?.Invoke(picture);
            }
        }
        catch { /* preview only */ }
        finally { _loadingFrame = false; }
    }

    private static string Fit(Size size) =>
        $"scale={size.Width}:{size.Height}:force_original_aspect_ratio=decrease:flags=fast_bilinear," +
        $"pad={size.Width}:{size.Height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=bgr0";

    private Bitmap? LoadFrame(string file, double time, Size size)
    {
        using var process = Start(string.Create(CultureInfo.InvariantCulture,
            $"-hide_banner -loglevel error -ss {time:0.###} -i {Ffmpeg.Quote(file)} -frames:v 1 -vf {Fit(size)} -an -f rawvideo pipe:1"));
        var data = new byte[size.Width * size.Height * 4];
        return ReadFull(process.StandardOutput.BaseStream, data) == data.Length ? ToBitmap(data, size) : null;
    }

    public void Play(EditProject project, double from)
    {
        Stop();
        if (project.Clips.Count == 0) return;
        var cancel = _playing = new CancellationTokenSource();
        var clips = project.Clips.ToList();
        var start = project.Locate(from)!.Value;
        double position = project.StartOf(start.Index);
        var size = PictureSize;
        _ = Task.Run(() =>
        {
            try
            {
                for (int i = start.Index; i < clips.Count && !cancel.IsCancellationRequested; i++)
                {
                    double fileTime = i == start.Index ? start.FileTime : clips[i].In;
                    PlayClip(clips[i], fileTime, position, size, cancel.Token);
                    position += clips[i].Length;
                }
            }
            catch { /* preview only */ }
            _ui.Post(_ =>
            {
                if (_playing != cancel) return;
                _playing = null;
                Stopped?.Invoke();
            }, null);
        });
    }

    private void PlayClip(Clip clip, double fileTime, double clipPosition, Size size, CancellationToken ct)
    {
        double length = clip.Out - fileTime;
        if (length < 0.05) return;
        string range = string.Create(CultureInfo.InvariantCulture, $"-hide_banner -loglevel error -ss {fileTime:0.###} -t {length:0.###} -i {Ffmpeg.Quote(clip.Media.File)}");
        using var video = Start($"{range} -an -vf fps={PlayFps},{Fit(size)} -f rawvideo pipe:1");
        using var audio = clip.Media.HasAudio ? Start($"{range} -vn -ac 2 -ar 44100 -c:a pcm_s16le -f s16le pipe:1") : null;
        using var stopBoth = ct.Register(() => { Kill(video); if (audio != null) Kill(audio); });
        using var speaker = audio == null ? null : TryOpenSpeaker(audio.StandardOutput.BaseStream);

        var data = new byte[size.Width * size.Height * 4];
        Stopwatch? clock = null;
        for (int n = 0; !ct.IsCancellationRequested && ReadFull(video.StandardOutput.BaseStream, data) == data.Length; n++)
        {
            if (clock == null) { speaker?.Play(); clock = Stopwatch.StartNew(); }
            double due = n / (double)PlayFps, wait = due - clock.Elapsed.TotalSeconds;
            if (wait > 0) Thread.Sleep((int)(wait * 1000));
            else if (wait < -0.2) continue; // slow PC: skip pictures, keep the sound running
            var picture = ToBitmap(data, size);
            double now = clipPosition + fileTime - clip.In + due;
            _ui.Post(_ =>
            {
                if (ct.IsCancellationRequested) { picture.Dispose(); return; }
                FrameReady?.Invoke(picture);
                PositionChanged?.Invoke(now);
            }, null);
        }
        Kill(video);
        if (audio != null) Kill(audio);
    }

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
        public WaveFormat WaveFormat { get; } = new(44100, 16, 2);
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

    private Process Start(string args)
    {
        var process = new Process { StartInfo = Ffmpeg.StartInfo(_ffmpeg, args) };
        process.ErrorDataReceived += (_, _) => { };
        process.Start();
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

    public void Dispose() => Stop();
}

using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <param name="Format">mp4, mov, gif, m4a, mp3 or wav.</param>
/// <param name="ShortSide">1080 = Full HD in every shape, 0 = like the first video.</param>
/// <param name="Fps">0 = like the videos.</param>
/// <param name="Kbps">0 = chosen by quality and size.</param>
public sealed record ExportOptions(string Format, int ShortSide, int Fps, QualityPreset Quality, int Kbps, string Encoder)
{
    public bool IsSound => Format is "m4a" or "mp3" or "wav";
}

/// <summary>
/// Writes the finished video. The time line is divided into pieces. Pieces that are the same as in the
/// original file are copied, which takes no time and loses no quality; all others are calculated,
/// several at once, because most filters use only one processor core.
/// </summary>
public sealed class EditExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly string _ffmpeg, _folder;
    private readonly EditState _state;
    private readonly ExportOptions _options;
    private readonly Action<double> _progress;
    private readonly CancellationToken _ct;
    private readonly Size _canvas;
    private readonly int _fps;
    private int _kbps;

    /// <summary>Part of the video that could be copied, 0..1.</summary>
    public double Copied { get; private set; }

    /// <param name="folder">Empty folder for unfinished parts, on the drive of the finished video.</param>
    public EditExport(string ffmpeg, EditState state, ExportOptions options, string folder, Action<double> progress, CancellationToken ct)
    {
        _ffmpeg = ffmpeg;
        _state = state;
        _folder = folder;
        _progress = progress;
        _ct = ct;
        if (options.Format == "gif") // a bigger GIF would be many times larger than the video
            options = options with { ShortSide = Math.Min(480, Smaller(state.Canvas(options.ShortSide))), Fps = Math.Min(15, options.Fps > 0 ? options.Fps : 12), Quality = QualityPreset.High };
        _options = options;
        _canvas = state.Canvas(options.ShortSide);
        _fps = options.Fps > 0 ? options.Fps : state.Fps;
        _kbps = options.Kbps > 0 ? options.Kbps : Ffmpeg.BitrateKbps(_canvas.Width, _canvas.Height, _fps, options.Quality);
    }

    private static int Smaller(Size s) => Math.Min(s.Width, s.Height);

    /// <summary>Size in MB to expect, for the user.</summary>
    public static double ExpectedMegabytes(EditState state, ExportOptions o)
    {
        if (o.Format == "wav") return state.Length * 48000 * 4 / 1e6;
        if (o.IsSound) return state.Length * 192 / 8000;
        var canvas = state.Canvas(o.ShortSide);
        int kbps = o.Kbps > 0 ? o.Kbps : Ffmpeg.BitrateKbps(canvas.Width, canvas.Height, o.Fps > 0 ? o.Fps : state.Fps, o.Quality);
        return state.Length * (kbps + 160) / 8000;
    }

    private sealed record Piece(int From, int Count, string? CopyFile = null, int CopyFrame = 0)
    {
        public string File = "";
        public double Done; // pictures, for the progress bar
    }

    public async Task RunAsync(string output)
    {
        Directory.CreateDirectory(_folder);
        double soundPart = 0;
        double length = Math.Max(0.1, _state.Length);
        bool sound = _options.Format != "gif" && EditorGraph.HasSound(_state);
        if (_options.IsSound)
        {
            await SoundAsync(output, _options.Format, s => _progress(Math.Clamp(s / length, 0, 1)));
            return;
        }
        var soundFile = Path.Combine(_folder, "sound.m4a");
        using var failed = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        var soundTask = sound ? SoundAsync(soundFile, "m4a", s => soundPart = Math.Clamp(s / length, 0, 1), failed.Token) : Task.CompletedTask;

        List<Piece> pieces;
        try
        {
            try { pieces = await PicturesAsync(_options.Encoder, () => soundPart); }
            catch (InvalidOperationException) when (_options.Encoder != "libopenh264" && !_ct.IsCancellationRequested)
            {
                // Hardware encoders refuse unusual picture sizes; the software encoder takes everything.
                pieces = await PicturesAsync("libopenh264", () => soundPart);
            }
        }
        catch
        {
            failed.Cancel(); // or it goes on writing into a folder that is being deleted
            try { await soundTask; } catch { /* the first problem is the one to show */ }
            throw;
        }
        await soundTask;

        var list = new StringBuilder("ffconcat version 1.0\n");
        foreach (var p in pieces)
            list.Append(Inv, $"file '{Path.GetFileName(p.File)}'\nduration {p.Count / (double)_fps:0.######}\n");
        var listFile = Path.Combine(_folder, "list.txt");
        await File.WriteAllTextAsync(listFile, list.ToString(), _ct);
        string joined = $"-hide_banner -loglevel error -y -f concat -safe 0 -i {Ffmpeg.Quote(listFile)} ";
        if (_options.Format == "gif")
            await FfmpegAsync(joined + "-filter_complex \"split[a][b];[a]palettegen=stats_mode=diff[p];[b][p]paletteuse=dither=bayer:bayer_scale=4\" " +
                           $"-f gif {Ffmpeg.Quote(output)}");
        else
            await FfmpegAsync(joined + (sound ? $"-i {Ffmpeg.Quote(soundFile)} -map 0:v -map 1:a " : "-map 0:v ") +
                           $"-c copy -movflags +faststart -f {_options.Format} {Ffmpeg.Quote(output)}");
        _progress(1);
    }

    // --------------------------------------------------------------- planning

    private int Total => Math.Max(1, (int)Math.Round(_state.Length * _fps));

    private List<Piece> Plan(bool copy)
    {
        var result = new List<Piece>();
        int done = 0;
        void Calculate(int to)
        {
            // Pieces of about 10 seconds and few files each: enough work for all cores, little memory.
            while (done < to)
            {
                int next = Math.Min(to, done + _fps * 10);
                if (to - next < _fps * 3) next = to;
                var starts = Enumerable.Range(0, _state.Clips.Count).Select(i => (int)Math.Round(_state.StartOf(i) * _fps)).Where(f => f > done && f < next).ToList();
                if (starts.Count > 6) next = starts[6];
                result.Add(new Piece(done, next - done));
                done = next;
            }
        }
        if (copy)
            foreach (var c in Copies().OrderBy(c => c.From))
            {
                Calculate(c.From);
                result.Add(c);
                done = c.From + c.Count;
            }
        Calculate(Total);
        return result;
    }

    /// <summary>Parts that look exactly like the original file.</summary>
    private List<Piece> Copies()
    {
        var result = new List<Piece>();
        if (_options.Kbps > 0 || _options.Quality == QualityPreset.SmallFile || _options.Format == "gif") return result;
        var known = new Dictionary<string, List<int>?>();
        for (int i = 0; i < _state.Clips.Count; i++)
        {
            var c = _state.Clips[i];
            if (!c.IsPlainPicture || new Size(c.Media.Width, c.Media.Height) != _canvas || Math.Abs(c.Media.Fps - _fps) > 0.02) continue;
            if (!known.TryGetValue(c.Media.File, out var keys)) known[c.Media.File] = keys = Mp4File.KeyFrames(c.Media.File, _fps);
            if (keys == null) continue;
            int start = (int)Math.Round(_state.StartOf(i) * _fps), end = (int)Math.Round(_state.EndOf(i) * _fps), first = (int)Math.Round(c.In * _fps);
            // Transitions and everything with something on top has to be calculated.
            var busy = new List<(int From, int To)> { (start, start + (int)Math.Ceiling(_state.OverlapAt(i) * _fps)), (end - (int)Math.Ceiling(_state.OverlapAt(i + 1) * _fps), end + 1) };
            busy.AddRange(_state.Overlays.Select(o => ((int)Math.Floor(o.Start * _fps) - 1, (int)Math.Ceiling(o.End * _fps) + 1)));
            int at = start;
            foreach (var (from, to) in busy.OrderBy(b => b.From))
            {
                AddCopy(at, Math.Min(from, end));
                at = Math.Max(at, to);
            }

            void AddCopy(int from, int to)
            {
                int key = keys.Find(k => k >= first + from - start);
                int begin = key - first + start;
                to = Math.Min(to, start + keys[^1] - first);
                if (key < first + from - start || to - begin < _fps) return; // no key frame, or not worth it
                result.Add(new Piece(begin, to - begin, c.Media.File, key));
            }
        }
        return result;
    }

    // --------------------------------------------------------------- working

    private async Task<List<Piece>> PicturesAsync(string encoder, Func<double> soundPart)
    {
        var pieces = Plan(copy: true);
        if (pieces.Any(p => p.CopyFile != null))
        {
            // Copied and calculated parts can only be joined when their H.264 headers are the same. Some encoders write the
            // bitrate into it, and the recording may have been made with another quality: try each with the smallest piece.
            foreach (var p in pieces.Where(p => p.CopyFile != null)) await CopyAsync(p);
            bool Same()
            {
                var headers = pieces.Where(p => p.File.Length > 0).Select(p => Convert.ToHexString(Mp4File.AvcConfig(p.File))).Distinct().ToList();
                return headers.Count == 1 && headers[0].Length > 0;
            }
            bool fits = Same();
            if (fits && pieces.Where(p => p.CopyFile == null).OrderBy(p => p.Count).FirstOrDefault() is { } test)
            {
                int wanted = _kbps;
                foreach (int kbps in new[] { wanted }.Concat(new[] { QualityPreset.High, QualityPreset.Balanced, QualityPreset.SmallFile }
                             .Select(q => Ffmpeg.BitrateKbps(_canvas.Width, _canvas.Height, _fps, q))).Distinct())
                {
                    _kbps = kbps;
                    await CalculateAsync(test, encoder);
                    if (fits = Same()) break;
                }
                if (!fits) _kbps = wanted;
            }
            if (!fits) pieces = Plan(copy: false);
        }
        Copied = pieces.Where(p => p.CopyFile != null).Sum(p => p.Count) / (double)Total;
        var work = pieces.Where(p => p.File.Length == 0).ToList();
        double all = Math.Max(1, work.Sum(p => p.Count));
        bool memory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes > 6e9;
        // With few processor threads only one at a time: saving takes longer, but the preview and the editing stay fluent meanwhile.
        using var free = new SemaphoreSlim(Math.Clamp(Environment.ProcessorCount <= 4 ? 1 : Environment.ProcessorCount / 2, 1, memory && _canvas.Width * _canvas.Height < 4_000_000 ? 3 : 2));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(_ct);
        await Task.WhenAll(work.Select(async p =>
        {
            await free.WaitAsync(stop.Token);
            try { await CalculateAsync(p, encoder, stop.Token, () => _progress(Math.Clamp(work.Sum(x => x.Done) / all * 0.93 + soundPart() * 0.05, 0, 0.98))); }
            catch { stop.Cancel(); throw; }
            finally { free.Release(); }
        }));
        return pieces;
    }

    private async Task CalculateAsync(Piece p, string encoder, CancellationToken? ct = null, Action? moved = null)
    {
        // Every piece has its own folder for its helper files.
        var folder = Path.Combine(_folder, "p" + p.From);
        Directory.CreateDirectory(folder);
        var graph = new EditorGraph(_state, folder);
        graph.Video(p.From / (double)_fps, (p.From + p.Count) / (double)_fps, p.Count, _canvas, _fps, Ffmpeg.InputPixelFormat(encoder), pictures: true);
        var file = Path.Combine(_folder, $"piece{p.From}.mp4");
        string args = "-hide_banner -loglevel error -nostats -progress pipe:1 -y " + graph.Inputs + graph.FilterArgs("filter.txt") +
                      string.Create(Inv, $"-map \"[v]\" -an -frames:v {p.Count} -fps_mode passthrough {Ffmpeg.CodecArgs(encoder)} -b:v {_kbps}k -maxrate {_kbps * 3 / 2}k -bufsize {_kbps * 2}k -g {_fps * 2} ") +
                      Ffmpeg.Quote(file);
        await FfmpegAsync(args, folder, ct, seconds => { p.Done = Math.Min(p.Count, seconds * _fps); moved?.Invoke(); });
        p.Done = p.Count;
        p.File = file;
    }

    private async Task CopyAsync(Piece p)
    {
        var file = Path.Combine(_folder, $"copy{p.From}.mp4");
        // Half a picture later than the key frame: rounding must not lead to the key frame before it.
        await FfmpegAsync(string.Create(Inv, $"-hide_banner -loglevel error -y -ss {(p.CopyFrame + 0.5) / _fps:0.######} -i {Ffmpeg.Quote(p.CopyFile!)} ") +
                       $"-map 0:v:0 -an -c copy -frames:v {p.Count} -avoid_negative_ts make_zero {Ffmpeg.Quote(file)}");
        p.File = file;
    }

    private async Task SoundAsync(string output, string format, Action<double> progress, CancellationToken? ct = null)
    {
        var folder = Path.Combine(_folder, "sound");
        Directory.CreateDirectory(folder);
        var graph = new EditorGraph(_state, folder);
        graph.Audio(0, _state.Length);
        string codec = format switch
        {
            "mp3" => "-c:a mp3_mf -b:a 192k -f mp3", // MP3 encoder that is part of Windows
            "wav" => "-c:a pcm_s16le -f wav",
            _ => $"-c:a aac -b:a {(_options.IsSound ? 192 : 160)}k -movflags +faststart -f ipod"
        };
        await FfmpegAsync("-hide_banner -loglevel error -nostats -progress pipe:1 -y " + graph.Inputs + graph.FilterArgs("filter.txt") +
                       $"-map \"[a]\" -vn {codec} {Ffmpeg.Quote(output)}", folder, ct, progress);
    }

    private async Task FfmpegAsync(string args, string? folder = null, CancellationToken? ct = null, Action<double>? progress = null)
    {
        var (exit, log) = await Ffmpeg.RunAsync(_ffmpeg, args, TimeSpan.FromHours(12), ct ?? _ct, progress, folder, background: true);
        if (exit != 0) throw new InvalidOperationException(log.Length > 1200 ? log[^1200..] : log);
    }
}

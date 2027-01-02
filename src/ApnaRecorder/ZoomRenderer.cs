using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <summary>From <paramref name="Seconds"/> on, the picture glides to <paramref name="View"/> (part of the finished video, in pixels).</summary>
public sealed record ZoomStep(double Seconds, RectangleF View);

/// <summary>
/// Adds smooth zoom after recording. While recording, the full picture is
/// captured without interruption and only the moment and place of each zoom is
/// noted, so zooming costs no speed and leaves no cut. When the recording stops,
/// only the zoomed parts are rendered again; the rest is copied untouched.
/// </summary>
public static class ZoomRenderer
{
    public const double GlideSeconds = 0.6;

    /// <summary>A file with a part of the finished video.</summary>
    public sealed record Part(string File, double Seconds);

    /// <param name="startView">Picture part visible when this video starts (full picture = not zoomed).</param>
    /// <param name="webcam">Webcam picture inside the video, from which second on; it stays in place while the rest zooms.</param>
    /// <param name="webcamVisible">Seconds during which the webcam picture was on. Null = always.</param>
    /// <returns>The files that make up the video, in order.</returns>
    public static async Task<List<Part>> RenderAsync(string ffmpeg, string video, string workFolder, double duration,
        RectangleF startView, IReadOnlyList<ZoomStep> steps, RecordingSettings s, CaptureMethod method,
        IReadOnlyList<(double At, Rectangle Box)>? webcam, IReadOnlyList<(double From, double To)>? webcamVisible = null, Action<double>? progress = null, Action<string>? report = null)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        var full = new RectangleF(0, 0, w, h);
        var ranges = ZoomedRanges(startView, steps, full, duration);
        if (ranges.Count == 0) return new List<Part> { new(video, duration) };

        var folder = Path.Combine(workFolder, Path.GetFileNameWithoutExtension(video) + "-zoom");
        Directory.CreateDirectory(folder);
        var pieces = await SplitAsync(ffmpeg, video, folder, ranges, duration);
        bool Zoomed(Piece p) => ranges.Any(r => p.Start < r.End && p.End > r.Start);
        report?.Invoke($"  zoomed: {ranges.Sum(r => r.End - r.Start):0} of {duration:0} s, {pieces.Count(Zoomed)} of {pieces.Count} piece(s) are made again, the others are copied");

        double total = Math.Max(0.1, pieces.Where(Zoomed).Sum(p => p.End - p.Start));
        var done = new double[pieces.Count];
        // Reading the video with the graphics chip takes work from the processor, but it is not faster on every PC. So the first pieces are
        // made in both ways, and the PC remembers which one was quicker.
        bool? chip = StartCache.Get("zoomread", s.Encoder ?? "") is { } known ? known == "chip" : null;
        int lanes = Math.Clamp(Environment.ProcessorCount / 2, 1, 4); // the zoom filter uses only one processor core

        async Task<double> RenderAll(List<Piece> wanted, bool byChip)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var free = new SemaphoreSlim(lanes);
            await Task.WhenAll(wanted.Select(async p =>
            {
                await free.WaitAsync();
                try
                {
                    int i = pieces.IndexOf(p);
                    p.Rendered = Path.Combine(folder, $"zoomed{i}.mp4");
                    void Moved(double sec) { done[i] = Math.Min(sec, p.End - p.Start); progress?.Invoke(Math.Clamp(done.Sum() / total, 0, 1)); }
                    Task Render(bool hardware) => RenderPieceAsync(ffmpeg, p, w, h, startView, steps, s, method, webcam, webcamVisible ?? new[] { (0.0, duration) }, hardware, Moved);
                    if (!byChip) { await Render(false); return; }
                    try { await Render(true); }
                    catch (Exception ex)
                    {
                        if (chip != false) report?.Invoke("  reading with the graphics chip did not work, the processor does it: " + ex.Message.ReplaceLineEndings(" ")[..Math.Min(200, ex.Message.ReplaceLineEndings(" ").Length)]);
                        chip = false;
                        await Render(false);
                    }
                }
                finally { free.Release(); }
            }));
            return wanted.Sum(p => p.End - p.Start) / Math.Max(0.01, watch.Elapsed.TotalSeconds);
        }

        var open = pieces.Where(Zoomed).ToList();
        if (chip == null && open.Count >= lanes * 4)
        {
            double plain = await RenderAll(open.Take(lanes).ToList(), false), helped = await RenderAll(open.Skip(lanes).Take(lanes).ToList(), true);
            open = open.Skip(lanes * 2).ToList();
            chip = chip != false && helped > plain;
            StartCache.Set("zoomread", s.Encoder ?? "", chip == true ? "chip" : "processor");
            report?.Invoke($"  zoom speed: {plain * s.Fps:0} pictures per second with the processor, {helped * s.Fps:0} when the graphics chip reads the video");
        }
        if (open.Count > 0)
        {
            double speed = await RenderAll(open, chip == true);
            report?.Invoke($"  zoom: {speed * s.Fps:0} pictures per second, {lanes} at the same time, video read by the {(chip == true ? "graphics chip" : "processor")}");
        }

        // Copied and rendered parts may only be joined when they are decoded in the same way.
        // They normally are (same encoder, same settings); if not, render every part.
        var header = Mp4File.AvcConfig(pieces.First(p => p.Rendered != null).Rendered!);
        var other = pieces.Where(p => p.Rendered == null && !Mp4File.SameDecoding(Mp4File.AvcConfig(p.File), header)).ToList();
        if (other.Count > 0)
        {
            report?.Invoke($"  THE PIECES DO NOT FIT TOGETHER, so the whole video is made again. Copied: {Convert.ToHexString(Mp4File.AvcConfig(other[0].File))}, made: {Convert.ToHexString(header)}");
            total += pieces.Where(p => p.Rendered == null).Sum(p => p.End - p.Start);
            await RenderAll(pieces.Where(p => p.Rendered == null).ToList(), chip == true);
        }
        // The sound may go on a little longer than the picture; then the last picture stays.
        return pieces.Select((p, i) => new Part(p.Rendered ?? p.File, (i == pieces.Count - 1 ? Math.Max(p.End, duration) : p.End) - p.Start)).ToList();
    }

    // ------------------------------------------------------------- planning

    public static List<(double Start, double End)> ZoomedRanges(RectangleF startView, IReadOnlyList<ZoomStep> steps,
        RectangleF full, double duration)
    {
        var ranges = new List<(double Start, double End)>();
        double? open = IsFull(startView, full) ? null : 0;
        foreach (var step in steps)
        {
            if (IsFull(step.View, full))
            {
                if (open is { } from) ranges.Add((from, step.Seconds + GlideSeconds));
                open = null;
            }
            else open ??= step.Seconds;
        }
        if (open is { } last) ranges.Add((last, duration));

        // Zooms close together become one range: fewer parts to split and join.
        var merged = new List<(double Start, double End)>();
        foreach (var r in ranges.Where(r => r.Start < duration))
        {
            var range = (r.Start, End: Math.Min(r.End, duration));
            if (merged.Count > 0 && range.Start - merged[^1].End < 5) merged[^1] = (merged[^1].Start, range.End);
            else merged.Add(range);
        }
        return merged;
    }

    private static bool IsFull(RectangleF view, RectangleF full) => view.Width >= full.Width - 1;

    private sealed class Piece
    {
        public required string File;
        public double Start, End;
        public string? Rendered;
    }

    /// <summary>Cuts the video at key frames around the zoomed ranges, without re-encoding.</summary>
    private static async Task<List<Piece>> SplitAsync(string ffmpeg, string video, string folder,
        List<(double Start, double End)> ranges, double duration)
    {
        // A cut lands on the next key frame (one every 2 seconds), so ask 2 seconds early.
        // Long zoomed parts are cut into pieces of about 10 seconds, so all processor cores get work.
        var cuts = ranges.SelectMany(r => Enumerable.Range(1, (int)((r.End - r.Start) / 10)).Select(n => r.Start + n * 10.0)
                .Where(t => t < r.End - 4).Concat(new[] { r.Start - 2.05, r.End })).Where(t => t > 0.5 && t < duration - 0.5)
            .Distinct().OrderBy(t => t).Select(t => t.ToString("0.###", CultureInfo.InvariantCulture)).ToList();
        if (cuts.Count == 0) return new List<Piece> { new() { File = video, Start = 0, End = duration } };

        var csv = Path.Combine(folder, "parts.csv");
        await RunOrThrow(ffmpeg, $"-hide_banner -loglevel error -y -i {Ffmpeg.Quote(video)} -map 0:v -c copy -f segment " +
            $"-segment_times {string.Join(",", cuts)} -reset_timestamps 1 -segment_list {Ffmpeg.Quote(csv)} -segment_list_type csv " +
            Ffmpeg.Quote(Path.Combine(folder, "part%d.mp4")));
        var pieces = (await File.ReadAllLinesAsync(csv)).Where(l => l.Contains(',')).Select(l =>
        {
            var f = l.Split(',');
            return new Piece
            {
                File = Path.Combine(folder, Path.GetFileName(f[0].Trim('"'))),
                Start = double.Parse(f[1], CultureInfo.InvariantCulture),
                End = double.Parse(f[2], CultureInfo.InvariantCulture)
            };
        }).ToList();
        for (int i = 0; i + 1 < pieces.Count; i++) pieces[i].End = pieces[i + 1].Start; // no gaps
        return pieces;
    }

    // ------------------------------------------------------------ rendering

    private static async Task RenderPieceAsync(string ffmpeg, Piece piece, int w, int h, RectangleF startView,
        IReadOnlyList<ZoomStep> steps, RecordingSettings s, CaptureMethod method, IReadOnlyList<(double At, Rectangle Box)>? webcam,
        IReadOnlyList<(double From, double To)> camVisible, bool byChip, Action<double> progress)
    {
        var graph = new StringBuilder();
        string mask = "";
        graph.Append($"[0:v]{(byChip ? "format=nv12,format=yuv420p," : "")}fps={s.Fps}");
        string zoom = $"zoompan=z='{w}/({Glide(startView, steps, piece, r => r.Width)})':" +
                      $"x='{Glide(startView, steps, piece, r => r.X)}':y='{Glide(startView, steps, piece, r => r.Y)}':" +
                      $"d=1:s={w}x{h}:fps={s.Fps}";
        // Only while the camera was really on; otherwise a piece of the unzoomed screen would stick there. Once for each place it had.
        var places = new List<(Rectangle Box, List<(double From, double To)> Shown)>();
        for (int i = 0; webcam != null && i < webcam.Count; i++)
        {
            double begin = webcam[i].At, end = i + 1 < webcam.Count ? webcam[i + 1].At : double.MaxValue;
            // Half a picture earlier, so the picture in which it changes belongs to one place only.
            var shown = camVisible.Select(v => (From: Math.Max(v.From, begin - 0.5 / s.Fps), To: Math.Min(v.To, end - 0.5 / s.Fps)))
                .Where(v => v.To > v.From && v.To > piece.Start && v.From < piece.End).ToList();
            if (shown.Count > 0) places.Add((webcam[i].Box, shown));
        }
        if (places.Count > 0)
        {
            bool cutOut = s.WebcamLook.HasOutline && s.WebcamLook.Shape is not (OverlayMask.Rectangle or OverlayMask.Square);
            if (cutOut)
            {
                // Around a round picture the zoomed screen has to be visible.
                var (c, file) = (places[0].Box, piece.Rendered + ".mask");
                await File.WriteAllBytesAsync(file, EditorShape.Mask(new Overlay { Mask = s.WebcamLook.Shape }, c.Width, c.Height));
                mask = $"-f rawvideo -pixel_format gray -video_size {c.Width}x{c.Height} -framerate {s.Fps} -i {Ffmpeg.Quote(file)} ";
            }
            // The webcam is already in the recorded picture. It is cut out for its fixed place, and its old place is filled with the colours beside it,
            // or the zoom would show it a second time, larger and behind the first.
            var onTop = new StringBuilder();
            string screen = "full0", zoomed = "z0";
            graph.Append($",split={places.Count + 1}[full0]{string.Concat(places.Select((_, i) => $"[src{i}]"))};");
            if (cutOut && places.Count > 1) graph.Append($"[1:v]split={places.Count}{string.Concat(places.Select((_, i) => $"[mask{i}]"))};");
            for (int i = 0; i < places.Count; i++)
            {
                var (c, shown) = places[i];
                string enable = EnableDuring(shown, piece.Start);
                const int Rim = 4; // the encoder smears its edge a little
                int left = Math.Max(0, c.X - Rim), top = Math.Max(0, c.Y - Rim), wide = Math.Min(w - left, c.Width + 2 * Rim), high = Math.Min(h - top, c.Height + 2 * Rim);
                int strip = Math.Min(32, left >= 32 ? 32 : Math.Max(0, w - left - wide)) / 2 * 2, from = left >= 32 ? left - strip : left + wide;
                if (strip >= 8)
                {
                    graph.Append($"[{screen}]split[base{i}][beside{i}];[beside{i}]crop={strip}:{high}:{from}:{top},scale=8:{high}:flags=area,scale={wide}:{high}:flags=bilinear[fill{i}];" +
                                 $"[base{i}][fill{i}]overlay={left}:{top}:enable='{enable}'[full{i + 1}];");
                    screen = $"full{i + 1}";
                }
                onTop.Append($";[src{i}]crop={c.Width}:{c.Height}:{c.X}:{c.Y}{(cutOut ? $",format=yuva420p[whole{i}];[whole{i}][{(places.Count > 1 ? $"mask{i}" : "1:v")}]alphamerge" : "")}[cam{i}];" +
                             $"[{zoomed}][cam{i}]overlay={c.X}:{c.Y}:enable='{enable}'{(i < places.Count - 1 ? $"[z{i + 1}]" : "")}");
                zoomed = $"z{i + 1}";
            }
            graph.Append($"[{screen}]{zoom}[z0]{onTop}");
        }
        else
            graph.Append("," + zoom);
        graph.Append($",format={Ffmpeg.InputPixelFormat(s.Encoder!)},{CaptureCommand.ColourTags(method)}[v]");

        // Long zoom paths do not fit on a command line, so the filter goes through a file.
        var graphFile = piece.Rendered + ".txt";
        await File.WriteAllTextAsync(graphFile, graph.ToString());
        await RunOrThrow(ffmpeg, $"-hide_banner -loglevel error -nostats -progress pipe:1 -y {(byChip ? "-hwaccel d3d11va " : "")}-i {Ffmpeg.Quote(piece.File)} {mask}" +
            $"-/filter_complex {Ffmpeg.Quote(graphFile)} -map \"[v]\" -fps_mode cfr -r {s.Fps} " +
            $"{CaptureCommand.EncoderArgs(s, w, h)}-an -video_track_timescale {CaptureCommand.TimeScale} {Ffmpeg.Quote(piece.Rendered!)}", progress, byChip ? TimeSpan.FromMinutes(5) : null);
    }

    private static string EnableDuring(List<(double From, double To)> times, double pieceStart) => Sum(times.Select(v =>
        string.Create(CultureInfo.InvariantCulture, $"between(t,{v.From - pieceStart:0.###},{v.To - pieceStart:0.###})")).ToList(), 0, times.Count);

    /// <summary>
    /// One value over time: start value plus one soft step per zoom. Because the
    /// steps are added up, a new zoom during a running one still moves smoothly.
    /// </summary>
    public static string Glide(RectangleF startView, IReadOnlyList<ZoomStep> steps, double from, double to, Func<RectangleF, float> pick)
    {
        double value = pick(startView), previous = value;
        var moves = new List<string>();
        foreach (var step in steps)
        {
            double target = pick(step.View), change = target - previous;
            previous = target;
            if (step.Seconds >= to) break;
            if (Math.Abs(change) < 0.01) continue;
            if (step.Seconds + GlideSeconds <= from) { value += change; continue; } // finished before this part
            double at = step.Seconds - from;
            moves.Add(string.Create(CultureInfo.InvariantCulture,
                $"({change:0.##})*(st(0,clip((it-({at:0.###}))/{GlideSeconds:0.###},0,1));ld(0)*ld(0)*(3-2*ld(0)))"));
        }
        moves.Insert(0, value.ToString("0.##", CultureInfo.InvariantCulture));
        return Sum(moves, 0, moves.Count);
    }

    // FFmpeg allows only about 100 nested operations, and a+b+c+... nests once per "+".
    // Adding in pairs, (a+b)+(c+d), stays flat even for hundreds of zoom moves.
    private static string Sum(List<string> terms, int from, int to)
    {
        if (to - from == 1) return terms[from];
        int middle = (from + to) / 2;
        return "(" + Sum(terms, from, middle) + "+" + Sum(terms, middle, to) + ")";
    }

    private static string Glide(RectangleF startView, IReadOnlyList<ZoomStep> steps, Piece piece, Func<RectangleF, float> pick) =>
        Glide(startView, steps, piece.Start, piece.End, pick);

    private static async Task RunOrThrow(string ffmpeg, string args, Action<double>? progress = null, TimeSpan? limit = null)
    {
        var (exit, log) = await Ffmpeg.RunAsync(ffmpeg, args, limit ?? TimeSpan.FromHours(6), default, progress);
        if (exit != 0) throw new InvalidOperationException("Zoom rendering failed.\n" + log);
    }
}

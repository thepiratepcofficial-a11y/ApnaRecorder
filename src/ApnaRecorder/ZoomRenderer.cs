using System.Buffers.Binary;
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

    /// <param name="startView">Picture part visible when this video starts (full picture = not zoomed).</param>
    /// <param name="webcamBox">Webcam picture inside the video; it stays in place while the rest zooms.</param>
    /// <param name="webcamVisible">Seconds during which the webcam picture was on. Null = always.</param>
    public static async Task<string> RenderAsync(string ffmpeg, string video, string workFolder, double duration,
        RectangleF startView, IReadOnlyList<ZoomStep> steps, RecordingSettings s, CaptureMethod method,
        Rectangle? webcamBox, IReadOnlyList<(double From, double To)>? webcamVisible = null, Action<double>? progress = null)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        var full = new RectangleF(0, 0, w, h);
        var ranges = ZoomedRanges(startView, steps, full, duration);
        if (ranges.Count == 0) return video;

        var folder = Path.Combine(workFolder, Path.GetFileNameWithoutExtension(video) + "-zoom");
        Directory.CreateDirectory(folder);
        var pieces = await SplitAsync(ffmpeg, video, folder, ranges, duration);
        bool Zoomed(Piece p) => ranges.Any(r => p.Start < r.End && p.End > r.Start);

        double total = pieces.Where(Zoomed).Sum(p => p.End - p.Start), done = 0;
        async Task Render(Piece p, int number)
        {
            p.Rendered = Path.Combine(folder, $"zoomed{number}.mp4");
            await RenderPieceAsync(ffmpeg, p, w, h, startView, steps, s, method, webcamBox, webcamVisible ?? new[] { (0.0, duration) },
                sec => progress?.Invoke(Math.Clamp((done + sec) / Math.Max(0.1, total), 0, 1)));
            done += p.End - p.Start;
        }

        for (int i = 0; i < pieces.Count; i++)
            if (Zoomed(pieces[i])) await Render(pieces[i], i);

        // Copied and rendered parts may only be joined when their H.264 headers are the same.
        // They normally are (same encoder, same settings); if not, render every part.
        var header = Mp4Header.AvcConfig(pieces.First(p => p.Rendered != null).Rendered!);
        if (pieces.Any(p => p.Rendered == null && !Mp4Header.AvcConfig(p.File).AsSpan().SequenceEqual(header)))
        {
            total = duration; done = pieces.Where(p => p.Rendered != null).Sum(p => p.End - p.Start);
            for (int i = 0; i < pieces.Count; i++)
                if (pieces[i].Rendered == null) await Render(pieces[i], i);
        }
        if (pieces.Count == 1) return pieces[0].Rendered!;

        var list = new StringBuilder("ffconcat version 1.0\n");
        foreach (var p in pieces)
            list.Append("file '" + (p.Rendered ?? p.File).Replace('\\', '/').Replace("'", "'\\''") + "'\n")
                .Append(CultureInfo.InvariantCulture, $"duration {p.End - p.Start:0.######}\n");
        var listPath = Path.Combine(folder, "list.txt");
        await File.WriteAllTextAsync(listPath, list.ToString());
        var output = Path.Combine(workFolder, Path.GetFileNameWithoutExtension(video) + "-zoomed.mp4");
        await RunOrThrow(ffmpeg, $"-hide_banner -loglevel error -y -f concat -safe 0 -i {Ffmpeg.Quote(listPath)} -c copy {Ffmpeg.Quote(output)}");
        return output;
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
        var cuts = ranges.SelectMany(r => new[] { r.Start - 2.05, r.End }).Where(t => t > 0.5 && t < duration - 0.5)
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
        IReadOnlyList<ZoomStep> steps, RecordingSettings s, CaptureMethod method, Rectangle? cam,
        IReadOnlyList<(double From, double To)> camVisible, Action<double> progress)
    {
        var graph = new StringBuilder();
        graph.Append($"[0:v]fps={s.Fps}");
        string zoom = $"zoompan=z='{w}/({Glide(startView, steps, piece, r => r.Width)})':" +
                      $"x='{Glide(startView, steps, piece, r => r.X)}':y='{Glide(startView, steps, piece, r => r.Y)}':" +
                      $"d=1:s={w}x{h}:fps={s.Fps}";
        // Only while the camera was really on; otherwise a piece of the unzoomed screen would stick there.
        var shown = camVisible.Where(v => v.To > piece.Start && v.From < piece.End).ToList();
        if (cam is { } c && shown.Count > 0)
            graph.Append($",split[full][camsrc];[camsrc]crop={c.Width}:{c.Height}:{c.X}:{c.Y}[cam];[full]{zoom}[z];[z][cam]overlay={c.X}:{c.Y}" +
                         $":enable='{EnableDuring(shown, piece.Start)}'");
        else
            graph.Append("," + zoom);
        graph.Append($",format={Ffmpeg.InputPixelFormat(s.Encoder!)},{CaptureCommand.ColourTags(method)}[v]");

        // Long zoom paths do not fit on a command line, so the filter goes through a file.
        var graphFile = piece.Rendered + ".txt";
        await File.WriteAllTextAsync(graphFile, graph.ToString());
        await RunOrThrow(ffmpeg, $"-hide_banner -loglevel error -nostats -progress pipe:1 -y -i {Ffmpeg.Quote(piece.File)} " +
            $"-/filter_complex {Ffmpeg.Quote(graphFile)} -map \"[v]\" -fps_mode cfr -r {s.Fps} " +
            $"{CaptureCommand.EncoderArgs(s, w, h)}-an {Ffmpeg.Quote(piece.Rendered!)}", progress);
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

    private static async Task RunOrThrow(string ffmpeg, string args, Action<double>? progress = null)
    {
        var (exit, log) = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromHours(6), default, progress);
        if (exit != 0) throw new InvalidOperationException("Zoom rendering failed.\n" + log);
    }
}

/// <summary>Reads the H.264 header block of an MP4 file.</summary>
public static class Mp4Header
{
    public static byte[] AvcConfig(string path)
    {
        using var file = File.OpenRead(path);
        var head = new byte[16];
        while (file.Position + 8 <= file.Length)
        {
            long start = file.Position;
            file.ReadExactly(head, 0, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            if (size == 1) { file.ReadExactly(head, 8, 8); size = BinaryPrimitives.ReadInt64BigEndian(head.AsSpan(8)); }
            if (size == 0) size = file.Length - start;
            if (size < 8) break;
            if (head[4] == 'm' && head[5] == 'o' && head[6] == 'o' && head[7] == 'v')
            {
                var moov = new byte[size];
                file.Position = start;
                file.ReadExactly(moov, 0, moov.Length);
                int at = moov.AsSpan().IndexOf("avcC"u8);
                if (at < 4) break;
                int length = BinaryPrimitives.ReadInt32BigEndian(moov.AsSpan(at - 4));
                return moov.AsSpan(at, Math.Clamp(length - 4, 0, moov.Length - at)).ToArray();
            }
            file.Position = start + size;
        }
        return Array.Empty<byte>();
    }
}

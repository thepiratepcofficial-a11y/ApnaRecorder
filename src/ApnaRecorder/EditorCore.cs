using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>What the editor needs to know about a video file, read with "ffmpeg -i".</summary>
public sealed record MediaInfo(string File, double Duration, int Width, int Height, double Fps, bool HasAudio)
{
    public static async Task<MediaInfo> ReadAsync(string ffmpeg, string file)
    {
        var (_, text) = await Ffmpeg.RunAsync(ffmpeg, $"-hide_banner -i {Ffmpeg.Quote(file)}", TimeSpan.FromSeconds(30));
        return Parse(file, text) ?? throw new InvalidOperationException(
            $"\"{Path.GetFileName(file)}\" could not be opened as a video.");
    }

    public static MediaInfo? Parse(string file, string text)
    {
        var inv = CultureInfo.InvariantCulture;
        var duration = Regex.Match(text, @"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)");
        var video = text.Split('\n').FirstOrDefault(l => l.Contains(" Video: ") && !l.Contains("attached pic")) ?? "";
        var size = Regex.Match(video, @"[ ,](\d{2,5})x(\d{2,5})[ ,\r]");
        if (!duration.Success || !size.Success) return null;
        double seconds = int.Parse(duration.Groups[1].Value, inv) * 3600 + int.Parse(duration.Groups[2].Value, inv) * 60
                         + double.Parse(duration.Groups[3].Value, inv);
        var rate = Regex.Match(video, @"([\d.]+) fps");
        double fps = rate.Success && double.TryParse(rate.Groups[1].Value, NumberStyles.Float, inv, out var f) && f is > 0 and <= 240 ? f : 30;
        int w = int.Parse(size.Groups[1].Value, inv), h = int.Parse(size.Groups[2].Value, inv);
        var turn = Regex.Match(text, @"rotation of (-?\d+)"); // phone videos held upright
        if (turn.Success && Math.Abs(int.Parse(turn.Groups[1].Value, inv)) % 180 == 90) (w, h) = (h, w);
        return new MediaInfo(file, seconds, w, h, fps, text.Contains(" Audio: "));
    }
}

/// <summary>A kept part of a video file, from <paramref name="In"/> to <paramref name="Out"/> seconds.</summary>
public sealed record Clip(MediaInfo Media, double In, double Out)
{
    public double Length => Out - In;
}

/// <summary>
/// The edit: a list of kept parts, played one after another. Every action
/// (trim, remove a part, merge, reorder) only changes this list, so nothing is
/// written until export and every step can be undone.
/// </summary>
public sealed class EditProject
{
    private const double Shortest = 0.04; // parts shorter than a frame are dropped
    private readonly Stack<List<Clip>> _undo = new();

    public List<Clip> Clips { get; private set; } = new();
    public double Length => Clips.Sum(c => c.Length);
    public bool CanUndo => _undo.Count > 0;
    public event Action? Changed;

    private void Apply(List<Clip> clips)
    {
        _undo.Push(Clips);
        Clips = clips;
        Changed?.Invoke();
    }

    public void Add(MediaInfo media) => Apply(Clips.Append(new Clip(media, 0, media.Duration)).ToList());

    public void Undo()
    {
        if (_undo.Count == 0) return;
        Clips = _undo.Pop();
        Changed?.Invoke();
    }

    /// <summary>Cuts a part out and closes the gap.</summary>
    public void Remove(double from, double to) => Apply(Slice(0, from).Concat(Slice(to, Length)).ToList());

    /// <summary>Keeps only this part (trim).</summary>
    public void Keep(double from, double to) => Apply(Slice(from, to));

    public void RemoveClip(int index) => Apply(Clips.Where((_, i) => i != index).ToList());

    public void MoveClip(int index, int by)
    {
        int target = index + by;
        if (index < 0 || target < 0 || index >= Clips.Count || target >= Clips.Count) return;
        var list = Clips.ToList();
        (list[index], list[target]) = (list[target], list[index]);
        Apply(list);
    }

    private List<Clip> Slice(double from, double to)
    {
        var result = new List<Clip>();
        double at = 0;
        foreach (var clip in Clips)
        {
            double a = Math.Max(from, at) - at + clip.In, b = Math.Min(to, at + clip.Length) - at + clip.In;
            if (b - a >= Shortest) result.Add(clip with { In = a, Out = b });
            at += clip.Length;
        }
        return result;
    }

    /// <summary>Which clip plays at this moment, and at which time of its file.</summary>
    public (int Index, double FileTime)? Locate(double time)
    {
        double at = 0;
        for (int i = 0; i < Clips.Count; i++)
        {
            if (time < at + Clips[i].Length || i == Clips.Count - 1)
                return (i, Math.Clamp(Clips[i].In + time - at, Clips[i].In, Clips[i].Out));
            at += Clips[i].Length;
        }
        return null;
    }

    public double StartOf(int index) => Clips.Take(index).Sum(c => c.Length);
}

public sealed record ExportOptions(int MaxHeight, QualityPreset Quality, string Encoder);

/// <summary>Builds the FFmpeg command lines for export. Cuts are exact to the frame because the video is encoded again.</summary>
public static class EditExport
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static string VideoArgs(IReadOnlyList<Clip> clips, ExportOptions options, string output)
    {
        var first = clips[0].Media;
        int h = options.MaxHeight > 0 ? Math.Min(options.MaxHeight, first.Height) : first.Height;
        int w = CaptureCommand.Even((int)Math.Round(first.Width * (double)h / first.Height));
        h = CaptureCommand.Even(h);
        int fps = (int)Math.Clamp(Math.Round(clips.Max(c => c.Media.Fps)), 10, 60);
        bool sound = clips.Any(c => c.Media.HasAudio);

        var graph = new StringBuilder();
        for (int i = 0; i < clips.Count; i++)
        {
            graph.Append(Inv, $"[{i}:v:0]setpts=PTS-STARTPTS,fps={fps},scale={w}:{h}:force_original_aspect_ratio=decrease,")
                 .Append(Inv, $"pad={w}:{h}:(ow-iw)/2:(oh-ih)/2,setsar=1,format={Ffmpeg.InputPixelFormat(options.Encoder)}[v{i}];\n");
            if (sound) AppendSound(graph, clips[i], i);
        }
        for (int i = 0; i < clips.Count; i++) graph.Append($"[v{i}]").Append(sound ? $"[a{i}]" : "");
        graph.Append($"concat=n={clips.Count}:v=1:a={(sound ? 1 : 0)}[v]").Append(sound ? "[a]" : "");

        int kbps = Ffmpeg.BitrateKbps(w, h, fps, options.Quality);
        return Inputs(clips) + WriteGraph(graph, output) + "-map \"[v]\" " + (sound ? "-map \"[a]\" -c:a aac -b:a 160k " : "") +
               string.Create(Inv, $"{Ffmpeg.CodecArgs(options.Encoder)} -b:v {kbps}k -maxrate {kbps * 3 / 2}k -bufsize {kbps * 2}k -g {fps * 2} ") +
               "-movflags +faststart -f mp4 " + Ffmpeg.Quote(output);
    }

    /// <param name="format">m4a, mp3 or wav.</param>
    public static string AudioArgs(IReadOnlyList<Clip> clips, string format, string output)
    {
        var graph = new StringBuilder();
        for (int i = 0; i < clips.Count; i++) AppendSound(graph, clips[i], i);
        for (int i = 0; i < clips.Count; i++) graph.Append($"[a{i}]");
        graph.Append($"concat=n={clips.Count}:v=0:a=1[a]");
        string codec = format switch
        {
            "mp3" => "-c:a mp3_mf -b:a 192k -f mp3", // MP3 encoder that is part of Windows
            "wav" => "-c:a pcm_s16le -f wav",
            _ => "-c:a aac -b:a 192k -movflags +faststart -f ipod"
        };
        return Inputs(clips) + WriteGraph(graph, output) + $"-map \"[a]\" -vn {codec} " + Ffmpeg.Quote(output);
    }

    private static string Inputs(IReadOnlyList<Clip> clips)
    {
        var sb = new StringBuilder("-hide_banner -loglevel error -nostats -progress pipe:1 -y ");
        foreach (var c in clips) sb.Append(Inv, $"-ss {c.In:0.###} -t {c.Length:0.###} -i {Ffmpeg.Quote(c.Media.File)} ");
        return sb.ToString();
    }

    /// <summary>Clips without sound get silence, and each sound track is made exactly as long as its picture.</summary>
    private static void AppendSound(StringBuilder graph, Clip clip, int i)
    {
        if (clip.Media.HasAudio)
            graph.Append(Inv, $"[{i}:a:0]aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo,apad,atrim=end={clip.Length:0.###}[a{i}];\n");
        else
            graph.Append(Inv, $"anullsrc=r=48000:cl=stereo,atrim=end={clip.Length:0.###},aformat=sample_fmts=fltp:channel_layouts=stereo[a{i}];\n");
    }

    // Many cuts make a long filter, longer than a Windows command line may be.
    private static string WriteGraph(StringBuilder graph, string output)
    {
        var file = GraphFile(output);
        File.WriteAllText(file, graph.ToString());
        return $"-/filter_complex {Ffmpeg.Quote(file)} ";
    }

    public static string GraphFile(string output) => output + ".filter.txt";

    /// <summary>
    /// Copies without encoding: done in seconds and with no quality loss, but each part
    /// can only begin at a key frame, so cuts may start up to 2 seconds early.
    /// </summary>
    public static async Task FastCopyAsync(string ffmpeg, IReadOnlyList<Clip> clips, string output, string workFolder, CancellationToken ct)
    {
        Directory.CreateDirectory(workFolder);
        var list = new StringBuilder("ffconcat version 1.0\n");
        byte[]? header = null;
        for (int i = 0; i < clips.Count; i++)
        {
            var part = Path.Combine(workFolder, $"part{i}.mp4");
            await Run(ffmpeg, string.Create(Inv, $"-hide_banner -loglevel error -y -ss {clips[i].In:0.###} -t {clips[i].Length:0.###} ") +
                $"-i {Ffmpeg.Quote(clips[i].Media.File)} -map 0:v:0 -map 0:a:0? -c copy -avoid_negative_ts make_zero {Ffmpeg.Quote(part)}", ct);
            var own = Mp4Header.AvcConfig(part);
            header ??= own;
            if (own.Length == 0 || !own.AsSpan().SequenceEqual(header) || clips[i].Media.HasAudio != clips[0].Media.HasAudio)
                throw new InvalidOperationException("These videos have different formats, so they cannot be joined without encoding. " +
                    "Choose High or Balanced quality instead.");
            list.Append("file '" + part.Replace('\\', '/').Replace("'", "'\\''") + "'\n");
        }
        var listFile = Path.Combine(workFolder, "list.txt");
        await File.WriteAllTextAsync(listFile, list.ToString(), ct);
        await Run(ffmpeg, $"-hide_banner -loglevel error -y -f concat -safe 0 -i {Ffmpeg.Quote(listFile)} -c copy -movflags +faststart -f mp4 {Ffmpeg.Quote(output)}", ct);
    }

    private static async Task Run(string ffmpeg, string args, CancellationToken ct)
    {
        var (exit, log) = await Ffmpeg.RunAsync(ffmpeg, args, TimeSpan.FromHours(6), ct);
        if (exit != 0) throw new InvalidOperationException(log.Length > 1200 ? log[^1200..] : log);
    }
}

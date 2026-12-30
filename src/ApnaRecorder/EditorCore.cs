using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>What the editor needs to know about a video file, read with "ffmpeg -i".</summary>
public sealed record MediaInfo(string File, double Duration, int Width, int Height, double Fps, bool HasAudio)
{
    /// <summary>Colour matrix name in FFmpeg's words, "" when the file does not say.</summary>
    public string Matrix { get; init; } = "";

    public static async Task<MediaInfo> ReadAsync(string ffmpeg, string file)
    {
        var (_, text) = await Ffmpeg.RunAsync(ffmpeg, $"-hide_banner -i {Ffmpeg.Quote(file)}", TimeSpan.FromSeconds(30));
        return Parse(file, text) ?? throw new InvalidOperationException(
            $"\"{Path.GetFileName(file)}\" could not be opened as a video.");
    }

    /// <summary>Length of a sound file (or of the sound in a video).</summary>
    public static async Task<double> ReadSoundLengthAsync(string ffmpeg, string file)
    {
        var (_, text) = await Ffmpeg.RunAsync(ffmpeg, $"-hide_banner -i {Ffmpeg.Quote(file)}", TimeSpan.FromSeconds(30));
        return text.Contains(" Audio: ") && Length(text) is { } seconds and > 0 ? seconds
            : throw new InvalidOperationException($"\"{Path.GetFileName(file)}\" has no sound that can be used.");
    }

    private static double? Length(string text)
    {
        var inv = CultureInfo.InvariantCulture;
        var duration = Regex.Match(text, @"Duration: (\d+):(\d\d):(\d\d(?:\.\d+)?)");
        return !duration.Success ? null : int.Parse(duration.Groups[1].Value, inv) * 3600 + int.Parse(duration.Groups[2].Value, inv) * 60
                                          + double.Parse(duration.Groups[3].Value, inv);
    }

    public static MediaInfo? Parse(string file, string text)
    {
        var inv = CultureInfo.InvariantCulture;
        var video = text.Split('\n').FirstOrDefault(l => l.Contains(" Video: ") && !l.Contains("attached pic")) ?? "";
        var size = Regex.Match(video, @"[ ,](\d{2,5})x(\d{2,5})[ ,\r]");
        if (Length(text) is not { } seconds || !size.Success) return null;
        var rate = Regex.Match(video, @"([\d.]+) fps");
        double fps = rate.Success && double.TryParse(rate.Groups[1].Value, NumberStyles.Float, inv, out var f) && f is > 0 and <= 240 ? f : 30;
        int w = int.Parse(size.Groups[1].Value, inv), h = int.Parse(size.Groups[2].Value, inv);
        var turn = Regex.Match(text, @"rotation of (-?\d+)"); // phone videos held upright
        if (turn.Success && Math.Abs(int.Parse(turn.Groups[1].Value, inv)) % 180 == 90) (w, h) = (h, w);
        var colour = Regex.Match(video, @"\((?:tv|pc), (bt709|smpte170m|bt470bg)[/,)]");
        return new MediaInfo(file, seconds, w, h, fps, text.Contains(" Audio: ")) { Matrix = colour.Success ? colour.Groups[1].Value : "" };
    }
}

public enum CanvasShape { Original, Wide16x9, Tall9x16, Square1x1, Tall4x5 }

/// <summary>What fills the canvas when the video has another shape.</summary>
public enum CanvasFill { Bars, Crop, Blur }

public enum Transition { None, Dissolve, FadeBlack, FadeWhite, Wipe, Slide }

/// <summary>A kept part of a video file, from <paramref name="In"/> to <paramref name="Out"/> seconds.</summary>
public sealed record Clip(MediaInfo Media, double In, double Out)
{
    public double Speed { get; init; } = 1;
    /// <summary>Above 0: the picture at <see cref="In"/> stands still for so many seconds, without sound.</summary>
    public double Freeze { get; init; }

    public bool Muted { get; init; }
    public double Volume { get; init; } = 1;
    public double FadeIn { get; init; }
    public double FadeOut { get; init; }
    public bool Denoise { get; init; }

    /// <summary>Kept part of the picture, 0..1, after turning and flipping.</summary>
    public RectangleF Crop { get; init; } = new(0, 0, 1, 1);
    /// <summary>Quarter turns to the right.</summary>
    public int Turn { get; init; }
    public bool FlipX { get; init; }
    public bool FlipY { get; init; }
    public double Zoom { get; init; } = 1;
    /// <summary>-1..1: which side stays visible when the picture is larger than the canvas.</summary>
    public double PanX { get; init; }
    public double PanY { get; init; }
    public ColourLook Look { get; init; } = ColourLook.Neutral;

    /// <summary>Transition from the clip before. The two overlap for this time.</summary>
    public Transition Transition { get; init; }
    public double TransitionSeconds { get; init; } = 0.8;

    public double Length => Freeze > 0 ? Freeze : (Out - In) / Speed;
    public bool HasSound => Media.HasAudio && !Muted && Volume > 0 && Freeze <= 0;
    /// <summary>The picture is shown as it is in the file.</summary>
    public bool IsPlainPicture => Speed == 1 && Freeze <= 0 && Crop == new RectangleF(0, 0, 1, 1) && Turn == 0 && !FlipX && !FlipY
                                  && Zoom == 1 && Look.IsNeutral;

    /// <summary>Picture size after turning and cropping.</summary>
    public SizeF PictureSize
    {
        get
        {
            var (w, h) = Turn % 2 == 0 ? (Media.Width, Media.Height) : (Media.Height, Media.Width);
            return new SizeF(Math.Max(2, w * Crop.Width), Math.Max(2, h * Crop.Height));
        }
    }
}

/// <summary>Something placed freely on the time line.</summary>
public abstract record Item
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public double Start { get; init; }
    public double Length { get; init; } = 4;
    public double End => Start + Length;

    /// <summary>The same item without its first <paramref name="seconds"/> (its place on the time line stays).</summary>
    public virtual Item WithoutBegin(double seconds) => this with { Start = Start + seconds, Length = Length - seconds };
}

public enum OverlayKind { Text, Shape, Image, Video }
public enum ShapeKind { Arrow, Box, Circle, Highlight, Check, Cross, Star, Heart, Bubble }
public enum TextMotion { None, SlideIn, Credits }

/// <summary>Text, sticker, picture or small video above the main video. Places and sizes are parts of the canvas (0..1).</summary>
public sealed record Overlay : Item
{
    public OverlayKind Kind { get; init; }
    public double X { get; init; } = 0.5; // centre
    public double Y { get; init; } = 0.5;
    /// <summary>Width as part of the canvas width. For text: the line width at which it wraps.</summary>
    public double Width { get; init; } = 0.3;
    public double Opacity { get; init; } = 1;
    public double FadeIn { get; init; }
    public double FadeOut { get; init; }

    public string Text { get; init; } = "";
    public string Font { get; init; } = "Segoe UI";
    /// <summary>Letter height as part of the shorter side of the canvas.</summary>
    public double Size { get; init; } = 0.07;
    public bool Bold { get; init; } = true;
    public Color Colour { get; init; } = Color.White;
    public Color Box { get; init; } = Color.Transparent;
    public bool Outline { get; init; }
    public StringAlignment Align { get; init; } = StringAlignment.Center;
    public TextMotion Motion { get; init; }

    public ShapeKind Shape { get; init; }
    public string File { get; init; } = "";

    public MediaInfo? Media { get; init; }
    public double In { get; init; }
    public double Volume { get; init; } = 1;
    public bool HasSound => Kind == OverlayKind.Video && Media!.HasAudio && Volume > 0;

    public override Item WithoutBegin(double seconds) => ((Overlay)base.WithoutBegin(seconds)) with { In = In + seconds, FadeIn = 0 };
}

public enum SoundKind { Music, Voice, Detached }

public sealed record Sound : Item
{
    public SoundKind Kind { get; init; }
    public string File { get; init; } = "";
    public double FileLength { get; init; }
    public double In { get; init; }
    public double Speed { get; init; } = 1;
    public double Volume { get; init; } = 1;
    public double FadeIn { get; init; }
    public double FadeOut { get; init; }
    public bool Loop { get; init; }
    /// <summary>Gets quieter while somebody speaks.</summary>
    public bool Duck { get; init; }
    public bool Denoise { get; init; }

    public override Item WithoutBegin(double seconds) => ((Sound)base.WithoutBegin(seconds)) with
    {
        In = Loop && FileLength > 0 ? (In + seconds) % FileLength : In + seconds * Speed, FadeIn = 0
    };
}

/// <summary>One state of the whole edit. Never changed, only replaced, so undo is simply the state before.</summary>
public sealed record EditState
{
    public ImmutableList<Clip> Clips { get; init; } = ImmutableList<Clip>.Empty;
    public ImmutableList<Overlay> Overlays { get; init; } = ImmutableList<Overlay>.Empty;
    public ImmutableList<Sound> Sounds { get; init; } = ImmutableList<Sound>.Empty;
    public CanvasShape Shape { get; init; }
    public CanvasFill Fill { get; init; } = CanvasFill.Bars;

    /// <summary>Seconds during which this clip and the one before are both visible.</summary>
    public double OverlapAt(int index)
    {
        if (index <= 0 || index >= Clips.Count || Clips[index].Transition == Transition.None) return 0;
        // At most half of each clip, so three clips never overlap.
        return Math.Min(Clips[index].TransitionSeconds, Math.Min(Clips[index - 1].Length, Clips[index].Length) / 2);
    }

    public double StartOf(int index)
    {
        double at = 0;
        for (int i = 0; i < index; i++) at += Clips[i].Length - OverlapAt(i + 1);
        return at;
    }

    public double EndOf(int index) => StartOf(index) + Clips[index].Length;
    public double Length => Clips.Count == 0 ? 0 : EndOf(Clips.Count - 1);

    /// <summary>Which clip plays at this moment (during a transition the new one), and at which time of its file.</summary>
    public (int Index, double FileTime)? Locate(double time)
    {
        if (Clips.Count == 0) return null;
        double at = 0;
        int found = 0;
        double start = 0;
        for (int i = 0; i < Clips.Count; i++)
        {
            if (time >= at) (found, start) = (i, at);
            at += Clips[i].Length - OverlapAt(i + 1);
        }
        var c = Clips[found];
        return (found, c.Freeze > 0 ? c.In : Math.Clamp(c.In + (time - start) * c.Speed, c.In, c.Out));
    }

    public int Fps => Clips.Count == 0 ? 30 : (int)Math.Clamp(Math.Round(Clips.Max(c => c.Media.Fps)), 10, 60);

    /// <summary>Canvas size.</summary>
    /// <param name="shortSide">1080 gives 1920x1080, 1080x1920 or 1080x1080. 0 = like the first video.</param>
    public Size Canvas(int shortSide)
    {
        if (Clips.Count == 0) return new Size(1920, 1080);
        var first = Clips[0].PictureSize;
        double ratio = Shape switch
        {
            CanvasShape.Wide16x9 => 16 / 9.0, CanvasShape.Tall9x16 => 9 / 16.0, CanvasShape.Square1x1 => 1, CanvasShape.Tall4x5 => 4 / 5.0,
            _ => first.Width / first.Height
        };
        double small = shortSide > 0 ? shortSide : Math.Min(first.Width, first.Height);
        if (shortSide == 0 && Shape != CanvasShape.Original) small = Math.Max(Clips[0].Media.Width, Clips[0].Media.Height) * 9 / 16.0; // a 1080p video stays 1080p in every shape
        var (w, h) = ratio >= 1 ? (small * ratio, small) : (small, small / ratio);
        if (w > 4096 || h > 4096) { double s = 4096 / Math.Max(w, h); w *= s; h *= s; } // limit of the hardware encoders
        return new Size(CaptureCommand.Even((int)Math.Round(w)), CaptureCommand.Even((int)Math.Round(h)));
    }
}

/// <summary>
/// The edit. Every action (trim, split, remove, reorder, text, ...) only replaces the state, so nothing is
/// written until export and every step can be undone.
/// </summary>
public sealed class EditProject
{
    private const double Shortest = 0.04; // parts shorter than a frame are dropped
    private readonly Stack<EditState> _undo = new(), _redo = new();
    private string? _lastKey;
    private DateTime _lastTime;

    public EditState State { get; private set; } = new();
    public ImmutableList<Clip> Clips => State.Clips;
    public double Length => State.Length;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public event Action? Changed;

    /// <param name="key">Changes with the same key right after each other (a slider being dragged) are one undo step.</param>
    public void Apply(EditState state, string? key = null)
    {
        bool same = key != null && key == _lastKey && (DateTime.UtcNow - _lastTime).TotalSeconds < 1.5;
        if (!same) _undo.Push(State);
        _redo.Clear();
        _lastKey = key;
        _lastTime = DateTime.UtcNow;
        State = state;
        Changed?.Invoke();
    }

    public void Undo() => Swap(_undo, _redo);
    public void Redo() => Swap(_redo, _undo);

    private void Swap(Stack<EditState> from, Stack<EditState> to)
    {
        if (from.Count == 0) return;
        to.Push(State);
        State = from.Pop();
        _lastKey = null;
        Changed?.Invoke();
    }

    public void Add(MediaInfo media) => Apply(State with { Clips = Clips.Add(new Clip(media, 0, media.Duration)) });

    // -------------------------------------------------------------- clips

    /// <summary>Cuts a part out and closes the gap. Text, stickers and voice move along; music plays on.</summary>
    public void Remove(double from, double to)
    {
        from = Math.Max(0, from);
        to = Math.Min(Length, to);
        if (to - from < Shortest / 2) return;
        var clips = Slice(0, from).Concat(Slice(to, Length).Select((c, i) => i == 0 ? c with { Transition = Transition.None } : c));
        Apply(State with
        {
            Clips = clips.ToImmutableList(),
            Overlays = State.Overlays.SelectMany(o => Cut(o, from, to)).ToImmutableList(),
            Sounds = State.Sounds.SelectMany(s => s.Kind == SoundKind.Music ? new[] { s } : Cut(s, from, to)).ToImmutableList()
        });
    }

    /// <summary>Keeps only this part (trim).</summary>
    public void Keep(double from, double to)
    {
        double length = to - from;
        IEnumerable<T> Inside<T>(IEnumerable<T> items) where T : Item => items
            .Where(i => i.End > from + Shortest && i.Start < to - Shortest)
            .Select(i => (T)(i.Start < from ? i.WithoutBegin(from - i.Start) : i))
            .Select(i => (T)(i with { Start = i.Start - from, Length = Math.Min(i.Length, to - i.Start) }));
        Apply(State with
        {
            Clips = Slice(from, to).Select((c, i) => i == 0 ? c with { Transition = Transition.None } : c).ToImmutableList(),
            Overlays = Inside(State.Overlays).ToImmutableList(),
            Sounds = State.Sounds.Where(s => s.Kind == SoundKind.Music && s.Start < length).Concat(Inside(State.Sounds.Where(s => s.Kind != SoundKind.Music))).ToImmutableList()
        });
    }

    private static IEnumerable<T> Cut<T>(T item, double from, double to) where T : Item
    {
        double gap = to - from;
        if (item.End <= from) { yield return item; yield break; }
        if (item.Start >= to) { yield return (T)(item with { Start = item.Start - gap }); yield break; }
        if (item.Start < from - Shortest) yield return (T)(item with { Length = from - item.Start });
        if (item.End > to + Shortest)
        {
            var rest = item.Start < to ? item.WithoutBegin(to - item.Start) : item;
            yield return (T)(rest with { Start = from, Id = item.Start < from - Shortest ? Guid.NewGuid() : item.Id });
        }
    }

    private List<Clip> Slice(double from, double to)
    {
        var result = new List<Clip>();
        for (int i = 0; i < Clips.Count; i++)
        {
            var clip = Clips[i];
            double start = State.StartOf(i), a = Math.Max(from, start) - start, b = Math.Min(to, start + clip.Length) - start;
            if (b - a < Shortest) continue;
            if (a <= 0 && b >= clip.Length) { result.Add(clip); continue; }
            result.Add(clip.Freeze > 0 ? clip with { Freeze = b - a }
                : clip with
                {
                    In = clip.In + a * clip.Speed, Out = clip.In + b * clip.Speed,
                    FadeIn = a > 0 ? 0 : clip.FadeIn, FadeOut = b < clip.Length ? 0 : clip.FadeOut,
                    Transition = a > 0 ? Transition.None : clip.Transition
                });
        }
        return result;
    }

    public void RemoveClip(int index)
    {
        if (index < 0 || index >= Clips.Count) return;
        if (Clips.Count == 1) { Apply(State with { Clips = ImmutableList<Clip>.Empty }); return; }
        double from = State.StartOf(index) + State.OverlapAt(index), to = State.EndOf(index);
        var list = Clips.RemoveAt(index);
        if (index == 0) list = list.SetItem(0, list[0] with { Transition = Transition.None });
        Apply(State with
        {
            Clips = list,
            Overlays = State.Overlays.SelectMany(o => Cut(o, from, to)).ToImmutableList(),
            Sounds = State.Sounds.SelectMany(s => s.Kind == SoundKind.Music ? new[] { s } : Cut(s, from, to)).ToImmutableList()
        });
    }

    /// <summary>Puts a clip in front of the clip that is now at <paramref name="target"/> (Clips.Count = at the end).</summary>
    public void MoveClipTo(int index, int target)
    {
        if (index < 0 || index >= Clips.Count || target == index || target == index + 1) return;
        var clip = Clips[index];
        Apply(State with { Clips = Clips.RemoveAt(index).Insert(Math.Clamp(target > index ? target - 1 : target, 0, Clips.Count - 1), clip) });
    }

    public void MoveClip(int index, int by)
    {
        if (index + by >= 0 && index + by < Clips.Count) MoveClipTo(index, by > 0 ? index + by + 1 : index + by);
    }

    /// <summary>Changes one clip. What comes after it moves along when its length changes.</summary>
    public void SetClip(int index, Clip clip, string? key = null)
    {
        double end = State.EndOf(index);
        var next = State with { Clips = Clips.SetItem(index, clip) };
        double moved = next.EndOf(index) - end;
        if (Math.Abs(moved) > 1e-6)
        {
            T Shift<T>(T item) where T : Item => item.Start >= end - 0.01 ? (T)(item with { Start = Math.Max(0, item.Start + moved) }) : item;
            next = next with
            {
                Overlays = next.Overlays.Select(Shift).ToImmutableList(),
                Sounds = next.Sounds.Select(s => s.Kind == SoundKind.Music ? s : Shift(s)).ToImmutableList()
            };
        }
        Apply(next, key);
    }

    /// <summary>Cuts the clip at this moment into two. False when there is nothing to cut.</summary>
    public bool SplitAt(double time)
    {
        if (SplitState(time) is not { } split) return false;
        Apply(State with { Clips = split.Clips });
        return true;
    }

    private (ImmutableList<Clip> Clips, int Second)? SplitState(double time)
    {
        if (State.Locate(time) is not { } at) return null;
        var clip = Clips[at.Index];
        double local = time - State.StartOf(at.Index);
        if (local < Shortest || clip.Length - local < Shortest) return null;
        var (first, second) = clip.Freeze > 0
            ? (clip with { Freeze = local }, clip with { Freeze = clip.Freeze - local, Transition = Transition.None })
            : (clip with { Out = at.FileTime, FadeOut = 0 }, clip with { In = at.FileTime, FadeIn = 0, Transition = Transition.None });
        return (Clips.SetItem(at.Index, first).Insert(at.Index + 1, second), at.Index + 1);
    }

    /// <summary>The picture at this moment stands still for some seconds, then the video goes on.</summary>
    public void FreezeAt(double time, double seconds)
    {
        if (State.Locate(time) is not { } at) return;
        var still = Clips[at.Index] with { In = at.FileTime, Freeze = seconds, Transition = Transition.None, FadeIn = 0, FadeOut = 0 };
        var split = SplitState(time);
        var clips = split is { } s ? s.Clips.Insert(s.Second, still) : Clips.Insert(at.Index + (time - State.StartOf(at.Index) < Shortest ? 0 : 1), still);
        T Shift<T>(T item) where T : Item => item.Start >= time ? (T)(item with { Start = item.Start + seconds }) : item;
        Apply(State with
        {
            Clips = clips, Overlays = State.Overlays.Select(Shift).ToImmutableList(),
            Sounds = State.Sounds.Select(x => x.Kind == SoundKind.Music ? x : Shift(x)).ToImmutableList()
        });
    }

    /// <summary>The sound of a clip becomes an own item that can be moved, cut and changed.</summary>
    public Guid? DetachSound(int index)
    {
        var c = Clips[index];
        if (!c.HasSound) return null;
        var sound = new Sound
        {
            Kind = SoundKind.Detached, File = c.Media.File, FileLength = c.Media.Duration, In = c.In, Speed = c.Speed, Start = State.StartOf(index),
            Length = c.Length, Volume = c.Volume, FadeIn = c.FadeIn, FadeOut = c.FadeOut, Denoise = c.Denoise
        };
        Apply(State with { Clips = Clips.SetItem(index, c with { Muted = true }), Sounds = State.Sounds.Add(sound) });
        return sound.Id;
    }

    // -------------------------------------------------------------- items

    public void Set(Item item, string? key = null)
    {
        if (item is Overlay o)
        {
            int i = State.Overlays.FindIndex(x => x.Id == o.Id);
            Apply(State with { Overlays = i < 0 ? State.Overlays.Add(o) : State.Overlays.SetItem(i, o) }, key);
        }
        else if (item is Sound s)
        {
            int i = State.Sounds.FindIndex(x => x.Id == s.Id);
            Apply(State with { Sounds = i < 0 ? State.Sounds.Add(s) : State.Sounds.SetItem(i, s) }, key);
        }
    }

    public Item? Find(Guid id) => (Item?)State.Overlays.Find(o => o.Id == id) ?? State.Sounds.Find(s => s.Id == id);

    public void RemoveItem(Guid id) => Apply(State with { Overlays = State.Overlays.RemoveAll(o => o.Id == id), Sounds = State.Sounds.RemoveAll(s => s.Id == id) });

    public bool SplitItem(Guid id, double time)
    {
        if (Find(id) is not { } item || time - item.Start < Shortest || item.End - time < Shortest) return false;
        var second = item.WithoutBegin(time - item.Start) with { Id = Guid.NewGuid() };
        var first = item with { Length = time - item.Start };
        Apply(item is Overlay
            ? State with { Overlays = State.Overlays.Replace((Overlay)item, (Overlay)first with { FadeOut = 0 }).Add((Overlay)second) }
            : State with { Sounds = State.Sounds.Replace((Sound)item, (Sound)first with { FadeOut = 0 }).Add((Sound)second) });
        return true;
    }
}

using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// Turns a part of the edit into inputs and filters for FFmpeg. Preview and export both come from here,
/// only the picture size differs, so what you see is what is saved.
/// </summary>
public sealed class EditorGraph
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly EditState _state;
    private readonly string _folder; // for small helper files; the filter names them without a path
    private readonly StringBuilder _inputs = new(), _filters = new();
    private int _inputCount, _nameCount;

    public string Inputs => _inputs.ToString();
    public string Filters => _filters.ToString().TrimEnd('\n', ';');

    public EditorGraph(EditState state, string folder)
    {
        _state = state;
        _folder = folder;
    }

    // Every filter that lengthens something gets a limit. With endless ones FFmpeg sometimes never finished.
    private int Input(FormattableString options)
    {
        _inputs.Append(options.ToString(Inv)).Append(' ');
        return _inputCount++;
    }

    private void Filter(FormattableString text) => _filters.Append(text.ToString(Inv)).Append(";\n");
    private string Name(string prefix) => prefix + _nameCount++;

    // --------------------------------------------------------------- picture

    /// <summary>Colour matrix of the result: the one of the videos when they agree, so nothing has to be converted.</summary>
    public static string Matrix(EditState state)
    {
        var used = state.Clips.Select(c => c.Media.Matrix).Distinct().ToList();
        return used.Count == 1 && used[0].Length > 0 ? used[0] : "bt709";
    }

    /// <summary>Adds the video from <paramref name="from"/> to <paramref name="to"/>; the result is called [v] and has exactly <paramref name="frames"/> pictures.</summary>
    /// <param name="pictures">Include text, stickers and images. The preview paints them itself.</param>
    public void Video(double from, double to, int frames, Size canvas, int fps, string pixelFormat, bool pictures, string scaler = "bicubic")
    {
        var s = _state;
        string matrix = Matrix(s);
        var clips = Enumerable.Range(0, s.Clips.Count).Select(i => (Index: i, Start: s.StartOf(i), End: s.EndOf(i), Overlap: s.OverlapAt(i)))
            .Where(c => c.Start < to - 0.0005 && c.End > from + 0.0005).ToList();
        // A transition is always calculated from its beginning to its end; what is too much is cut off at the end.
        double begin = from, end = to;
        foreach (var c in clips)
        {
            if (c.Overlap > 0 && c.Start < from && from < c.Start + c.Overlap) begin = c.Start;
            if (c.Overlap > 0 && c.Start < to && to < c.Start + c.Overlap) end = c.Start + c.Overlap;
        }
        int Frame(double time) => (int)Math.Round((time - begin) * fps);

        string? all = null;
        int length = 0;
        foreach (var c in clips)
        {
            double a = Math.Max(begin, c.Start), b = Math.Min(end, c.End);
            int n = Frame(b) - Frame(a);
            if (n <= 0) continue;
            string part = ClipPicture(s.Clips[c.Index], a - c.Start, n, canvas, fps, matrix, scaler);
            int over = all == null ? 0 : length - Frame(a);
            if (all == null) (all, length) = (part, n);
            else if (over > 0 && c.Overlap > 0)
            {
                over = Math.Min(over, n);
                all = Mix(all, part, s.Clips[c.Index].Transition, s.ShowsSameScene(c.Index), length, over, canvas, fps);
                length = length - over + n;
            }
            else
            {
                string joined = Name("j");
                Filter($"[{all}][{part}]concat=n=2:v=1:a=0,fps={fps}[{joined}]");
                (all, length) = (joined, length + n);
            }
        }

        foreach (var o in s.Overlays.Where(o => o.Kind == OverlayKind.Video && o.Start < end && o.End > begin))
            all = AddVideo(all!, o, begin, end, canvas, fps, matrix);
        foreach (var o in s.Overlays.Where(o => o.Kind == OverlayKind.Blur && o.Start < end && o.End > begin))
            all = AddBlur(all!, o, begin, end, canvas, fps);
        if (pictures)
            foreach (var o in s.Overlays.Where(o => o.Kind is not (OverlayKind.Video or OverlayKind.Blur) && o.Start < end && o.End > begin))
                all = AddPicture(all!, o, begin, end, canvas, fps, matrix);

        int skip = Frame(from);
        string cut = skip > 0 || length != frames ? $"tpad=stop={frames + 2}:stop_mode=clone,trim=start_frame={skip}:end_frame={skip + frames},setpts=PTS-STARTPTS," : "";
        string colour = pixelFormat == "bgr0" ? "" : $",setparams=range=tv:colorspace={matrix}:color_primaries=bt709:color_trc=bt709,setsar=1";
        Filter($"[{all}]{cut}format={pixelFormat}{colour}[v]");
    }

    /// <summary>One clip from <paramref name="offset"/> seconds after its start, exactly <paramref name="frames"/> pictures long, on the canvas.</summary>
    private string ClipPicture(Clip c, double offset, int frames, Size canvas, int fps, string matrix, string scaler)
    {
        double half = 0.5 / c.Media.Fps; // take the picture nearest to the wanted time, not always the next one
        double last = Math.Max(0, c.Media.Duration - 1.5 / c.Media.Fps);
        double start = Math.Max(0, Math.Min(last, c.Freeze > 0 ? c.In : c.In + offset * c.Speed) - half);
        double seconds = c.Freeze > 0 ? 1 : frames / (double)fps * c.Speed + 2 / c.Media.Fps;
        int input = Input($"-ss {start:0.######} -t {seconds:0.######} -i {Ffmpeg.Quote(c.Media.File)}");
        var chain = new StringBuilder();
        chain.Append(c.Freeze > 0 ? "trim=end_frame=1,setpts=PTS-STARTPTS"
            : c.Speed == 1 ? "setpts=PTS-STARTPTS" : string.Create(Inv, $"setpts=(PTS-STARTPTS)/{c.Speed:0.######}"));
        chain.Append(Inv, $",fps={fps}");
        if (c.Turn % 4 == 1) chain.Append(",transpose=1");
        else if (c.Turn % 4 == 2) chain.Append(",hflip,vflip");
        else if (c.Turn % 4 == 3) chain.Append(",transpose=2");
        if (c.FlipX) chain.Append(",hflip");
        if (c.FlipY) chain.Append(",vflip");
        if (c.Crop != new RectangleF(0, 0, 1, 1))
            chain.Append(Inv, $",crop=floor(iw*{c.Crop.Width:0.####}/2)*2:floor(ih*{c.Crop.Height:0.####}/2)*2:iw*{c.Crop.X:0.####}:ih*{c.Crop.Y:0.####}");

        string colours = $"out_color_matrix={matrix}:out_range=tv";
        var picture = c.PictureSize;
        double fitting = Math.Min(canvas.Width / picture.Width, canvas.Height / picture.Height);
        double filling = Math.Max(canvas.Width / picture.Width, canvas.Height / picture.Height);
        double scale = (_state.Fill == CanvasFill.Crop ? filling : fitting) * c.Zoom;
        int w = Near(picture.Width * scale, canvas.Width), h = Near(picture.Height * scale, canvas.Height);
        string result = Name("c");
        string fit = string.Create(Inv, $"scale={w}:{h}:flags={scaler}:{colours},setsar=1,format=yuv420p");
        if (w > canvas.Width || h > canvas.Height)
        {
            int cw = Math.Min(w, canvas.Width), ch = Math.Min(h, canvas.Height);
            fit += string.Create(Inv, $",crop={cw}:{ch}:{(w - cw) * (0.5 + c.PanX / 2):0}:{(h - ch) * (0.5 + c.PanY / 2):0}");
            (w, h) = (cw, ch);
        }
        int x = CaptureCommand.Even((int)((canvas.Width - w) * (0.5 + c.PanX / 2))), y = CaptureCommand.Even((int)((canvas.Height - h) * (0.5 + c.PanY / 2)));
        bool smaller = w < canvas.Width || h < canvas.Height;
        string tail = c.Look.IsNeutral ? "" :
            $",format=gbrp,lut3d=file={LookFile(c.Look)}:interp=trilinear,scale={colours},format=yuv420p";
        tail += $",tpad=stop={frames}:stop_mode=clone,trim=end_frame={frames},setpts=PTS-STARTPTS";
        if (smaller && _state.Fill == CanvasFill.Blur)
        {
            int bw = CaptureCommand.Even(canvas.Width / 12), bh = CaptureCommand.Even(canvas.Height / 12);
            string a = Name("b"), b = Name("b"), back = Name("b"), front = Name("b");
            Filter($"[{input}:v:0]{chain},split[{a}][{b}]");
            Filter($"[{a}]scale={bw}:{bh}:force_original_aspect_ratio=increase:flags=area:{colours},crop={bw}:{bh},setsar=1,format=yuv420p,gblur=sigma=4,scale={canvas.Width}:{canvas.Height}:flags=bicubic[{back}]");
            Filter($"[{b}]{fit}[{front}]");
            Filter($"[{back}][{front}]overlay={x}:{y}:format=yuv420{tail}[{result}]");
        }
        else
        {
            if (smaller) fit += string.Create(Inv, $",pad={canvas.Width}:{canvas.Height}:{x}:{y}");
            Filter($"[{input}:v:0]{chain},{fit}{tail}[{result}]");
        }
        return result;
    }

    /// <summary>Even size; two pixels of rounding do not make black lines at the edge.</summary>
    private static int Near(double size, int canvas) => Math.Abs(size - canvas) < 3 ? canvas : CaptureCommand.Even((int)Math.Round(size));

    private readonly Dictionary<ColourLook, string> _looks = new();

    private string LookFile(ColourLook look)
    {
        if (_looks.TryGetValue(look, out var known)) return known;
        string name = $"look{_looks.Count}.cube";
        look.WriteCube(Path.Combine(_folder, name));
        return _looks[look] = name;
    }

    /// <summary>
    /// The last <paramref name="over"/> pictures of the first video and the first ones of the second run at the same time.
    /// When a recording was only cut, both show the same screen, and a crossfade, wipe or circle between two equal
    /// pictures cannot be seen. So there these kinds go through black, or get a bright line.
    /// </summary>
    private string Mix(string first, string second, Transition kind, bool same, int length, int over, Size canvas, int fps)
    {
        double at = (length - over) / (double)fps, seconds = over / (double)fps;
        string result = Name("x");
        if (same && over >= 4 && kind is (Transition.Circle or Transition.Grain))
        {
            int half = over / 2;
            string begin = Name("m"), black = Name("m"), dark = Name("m"), rest = Name("m");
            File.WriteAllBytes(Path.Combine(_folder, "black.yuv"), new byte[] { 16, 16, 16, 16, 128, 128 });
            int input = Input($"-f rawvideo -pixel_format yuv420p -video_size 2x2 -framerate {fps} -i {Ffmpeg.Quote(Path.Combine(_folder, "black.yuv"))}");
            // Without the same colour marks FFmpeg would convert the colours of the real picture.
            Filter($"[{input}:v:0]setparams=range=tv:colorspace={Matrix(_state)},scale={canvas.Width}:{canvas.Height},setsar=1,tpad=stop={over}:stop_mode=clone,trim=end_frame={over},setpts=PTS-STARTPTS[{black}]");
            Filter($"[{first}]trim=end_frame={length - over + half}[{begin}]");
            Filter($"[{begin}][{black}]xfade=transition={(kind == Transition.Circle ? "circleclose" : "dissolve")}:duration={half / (double)fps:0.######}:offset={at:0.######},format=yuv420p[{dark}]");
            Filter($"[{second}]trim=start_frame={half},setpts=PTS-STARTPTS[{rest}]");
            Filter($"[{dark}][{rest}]xfade=transition={FilterName(kind)}:duration={(over - half) / (double)fps:0.######}:offset={at + half / (double)fps:0.######},format=yuv420p[{result}]");
            return result;
        }
        Filter($"[{first}][{second}]xfade=transition={FilterName(kind)}:duration={seconds:0.######}:offset={at:0.######},format=yuv420p[{result}]");
        if (!same || over < 4) return result;

        string marked = Name("x"), sign = Name("m");
        if (kind == Transition.Dissolve) // gets darker for a moment
        {
            string file = Path.Combine(_folder, "shade.raw");
            File.WriteAllBytes(file, new byte[] { 0, 0, 0, 150, 0, 0, 0, 150, 0, 0, 0, 150, 0, 0, 0, 150 });
            int input = Input($"-f rawvideo -pixel_format bgra -video_size 2x2 -framerate {fps} -i {Ffmpeg.Quote(file)}");
            Filter($"[{input}:v:0]scale={canvas.Width}:{canvas.Height}:flags=neighbor,setsar=1,format=yuva420p,tpad=stop={over}:stop_mode=clone,trim=end_frame={over},setpts=PTS-STARTPTS,fade=t=in:st=0:d={seconds / 2:0.######}:alpha=1,fade=t=out:st={seconds / 2:0.######}:d={seconds / 2:0.######}:alpha=1,setpts=PTS+{at:0.######}/TB[{sign}]");
            Filter($"[{result}][{sign}]overlay=0:0:format=yuv420:eof_action=pass[{marked}]");
            return marked;
        }
        if (kind is Transition.Wipe or Transition.WipeRight) // a bright line with a shadow runs over the picture
        {
            int w = CaptureCommand.Even(Math.Max(12, canvas.Width / 14));
            var line = new byte[w * 2 * 4];
            for (int x = 0; x < w; x++)
            {
                double d = Math.Abs(x + 0.5 - w / 2.0) / (w / 2.0); // 0 in the middle
                byte light = (byte)(d < 0.22 ? 255 : 0), alpha = (byte)(d < 0.22 ? 255 : 150 * (1 - d) / 0.78);
                for (int y = 0; y < 2; y++) { int i = (y * w + x) * 4; line[i] = line[i + 1] = line[i + 2] = light; line[i + 3] = alpha; }
            }
            string file = $"line{w}.raw";
            File.WriteAllBytes(Path.Combine(_folder, file), line);
            int input = Input($"-f rawvideo -pixel_format bgra -video_size {w}x2 -framerate {fps} -i {Ffmpeg.Quote(Path.Combine(_folder, file))}");
            Filter($"[{input}:v:0]scale={w}:{canvas.Height}:flags=neighbor,setsar=1,format=yuva420p[{sign}]");
            string part = string.Create(Inv, $"(t-{at:0.######})/{seconds:0.######}");
            string place = kind == Transition.Wipe ? $"W*(1-{part})-w/2" : $"W*{part}-w/2";
            Filter($"[{result}][{sign}]overlay=x='{place}':y=0:format=yuv420:eof_action=repeat:enable='between(t,{at - 0.001:0.####},{at + seconds - 0.5 / fps:0.####})'[{marked}]");
            return marked;
        }
        return result;
    }

    public static string FilterName(Transition kind) => kind switch
    {
        Transition.FadeBlack => "fadeblack", Transition.FadeWhite => "fadewhite", Transition.Wipe => "wipeleft", Transition.WipeRight => "wiperight",
        Transition.Slide => "slideleft", Transition.SlideRight => "slideright", Transition.SlideUp => "slideup", Transition.ZoomIn => "zoomin",
        Transition.Circle => "circleopen", Transition.Blur => "hblur", Transition.Pixels => "pixelize", Transition.Grain => "dissolve", _ => "fade"
    };

    /// <summary>The hidden area in even pixels, always inside the picture.</summary>
    public static Rectangle BlurArea(Overlay o, Size canvas)
    {
        int w = CaptureCommand.Even(Math.Clamp((int)Math.Round(o.Width * canvas.Width), 8, canvas.Width)), h = CaptureCommand.Even(Math.Clamp((int)Math.Round(o.Height * canvas.Height), 8, canvas.Height));
        int x = Math.Clamp((int)Math.Round(o.X * canvas.Width - w / 2.0), 0, canvas.Width - w), y = Math.Clamp((int)Math.Round(o.Y * canvas.Height - h / 2.0), 0, canvas.Height - h);
        return new Rectangle(x / 2 * 2, y / 2 * 2, w, h);
    }

    /// <summary>
    /// Hides a part of the picture. It is first made very small: what is averaged away there cannot be
    /// brought back by sharpening the finished video.
    /// </summary>
    private string AddBlur(string below, Overlay o, double begin, double end, Size canvas, int fps)
    {
        var a = BlurArea(o, canvas);
        double square = Math.Min(canvas.Width, canvas.Height) * (0.008 + 0.05 * o.Strength); // size of one square, or of the blur
        int w = Math.Max(2, (int)Math.Round(a.Width / square)), h = Math.Max(2, (int)Math.Round(a.Height / square));
        string main = Name("k"), part = Name("k"), hidden = Name("k"), result = Name("x");
        double from = Math.Max(begin, o.Start), to = Math.Min(end, o.End);
        Filter($"[{below}]split[{main}][{part}]");
        Filter($"[{part}]crop={a.Width}:{a.Height}:{a.X}:{a.Y},format=yuv444p,scale={w}:{h}:flags=area,scale={a.Width}:{a.Height}:flags={(o.Squares ? "neighbor" : "bicubic")},setsar=1,format=yuv420p[{hidden}]");
        Filter($"[{main}][{hidden}]overlay={a.X}:{a.Y}:format=yuv420:enable='between(t,{from - begin - 0.001:0.####},{to - begin - 0.5 / fps:0.####})'[{result}]");
        return result;
    }

    private string AddVideo(string below, Overlay o, double begin, double end, Size canvas, int fps, string matrix)
    {
        var (w, h) = VideoSize(o, canvas);
        double from = Math.Max(begin, o.Start), to = Math.Min(end, o.End), at = from - begin;
        int input = Input($"-ss {o.In + from - o.Start:0.######} -t {to - from:0.######} -i {Ffmpeg.Quote(o.Media!.File)}");
        string small = Name("o"), result = Name("x");
        string opacity = o.Opacity < 0.995 ? string.Create(Inv, $",colorchannelmixer=aa={o.Opacity:0.###}") : "";
        // colorchannelmixer needs RGB; without it the picture can stay as it is.
        string picture = string.Create(Inv, $"[{input}:v:0]setpts=PTS-STARTPTS,fps={fps}{(EditorShape.IsEqualSided(o) ? ",crop=min(iw\\,ih):min(iw\\,ih)" : "")},scale={w}:{h}:flags=bicubic:out_color_matrix={matrix}:out_range=tv,setsar=1");
        if (o.Mask is OverlayMask.Rounded or OverlayMask.Circle or OverlayMask.Oval)
        {
            string file = $"mask{_inputCount}.raw", whole = Name("o"), cut = Name("o");
            File.WriteAllBytes(Path.Combine(_folder, file), EditorShape.Mask(o, w, h));
            int mask = Input($"-f rawvideo -pixel_format gray -video_size {w}x{h} -framerate {fps} -i {Ffmpeg.Quote(Path.Combine(_folder, file))}");
            _filters.Append($"{picture},format=yuva420p[{whole}];\n[{whole}][{mask}:v:0]alphamerge[{cut}];\n");
            picture = $"[{cut}]null";
        }
        _filters.Append(picture);
        Filter($",format={(opacity.Length > 0 ? "rgba" : "yuva420p")}{opacity},scale=out_color_matrix={matrix}:out_range=tv,format=yuva420p{Fades(o, from, to, 0)},setpts=PTS+{at:0.######}/TB[{small}]");
        Filter($"[{below}][{small}]overlay={o.X * canvas.Width - w / 2.0:0}:{o.Y * canvas.Height - h / 2.0:0}:format=yuv420:eof_action=repeat:enable='between(t,{at - 0.001:0.####},{to - begin - 0.5 / fps:0.####})'[{result}]");
        // Border and shadow lie above the video and below the next one.
        if (EditorShape.Frame(o, w, h, canvas) is not { } frame) return result;
        string frameFile = $"frame{_inputCount}.raw";
        File.WriteAllBytes(Path.Combine(_folder, frameFile), frame.Data);
        return AddStill(result, o, frameFile, new Size(frame.W, frame.H), begin, end, canvas, fps, matrix);
    }

    public static (int W, int H) VideoSize(Overlay o, Size canvas)
    {
        int w = CaptureCommand.Even(Math.Max(16, (int)Math.Round(o.Width * canvas.Width)));
        return (w, EditorShape.IsEqualSided(o) ? w : CaptureCommand.Even(Math.Max(16, (int)Math.Round(w * (double)o.Media!.Height / o.Media.Width))));
    }

    /// <param name="shift">Time in the filter at which <paramref name="from"/> happens.</param>
    private static string Fades(Overlay o, double from, double to, double shift)
    {
        var text = "";
        if (o.FadeIn > 0 && from < o.Start + o.FadeIn)
            text += string.Create(Inv, $",fade=t=in:st={o.Start - from + shift:0.####}:d={o.FadeIn:0.####}:alpha=1");
        if (o.FadeOut > 0 && to > o.End - o.FadeOut)
            text += string.Create(Inv, $",fade=t=out:st={o.End - o.FadeOut - from + shift:0.####}:d={o.FadeOut:0.####}:alpha=1");
        return text;
    }

    private string AddPicture(string below, Overlay o, double begin, double end, Size canvas, int fps, string matrix)
    {
        using var picture = EditorDraw.Render(o, canvas);
        if (picture == null) return below;
        string file = $"picture{_inputCount}.raw";
        EditorDraw.WriteRaw(picture, Path.Combine(_folder, file));
        return AddStill(below, o, file, picture.Size, begin, end, canvas, fps, matrix);
    }

    private string AddStill(string below, Overlay o, string file, Size size, double begin, double end, Size canvas, int fps, string matrix)
    {
        int input = Input($"-f rawvideo -pixel_format bgra -video_size {size.Width}x{size.Height} -framerate {fps} -i {Ffmpeg.Quote(Path.Combine(_folder, file))}");
        double from = Math.Max(begin, o.Start), to = Math.Min(end, o.End);
        // A fade that began in an earlier part of the export has to go on where it was: time starts at the item's own start.
        bool fades = o.FadeIn > 0 && from < o.Start + o.FadeIn || o.FadeOut > 0 && to > o.End - o.FadeOut;
        string chain = o.Opacity < 0.995 ? string.Create(Inv, $"format=rgba,colorchannelmixer=aa={o.Opacity:0.###},") : "";
        chain += $"scale=out_color_matrix={matrix}:out_range=tv,format=yuva420p";
        if (fades)
        {
            int skipped = (int)Math.Round((from - o.Start) * fps), count = (int)Math.Ceiling((to - from) * fps) + 1;
            chain += string.Create(Inv, $",loop=loop={count}:size=1:start=0,setpts=(N+{skipped})/{fps}/TB{Fades(o, o.Start, o.End, 0)},trim=end_frame={count},setpts=N/{fps}/TB+{from - begin:0.######}/TB");
        }
        string small = Name("o"), result = Name("x");
        Filter($"[{input}:v:0]{chain}[{small}]");
        var place = EditorDraw.Place(o, size, canvas, o.Start + EditorDraw.SlideSeconds);
        string x = place.X.ToString("0", Inv), y = place.Y.ToString("0", Inv), t = string.Create(Inv, $"(t-{o.Start - begin:0.####})");
        if (o.Motion == TextMotion.Credits) y = string.Create(Inv, $"H-(H+h)*{t}/{Math.Max(0.1, o.Length):0.####}");
        else if (o.Motion == TextMotion.SlideIn)
            x = string.Create(Inv, $"{place.X:0}-({place.X:0}+w)*pow(max(0,1-{t}/{EditorDraw.SlideSeconds}),3)");
        Filter($"[{below}][{small}]overlay=x='{x}':y='{y}':format=yuv420:eof_action=repeat:enable='between(t,{from - begin - 0.001:0.####},{to - begin - 0.5 / fps:0.####})'[{result}]");
        return result;
    }

    // ----------------------------------------------------------------- sound

    public static bool HasSound(EditState s) => s.Clips.Any(c => c.HasSound) || s.Sounds.Any(x => x.Volume > 0) || s.Overlays.Any(o => o.HasSound);

    /// <summary>Adds all sound from <paramref name="from"/> to <paramref name="to"/>, mixed, as [a].</summary>
    public void Audio(double from, double to)
    {
        var s = _state;
        double total = to - from;
        var voices = new List<string>();
        var music = new List<(string Name, bool Duck)>();

        string Part(string file, string before, double fileTime, double start, double length, double speed, double volume,
            double fadeIn, double fadeOut, bool denoise)
        {
            double skip = Math.Max(0, from - start), use = Math.Min(length, to - start) - skip, at = Math.Max(0, start - from);
            int input = Input($"{before}-ss {fileTime + skip * speed:0.######} -t {use * speed + 0.1:0.######} -vn -i {Ffmpeg.Quote(file)}");
            var chain = new StringBuilder("aresample=48000:async=1:first_pts=0,aformat=sample_fmts=fltp:channel_layouts=stereo");
            if (denoise) chain.Append(",").Append(VoiceCleaner.Prepare(_folder));
            foreach (var tempo in Tempo(speed)) chain.Append(Inv, $",atempo={tempo:0.######}");
            if (Math.Abs(volume - 1) > 0.001) chain.Append(Inv, $",volume={volume:0.###}");
            chain.Append(Inv, $",apad=whole_dur={use:0.######},atrim=end={use:0.######}");
            if (fadeIn > 0.001 && skip < fadeIn) chain.Append(Inv, $",afade=t=in:st=0:d={fadeIn - skip:0.####}");
            if (fadeOut > 0.001 && skip + use > length - fadeOut + 0.001)
                chain.Append(Inv, $",afade=t=out:st={Math.Max(0, length - fadeOut - skip):0.####}:d={fadeOut:0.####}");
            // Silence in front. The filter "adelay" loses a part of it when the sound before was cut.
            if (at > 0.0005) chain.Append(Inv, $",asetpts=PTS+{at:0.######}/TB,aresample=async=1:first_pts=0");
            string name = Name("s");
            Filter($"[{input}:a:0]{chain}[{name}]");
            return name;
        }
        bool Heard(double start, double end) => start < to - 0.02 && end > from + 0.02;

        for (int i = 0; i < s.Clips.Count; i++)
        {
            var c = s.Clips[i];
            double start = s.StartOf(i);
            if (!c.HasSound || !Heard(start, start + c.Length)) continue;
            // During a transition the sound changes over as well.
            voices.Add(Part(c.Media.File, "", c.In, start, c.Length, c.Speed, c.Volume,
                Math.Max(c.FadeIn, s.OverlapAt(i)), Math.Max(c.FadeOut, s.OverlapAt(i + 1)), c.Denoise));
        }
        foreach (var o in s.Overlays.Where(o => o.HasSound && Heard(o.Start, o.End)))
            voices.Add(Part(o.Media!.File, "", o.In, o.Start, o.Length, 1, o.Volume, o.FadeIn, o.FadeOut, false));
        foreach (var x in s.Sounds.Where(x => x.Volume > 0 && Heard(x.Start, x.End)))
        {
            // A looped file is read from its beginning; the time before "In" is passed quickly.
            string name = Part(x.File, x.Loop ? "-stream_loop -1 " : "", x.In, x.Start, x.Length, x.Speed, x.Volume, x.FadeIn, x.FadeOut, x.Denoise);
            if (x.Kind == SoundKind.Music) music.Add((name, x.Duck)); else voices.Add(name);
        }

        string Mix(List<string> names)
        {
            if (names.Count == 1) return names[0];
            string mixed = Name("m");
            Filter($"{string.Concat(names.Select(n => $"[{n}]"))}amix=inputs={names.Count}:duration=longest:dropout_transition=0:normalize=0[{mixed}]");
            return mixed;
        }
        var all = new List<string>();
        var quiet = music.Where(m => m.Duck).Select(m => m.Name).ToList();
        all.AddRange(music.Where(m => !m.Duck).Select(m => m.Name));
        if (voices.Count > 0)
        {
            string voice = Mix(voices);
            if (quiet.Count > 0)
            {
                string heard = Name("d"), key = Name("d"), ducked = Name("d");
                Filter($"[{voice}]apad=whole_dur={total:0.####},atrim=end={total:0.####},asplit[{heard}][{key}]");
                Filter($"[{Mix(quiet)}][{key}]sidechaincompress=threshold=0.02:ratio=9:attack=40:release=700:knee=4[{ducked}]");
                all.Add(heard);
                all.Add(ducked);
            }
            else all.Add(voice);
        }
        else all.AddRange(quiet);
        bool several = voices.Count + music.Count > 1;
        if (all.Count == 0) Filter($"anullsrc=r=48000:cl=stereo,atrim=end={total:0.####}[a]");
        // The limiter only works when several loud sounds come together; without it they would crackle.
        else Filter($"[{Mix(all)}]{(several ? "alimiter=limit=0.96:level=0:attack=3:release=60," : "")}apad=whole_dur={total:0.####},atrim=end={total:0.####}[a]");
    }

    /// <summary>One tempo filter only does 0.5 to 2 well, so larger changes are made in steps.</summary>
    private static IEnumerable<double> Tempo(double speed)
    {
        while (speed > 2.0001) { yield return 2; speed /= 2; }
        while (speed < 0.4999) { yield return 0.5; speed /= 0.5; }
        if (Math.Abs(speed - 1) > 0.0005) yield return speed;
    }

    /// <summary>Many filters are longer than a Windows command line may be, so they go through a file.</summary>
    public string FilterArgs(string name)
    {
        File.WriteAllText(Path.Combine(_folder, name), Filters);
        return $"-/filter_complex {Ffmpeg.Quote(Path.Combine(_folder, name))} ";
    }
}

using System.Drawing.Drawing2D;

namespace ApnaRecorder;

public enum PickKind { None, Clip, Overlay, Sound }

/// <summary>What is selected in the editor: a clip by its number, everything else by its id.</summary>
public readonly record struct Pick(PickKind Kind, int Index = -1, Guid Id = default)
{
    public static readonly Pick None = new(PickKind.None);
}

/// <summary>
/// Time line with one lane for the videos, and lanes for text, stickers and sound that appear when needed.
/// Scale on top: click = go there, drag = select a part. Clip: click = select, drag = other place in the
/// order, drag at an end = shorten. Other items: drag = move, drag at an end = shorter or longer.
/// </summary>
public sealed class TimelineView : Control
{
    private enum Drag { None, Range, Clip, ClipLeft, ClipRight, Item, ItemLeft, ItemRight }

    private EditState _state = new();   // as it is saved
    private EditState _shown = new();   // with the change that is being dragged
    private double _position, _perSecond = 20, _left; // pixels per second, first visible second
    private bool _fitAll = true;
    private Drag _drag;
    private double _grabTime;
    private Point _grabPoint;
    private Clip? _clip;
    private Item? _item;
    private int _dropAt = -1;
    private readonly HScrollBar _scroll = new() { Dock = DockStyle.Bottom, Visible = false, SmallChange = 40 };

    public double Position => _position;
    public (double From, double To)? Range { get; private set; }
    public Pick Selected { get; private set; } = Pick.None;

    public event Action<double>? Moved;
    public event Action? RangeChanged, SelectionChanged;
    public event Action<int, Clip>? ClipTrimmed;
    public event Action<int, int>? ClipMoved;
    public event Action<Item>? ItemChanged;
    /// <summary>While an end is dragged: show this moment of the changed edit.</summary>
    public event Action<EditState, double>? Trimming;

    public TimelineView()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        BackColor = Color.FromArgb(24, 24, 29);
        Controls.Add(_scroll);
        _scroll.Scroll += (_, e) => { _left = e.NewValue / _perSecond; Invalidate(); };
    }

    private float Dpi => DeviceDpi / 96f;
    private int S(double v) => (int)Math.Round(v * Dpi);
    private int Side => S(12);
    private int RulerHeight => S(26);

    // ---------------------------------------------------------------- layout

    private sealed record Box(Pick Pick, RectangleF Area, double Start, double End);
    private List<Box> _boxes = new();
    private int _videoTop, _videoHeight, _wanted;

    /// <summary>Height at which every lane fits.</summary>
    public int WantedHeight => _wanted;

    public void Load(EditState state)
    {
        _state = _shown = state;
        if (Range is { } r && r.To > state.Length + 0.05) SetRange(null);
        if (Selected.Kind == PickKind.Clip && Selected.Index >= state.Clips.Count ||
            Selected.Kind is PickKind.Overlay && state.Overlays.All(o => o.Id != Selected.Id) ||
            Selected.Kind is PickKind.Sound && state.Sounds.All(s => s.Id != Selected.Id)) Select(Pick.None);
        _position = Math.Clamp(_position, 0, state.Length);
        LayOut();
    }

    private static List<int> Lanes<T>(IReadOnlyList<T> items) where T : Item
    {
        var ends = new List<double>();
        var result = new int[items.Count];
        foreach (int i in Enumerable.Range(0, items.Count).OrderBy(i => items[i].Start))
        {
            int lane = ends.FindIndex(e => e <= items[i].Start + 0.001);
            if (lane < 0) { lane = ends.Count; ends.Add(0); }
            ends[lane] = items[i].End;
            result[i] = lane;
        }
        return result.ToList();
    }

    private void LayOut()
    {
        int room = Math.Max(50, Width - 2 * Side);
        double length = Math.Max(1, _shown.Length);
        if (_fitAll && _drag == Drag.None) { _perSecond = room / length; _left = 0; }
        bool scroll = !_fitAll && length * _perSecond > room + 2;
        if (_scroll.Visible != scroll) _scroll.Visible = scroll;
        if (scroll)
        {
            int all = (int)(length * _perSecond);
            _left = Math.Clamp(_left, 0, (all - room) / _perSecond);
            _scroll.Maximum = all;
            _scroll.LargeChange = room;
            _scroll.Value = Math.Clamp((int)(_left * _perSecond), 0, Math.Max(0, all - room));
        }
        else _left = 0;

        var over = Lanes(_shown.Overlays);
        var sound = Lanes(_shown.Sounds);
        int overLanes = over.Count == 0 ? 0 : over.Max() + 1, soundLanes = sound.Count == 0 ? 0 : sound.Max() + 1;
        _videoHeight = S(52);
        int lane = S(25), gap = S(3);
        _wanted = RulerHeight + (overLanes + soundLanes) * (lane + gap) + _videoHeight + S(12) + (scroll ? _scroll.Height : 0);
        int free = Height - RulerHeight - _videoHeight - S(12) - (scroll ? _scroll.Height : 0);
        if (overLanes + soundLanes > 0) lane = Math.Clamp(free / (overLanes + soundLanes) - gap, S(9), lane); // too many lanes: thinner
        _videoTop = RulerHeight + overLanes * (lane + gap) + S(2);

        _boxes = new List<Box>();
        for (int i = 0; i < _shown.Clips.Count; i++)
        {
            double a = _shown.StartOf(i), b = _shown.EndOf(i);
            _boxes.Add(new Box(new Pick(PickKind.Clip, i), new RectangleF(X(a), _videoTop, Math.Max(2, X(b) - X(a)), _videoHeight), a, b));
        }
        for (int i = 0; i < _shown.Overlays.Count; i++)
        {
            var o = _shown.Overlays[i];
            _boxes.Add(new Box(new Pick(PickKind.Overlay, -1, o.Id), new RectangleF(X(o.Start), RulerHeight + (overLanes - 1 - over[i]) * (lane + gap), Math.Max(4, X(o.End) - X(o.Start)), lane), o.Start, o.End));
        }
        for (int i = 0; i < _shown.Sounds.Count; i++)
        {
            var o = _shown.Sounds[i];
            _boxes.Add(new Box(new Pick(PickKind.Sound, -1, o.Id), new RectangleF(X(o.Start), _videoTop + _videoHeight + gap + sound[i] * (lane + gap), Math.Max(4, X(o.End) - X(o.Start)), lane), o.Start, o.End));
        }
        Invalidate();
    }

    private float X(double seconds) => (float)(Side + (seconds - _left) * _perSecond);
    private double Seconds(int x) => (x - Side) / _perSecond + _left;

    protected override void OnResize(EventArgs e) { base.OnResize(e); LayOut(); }

    public void Zoom(double factor, int? at = null)
    {
        int x = at ?? (int)X(_position);
        double time = Seconds(x), all = Math.Max(50, Width - 2 * Side) / Math.Max(1, _state.Length);
        double next = Math.Clamp(_perSecond * factor, all, 400);
        _fitAll = next <= all * 1.001;
        _perSecond = next;
        _left = time - (x - Side) / _perSecond;
        LayOut();
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (ModifierKeys.HasFlag(Keys.Control)) Zoom(e.Delta > 0 ? 1.25 : 0.8, e.X);
        else if (_scroll.Visible) { _left -= e.Delta / 120.0 * 60 / _perSecond; LayOut(); }
    }

    // -------------------------------------------------------------- state

    public void SetPosition(double seconds, bool follow = false)
    {
        _position = Math.Clamp(seconds, 0, _state.Length);
        if (follow && !_fitAll && (X(_position) > Width - S(40) || X(_position) < Side))
        {
            _left = _position - S(40) / _perSecond;
            LayOut();
        }
        Invalidate();
    }

    public void Select(Pick pick)
    {
        if (pick == Selected) return;
        Selected = pick;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void SetRange((double From, double To)? range)
    {
        if (range is { } s) range = s.To < s.From ? (s.To, s.From) : s;
        Range = range is { } r && r.To - r.From >= 0.05 ? (Math.Max(0, r.From), Math.Min(_state.Length, r.To)) : null;
        RangeChanged?.Invoke();
        Invalidate();
    }

    // -------------------------------------------------------------- mouse

    private Box? At(Point p, out Drag drag)
    {
        // The selected item first: its ends stay reachable when items touch each other.
        var hits = _boxes.Where(b => RectangleF.Inflate(b.Area, S(3), 0).Contains(p)).OrderByDescending(b => b.Pick == Selected).ThenByDescending(b => b.Area.Contains(p)).ToList();
        var box = hits.FirstOrDefault();
        drag = Drag.None;
        if (box == null) return null;
        bool clip = box.Pick.Kind == PickKind.Clip;
        float edge = Math.Min(S(7), box.Area.Width / 4);
        drag = p.X < box.Area.Left + edge ? clip ? Drag.ClipLeft : Drag.ItemLeft
            : p.X > box.Area.Right - edge ? clip ? Drag.ClipRight : Drag.ItemRight
            : clip ? Drag.Clip : Drag.Item;
        return box;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button != MouseButtons.Left || _state.Clips.Count == 0) return;
        _grabPoint = e.Location;
        _grabTime = Math.Clamp(Seconds(e.X), 0, _state.Length);
        if (e.Y < RulerHeight)
        {
            _drag = Drag.Range;
            GoTo(_grabTime);
            return;
        }
        var box = At(e.Location, out _drag);
        if (box == null)
        {
            Select(Pick.None);
            GoTo(_grabTime);
            return;
        }
        Select(box.Pick);
        if (box.Pick.Kind == PickKind.Clip) _clip = _state.Clips[box.Pick.Index];
        else _item = (Item?)_state.Overlays.Find(o => o.Id == box.Pick.Id) ?? _state.Sounds.Find(s => s.Id == box.Pick.Id);
        if (_drag is Drag.Clip or Drag.Item) GoTo(_grabTime);
    }

    private void GoTo(double time)
    {
        SetPosition(time);
        Moved?.Invoke(_position);
    }

    /// <summary>Nearby clip borders, item ends and the red line attract what is dragged.</summary>
    private double Snap(double time, Guid own = default)
    {
        var places = new List<double> { 0, _position };
        for (int i = 0; i < _state.Clips.Count; i++) places.Add(_state.EndOf(i));
        places.AddRange(_state.Overlays.Where(o => o.Id != own).SelectMany(o => new[] { o.Start, o.End }));
        places.AddRange(_state.Sounds.Where(o => o.Id != own).SelectMany(o => new[] { o.Start, o.End }));
        double best = places.OrderBy(p => Math.Abs(p - time)).First();
        return Math.Abs(best - time) * _perSecond <= S(7) ? best : time;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag == Drag.None)
        {
            At(e.Location, out var would);
            Cursor = e.Y < RulerHeight ? Cursors.IBeam : would is Drag.ClipLeft or Drag.ClipRight or Drag.ItemLeft or Drag.ItemRight ? Cursors.SizeWE
                : would == Drag.None ? Cursors.Default : Cursors.Hand;
            return;
        }
        double now = Seconds(e.X), by = now - _grabTime;
        bool moved = Math.Abs(e.X - _grabPoint.X) > S(4);
        switch (_drag)
        {
            case Drag.Range:
                now = Math.Clamp(now, 0, _state.Length);
                if (moved) SetRange((_grabTime, now));
                GoTo(now);
                break;
            case Drag.Clip when moved:
                int target = 0;
                while (target < _state.Clips.Count && now > (_state.StartOf(target) + _state.EndOf(target)) / 2) target++;
                _dropAt = target;
                Invalidate();
                break;
            case Drag.ClipLeft or Drag.ClipRight when moved && _clip != null: DragClipEnd(by); break;
            case Drag.Item or Drag.ItemLeft or Drag.ItemRight when moved && _item != null: DragItem(by); break;
        }
    }

    private Clip? _newClip;
    private Item? _newItem;

    private void DragClipEnd(double by)
    {
        var c = _clip!;
        int index = Selected.Index;
        double start = _state.StartOf(index), least = Math.Max(0.1, 2.0 / c.Media.Fps);
        if (c.Freeze > 0)
            _newClip = c with { Freeze = Math.Clamp(c.Freeze + (_drag == Drag.ClipRight ? by : -by), least, 600) };
        else if (_drag == Drag.ClipRight)
        {
            double end = Snap(start + c.Length + by);
            _newClip = c with { Out = Math.Clamp(c.In + (end - start) * c.Speed, c.In + least * c.Speed, c.Media.Duration) };
        }
        else _newClip = c with { In = Math.Clamp(c.In + by * c.Speed, 0, c.Out - least * c.Speed) };
        _shown = _state with { Clips = _state.Clips.SetItem(index, _newClip) };
        LayOut();
        Trimming?.Invoke(_shown, _drag == Drag.ClipRight ? _shown.EndOf(index) - 1.0 / c.Media.Fps : _shown.StartOf(index) + _shown.OverlapAt(index));
    }

    private void DragItem(double by)
    {
        var i = _item!;
        double longest = i is Sound { Loop: false } s ? (s.FileLength - s.In) / s.Speed : i is Overlay { Kind: OverlayKind.Video } v ? v.Media!.Duration - v.In : 36000;
        if (_drag == Drag.Item)
        {
            double start = Snap(i.Start + by, i.Id), end = Snap(i.End + by, i.Id);
            if (start == i.Start + by && end != i.End + by) start = end - i.Length;
            _newItem = i with { Start = Math.Clamp(start, 0, Math.Max(0, _state.Length - 0.1)) };
        }
        else if (_drag == Drag.ItemRight)
            _newItem = i with { Length = Math.Clamp(Snap(i.End + by, i.Id) - i.Start, 0.1, longest) };
        else
        {
            double cut = Snap(i.Start + by, i.Id) - i.Start;
            double before = i is Sound { Loop: false } x ? x.In / x.Speed : i is Overlay { Kind: OverlayKind.Video } y ? y.In : i.Start; // sound before the cut can be brought back
            cut = Math.Clamp(cut, -Math.Min(before, i.Start), i.Length - 0.1);
            _newItem = i is Sound { Loop: false } or Overlay { Kind: OverlayKind.Video } ? Keep(i.WithoutBegin(cut), i) : i with { Start = i.Start + cut, Length = i.Length - cut };
        }
        _shown = _newItem is Overlay o
            ? _state with { Overlays = _state.Overlays.SetItem(_state.Overlays.FindIndex(x => x.Id == o.Id), o) }
            : _state with { Sounds = _state.Sounds.SetItem(_state.Sounds.FindIndex(x => x.Id == i.Id), (Sound)_newItem) };
        LayOut();

        static Item Keep(Item item, Item old) => item is Sound a ? a with { FadeIn = ((Sound)old).FadeIn } : ((Overlay)item) with { FadeIn = ((Overlay)old).FadeIn };
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var drag = _drag;
        _drag = Drag.None;
        int drop = _dropAt;
        _dropAt = -1;
        var (clip, item) = (_newClip, _newItem);
        (_clip, _newClip, _item, _newItem) = (null, null, null, null);
        _shown = _state;
        if (drag == Drag.Range && Math.Abs(e.X - _grabPoint.X) <= S(4) && Range != null) SetRange(null); // a click takes the selection away
        else if (drag == Drag.Clip && drop >= 0) ClipMoved?.Invoke(Selected.Index, drop);
        else if (clip != null) ClipTrimmed?.Invoke(Selected.Index, clip);
        else if (item != null) ItemChanged?.Invoke(item);
        LayOut();
    }

    // ------------------------------------------------------------- painting

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        using var small = new Font("Segoe UI", 8);
        using var bold = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        if (_shown.Clips.Count == 0)
        {
            using var big = new Font("Segoe UI", 11);
            TextRenderer.DrawText(g, "Drop videos here, or press \"+ Video\"", big, ClientRectangle, Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // Scale with a round distance, about every 90 pixels.
        double rough = 90 * Dpi / _perSecond;
        double step = new[] { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.FirstOrDefault(v => v >= rough, 7200);
        using (var line = new Pen(Color.FromArgb(70, 70, 80)))
            for (double t = Math.Floor(Math.Max(0, _left) / step) * step; t <= _shown.Length + 0.001 && X(t) < Width; t += step)
            {
                g.DrawLine(line, X(t), S(17), X(t), RulerHeight - S(2));
                g.DrawString(EditorForm.Time(t, step < 1), small, Brushes.Silver, X(t) + 1, S(1));
            }

        if (Range is { } r)
            using (var fill = new SolidBrush(Color.FromArgb(60, 255, 170, 40)))
            using (var strong = new SolidBrush(Color.FromArgb(255, 170, 40)))
            {
                g.FillRectangle(fill, X(r.From), 0, X(r.To) - X(r.From), Height);
                g.FillRectangle(strong, X(r.From), RulerHeight - S(6), X(r.To) - X(r.From), S(4));
            }

        foreach (var b in _boxes)
        {
            if (b.Area.Right < 0 || b.Area.Left > Width) continue;
            var (text, colour) = Describe(b.Pick);
            var area = RectangleF.Inflate(b.Area, -0.5f, 0);
            using var fill = new SolidBrush(colour);
            using var path = Round(area, Math.Min(S(5), area.Width / 3));
            g.FillPath(fill, path);
            bool chosen = b.Pick == Selected;
            using (var pen = new Pen(chosen ? Color.White : Color.FromArgb(24, 24, 29), chosen ? 2.2f : 1)) g.DrawPath(pen, path);
            if (chosen && area.Width > S(20))
                foreach (float x in new[] { area.Left + S(4), area.Right - S(4) })
                    using (var grip = new Pen(Color.White, 2)) g.DrawLine(grip, x, area.Top + area.Height * 0.3f, x, area.Bottom - area.Height * 0.3f);
            if (area.Width > S(24))
            {
                // Behind the sign of a transition nothing could be read.
                var free = RectangleF.Inflate(area, -S(9), -1);
                float over = b.Pick.Kind == PickKind.Clip ? (float)(_shown.OverlapAt(b.Pick.Index) * _perSecond) : 0;
                if (over > 0) free = RectangleF.FromLTRB(Math.Min(free.Right, free.Left + over), free.Top, free.Right, free.Bottom);
                TextRenderer.DrawText(g, text, b.Pick.Kind == PickKind.Clip ? bold : small, Rectangle.Round(free), Color.White,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }
        // Transitions: where two clips overlap.
        for (int i = 1; i < _shown.Clips.Count; i++)
            if (_shown.OverlapAt(i) is > 0 and var over)
            {
                float x = X(_shown.StartOf(i)), w = Math.Max(S(8), (float)(over * _perSecond));
                using var back = new SolidBrush(Color.FromArgb(190, 235, 235, 245));
                g.FillPolygon(back, new[] { new PointF(x, _videoTop), new PointF(x + w, _videoTop + _videoHeight), new PointF(x + w, _videoTop), new PointF(x, _videoTop + _videoHeight) });
            }
        if (_dropAt >= 0)
        {
            float x = X(_dropAt < _shown.Clips.Count ? _shown.StartOf(_dropAt) : _shown.Length);
            using var pen = new Pen(Color.Yellow, S(4));
            g.DrawLine(pen, x, _videoTop - S(4), x, _videoTop + _videoHeight + S(4));
        }

        float p = X(_position);
        using var needle = new Pen(Color.FromArgb(255, 70, 70), 2);
        g.DrawLine(needle, p, S(12), p, Height);
        using var red = new SolidBrush(Color.FromArgb(255, 70, 70));
        g.FillPolygon(red, new[] { new PointF(p - S(6), S(8)), new PointF(p + S(6), S(8)), new PointF(p, S(18)) });
    }

    private (string Text, Color Colour) Describe(Pick pick)
    {
        if (pick.Kind == PickKind.Clip)
        {
            var c = _shown.Clips[pick.Index];
            string more = (c.Freeze > 0 ? "  still" : "") + (c.Speed != 1 ? $"  {c.Speed:0.##}x" : "") + (c.Muted ? "  no sound" : "") + (c.Look.IsNeutral ? "" : "  colour");
            return (Path.GetFileNameWithoutExtension(c.Media.File) + more, c.Freeze > 0 ? Color.FromArgb(96, 86, 150) : Color.FromArgb(44, 98, 160));
        }
        if (pick.Kind == PickKind.Overlay)
        {
            var o = _shown.Overlays.First(x => x.Id == pick.Id);
            return o.Kind switch
            {
                OverlayKind.Text => ("T  " + o.Text.Replace('\n', ' '), Color.FromArgb(160, 90, 40)),
                OverlayKind.Shape => (o.Shape.ToString(), Color.FromArgb(150, 70, 110)),
                OverlayKind.Image => (Path.GetFileName(o.File), Color.FromArgb(150, 70, 110)),
                _ => (Path.GetFileName(o.Media!.File), Color.FromArgb(60, 110, 130))
            };
        }
        var s = _shown.Sounds.First(x => x.Id == pick.Id);
        return (s.Kind switch { SoundKind.Music => "Music  ", SoundKind.Voice => "Voice  ", _ => "Sound  " } + Path.GetFileNameWithoutExtension(s.File),
            s.Kind == SoundKind.Music ? Color.FromArgb(30, 120, 80) : Color.FromArgb(70, 125, 50));
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1, radius * 2);
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

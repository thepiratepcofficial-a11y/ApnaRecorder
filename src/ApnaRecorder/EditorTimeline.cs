using System.Drawing.Drawing2D;

namespace ApnaRecorder;

public enum PickKind { None, Clip, Overlay, Sound, Join }

/// <summary>What is selected in the editor: a clip by its number, everything else by its id. Join = the place between clip Index - 1 and clip Index.</summary>
public readonly record struct Pick(PickKind Kind, int Index = -1, Guid Id = default)
{
    public static readonly Pick None = new(PickKind.None);
}

/// <summary>
/// Time line with one lane for the videos, and lanes for text, stickers and sound that appear when needed.
/// Scale on top: click = go there, drag = select a part. Clip: click = select, drag = other place in the
/// order, drag at an end = shorten. Other items: drag = move, drag at an end = shorter or longer.
/// Ctrl + click or a frame drawn in the empty area selects several. A group is always selected as a whole.
/// </summary>
public sealed class TimelineView : Control
{
    private enum Drag { None, Range, Clip, ClipLeft, ClipRight, Item, ItemLeft, ItemRight, Frame }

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
    private Point _mouse;
    private bool _reduce; // a click on one of several selected things: only that one stays selected
    private Guid _primary;
    private readonly HashSet<Guid> _ids = new();
    private readonly HScrollBar _scroll = new() { Dock = DockStyle.Bottom, Visible = false, SmallChange = 40 };

    public double Position => _position;
    public (double From, double To)? Range { get; private set; }
    public Pick Selected { get; private set; } = Pick.None;

    public event Action<double>? Moved;
    public event Action? RangeChanged, SelectionChanged;
    public event Action<int, Clip>? ClipTrimmed;
    /// <summary>Put these clips in front of the clip with this number.</summary>
    public event Action<IReadOnlyCollection<Guid>, int>? ClipsMoved;
    public event Action<IReadOnlyCollection<Item>>? ItemsChanged;
    /// <summary>Everything that is selected; <see cref="Selected"/> is the one whose settings are shown.</summary>
    public IReadOnlyCollection<Guid> SelectedIds => _ids;
    public event Action? Zoomed;
    /// <summary>The button between two clips was clicked.</summary>
    public event Action<int>? JoinClicked;
    /// <summary>Right mouse button.</summary>
    public event Action<Point>? MenuWanted;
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
        // Clips are found again by their id: their number changes when something is added, moved or deleted.
        var known = EditProject.Members(state).Select(m => m.Id).ToHashSet();
        int before = _ids.Count;
        _ids.RemoveWhere(i => !known.Contains(i));
        var pick = Find(Selected.Kind == PickKind.Join, _primary);
        if (pick.Kind == PickKind.None && _ids.Count > 0) pick = Find(false, _primary = _ids.First());
        if (pick != Selected || before != _ids.Count)
        {
            if (pick.Kind == PickKind.None) { _primary = default; _ids.Clear(); }
            Selected = pick;
            SelectionChanged?.Invoke();
        }
        _position = Math.Clamp(_position, 0, state.Length);
        LayOut();
    }

    private Pick Find(bool join, Guid id)
    {
        if (id == Guid.Empty) return Pick.None;
        int clip = _state.Clips.FindIndex(c => c.Id == id);
        if (join) return clip > 0 ? new Pick(PickKind.Join, clip) : Pick.None;
        if (clip >= 0) return new Pick(PickKind.Clip, clip);
        if (_state.Overlays.Exists(o => o.Id == id)) return new Pick(PickKind.Overlay, -1, id);
        return _state.Sounds.Exists(o => o.Id == id) ? new Pick(PickKind.Sound, -1, id) : Pick.None;
    }

    private Guid IdOf(Pick pick) => pick.Kind is PickKind.Clip or PickKind.Join ? pick.Index >= 0 && pick.Index < _state.Clips.Count ? _state.Clips[pick.Index].Id : Guid.Empty : pick.Id;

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
        if (_drag == Drag.None && (_fitAll || _perSecond <= room / length)) { _fitAll = true; _perSecond = room / length; _left = 0; }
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
        _videoHeight = S(60);
        int lane = S(25), gap = S(3);
        _wanted = RulerHeight + (overLanes + soundLanes) * (lane + gap) + _videoHeight + S(26) + (scroll ? _scroll.Height : 0);
        int free = Height - RulerHeight - _videoHeight - S(22) - (scroll ? _scroll.Height : 0);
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

    private const double Closest = 800; // pixels per second at 100 % scaling
    private double Whole => Math.Max(50, Width - 2 * Side) / Math.Max(1, _state.Length);

    /// <summary>0 = the whole video fits, 1 = closest.</summary>
    public double ZoomPart
    {
        get => _fitAll || Whole >= Closest * Dpi ? 0 : Math.Clamp(Math.Log(_perSecond / Whole) / Math.Log(Closest * Dpi / Whole), 0, 1);
        set => ZoomTo(Whole * Math.Pow(Math.Max(1, Closest * Dpi / Whole), Math.Clamp(value, 0, 1)), null);
    }

    public void Fit() => ZoomTo(0, null);
    public void Zoom(double factor, int? at = null) => ZoomTo(_perSecond * factor, at);

    /// <summary>The moment under the mouse, or the red line, or else the middle, stays where it is.</summary>
    private void ZoomTo(double next, int? at)
    {
        float needle = X(_position);
        double x = at ?? (needle >= 0 && needle <= Width ? needle : Width / 2.0);
        double time = (x - Side) / _perSecond + _left, whole = Whole;
        next = Math.Clamp(next, whole, Math.Max(whole, Closest * Dpi));
        _fitAll = next <= whole * 1.001;
        _perSecond = next;
        _left = time - (x - Side) / _perSecond;
        LayOut();
        Zoomed?.Invoke();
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

    /// <param name="alone">Only this one, although it belongs to a group.</param>
    public void Select(Pick pick, bool alone = false)
    {
        var id = IdOf(pick);
        if (id == Guid.Empty) pick = Pick.None;
        SelectMany(pick.Kind is PickKind.None or PickKind.Join ? Array.Empty<Guid>() : alone ? new[] { id } : EditProject.WithGroups(_state, new[] { id }), pick);
    }

    private void SelectMany(IEnumerable<Guid> ids, Pick primary)
    {
        var wanted = ids.ToHashSet();
        if (primary == Selected && wanted.SetEquals(_ids)) return;
        _ids.Clear();
        _ids.UnionWith(wanted);
        _primary = IdOf(primary);
        Selected = primary;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    public void SelectAll()
    {
        var all = EditProject.Members(_state).Select(m => m.Id).ToList();
        if (all.Count > 0) SelectMany(all, Selected.Kind is PickKind.None or PickKind.Join ? Find(false, all[0]) : Selected);
    }

    /// <summary>Ctrl + click: takes it in, or out again, together with its group.</summary>
    private void Toggle(Pick pick)
    {
        var part = EditProject.WithGroups(_state, new[] { IdOf(pick) });
        var next = _ids.ToHashSet();
        if (next.Contains(IdOf(pick))) next.ExceptWith(part); else next.UnionWith(part);
        SelectMany(next, next.Count == 0 ? Pick.None : next.Contains(IdOf(pick)) ? pick : next.Contains(_primary) ? Selected : Find(false, next.First()));
    }

    public void SetRange((double From, double To)? range)
    {
        if (range is { } s) range = s.To < s.From ? (s.To, s.From) : s;
        Range = range is { } r && r.To - r.From >= 0.05 ? (Math.Max(0, r.From), Math.Min(_state.Length, r.To)) : null;
        RangeChanged?.Invoke();
        Invalidate();
    }

    // -------------------------------------------------------------- mouse

    /// <summary>Shorter side of the two clips in pixels: that much room there is for the button between them.</summary>
    private double JoinRoom(int i) => Math.Min(_shown.Clips[i - 1].Length, _shown.Clips[i].Length) * _perSecond;
    private bool JoinShown(int i) => JoinRoom(i) > S(16);
    private bool JoinNamed(int i) => JoinRoom(i) > S(130);

    /// <summary>The button between two clips: "+ Transition", or picture, name and duration of the transition that is there.</summary>
    private RectangleF JoinArea(int index)
    {
        float middle = (X(_shown.StartOf(index)) + X(_shown.EndOf(index - 1))) / 2;
        bool has = _shown.Clips[index].Transition != Transition.None, named = JoinNamed(index);
        float w = named ? S(has ? 118 : 98) : S(has ? 36 : 28), h = S(has ? 32 : 28);
        return new RectangleF(middle - w / 2, _videoTop + (_videoHeight - h) / 2f, w, h);
    }

    private int JoinAt(Point p)
    {
        for (int i = 1; i < _shown.Clips.Count; i++) if (JoinShown(i) && RectangleF.Inflate(JoinArea(i), S(2), S(3)).Contains(p)) return i;
        return 0;
    }

    /// <summary>The place between two clips that is nearest to the mouse, 0 = there is only one clip.</summary>
    public int NearestJoin(int x) => Enumerable.Range(1, Math.Max(0, _state.Clips.Count - 1)).OrderBy(i => Math.Abs(X(_state.StartOf(i) + _state.OverlapAt(i) / 2) - x)).FirstOrDefault();

    /// <summary>Where a video would be inserted: borders of clips and the red line attract.</summary>
    public (double Time, bool Splits) InsertPlace(int x)
    {
        double time = Math.Clamp(Seconds(x), 0, _state.Length);
        double Near(IEnumerable<double> places, int pixels) => places.OrderBy(p => Math.Abs(p - time)).FirstOrDefault(-1) is >= 0 and var best && Math.Abs(best - time) * _perSecond <= pixels ? best : -1;
        double border = Near(Enumerable.Range(0, _state.Clips.Count).Select(_state.StartOf).Append(_state.Length), S(12));
        if (border >= 0) return (border, false);
        double line = Near(new[] { _position }, S(6));
        return (line >= 0 ? line : time, _state.Clips.Count > 0);
    }

    public double TimeAt(int x) => Math.Clamp(Snap(Seconds(x)), 0, _state.Length);

    // What is being dragged over the time line from outside.
    private (double From, double To, string Text, bool Line)? _hint;
    private int _hintJoin;

    public void HintInsert(int x) { var (t, splits) = InsertPlace(x); SetHint((t, t, splits ? "Split and insert here" : "Insert here", true), 0); }
    public void HintItem(int x, double length, string text) { double t = TimeAt(x); SetHint((t, t + length, text, false), 0); }
    /// <summary>A transition is dragged here. With one clip only, the clip will be cut at this place.</summary>
    public void HintJoin(int x)
    {
        int join = NearestJoin(x);
        double t = TimeAt(x);
        SetHint(join > 0 ? null : (t, t, "Cut here and add the transition", true), join);
    }
    public void ClearHint() => SetHint(null, 0);

    private void SetHint((double, double, string, bool)? hint, int join)
    {
        if (_hint == hint && _hintJoin == join) return;
        (_hint, _hintJoin) = (hint, join);
        Invalidate();
    }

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
        if (_state.Clips.Count == 0 || _drag != Drag.None) return;
        if (e.Button == MouseButtons.Right)
        {
            if (e.Y >= RulerHeight && At(e.Location, out _) is { } under && !_ids.Contains(IdOf(under.Pick))) Select(under.Pick);
            GoTo(Math.Clamp(Seconds(e.X), 0, _state.Length));
            MenuWanted?.Invoke(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;
        _grabPoint = _mouse = e.Location;
        _grabTime = Math.Clamp(Seconds(e.X), 0, _state.Length);
        _reduce = false;
        bool more = ModifierKeys.HasFlag(Keys.Control);
        if (e.Y < RulerHeight)
        {
            _drag = Drag.Range;
            GoTo(_grabTime);
            return;
        }
        if (JoinAt(e.Location) is > 0 and var join)
        {
            Select(new Pick(PickKind.Join, join));
            GoTo(_state.StartOf(join) + _state.OverlapAt(join) / 2);
            JoinClicked?.Invoke(join);
            return;
        }
        var box = At(e.Location, out _drag);
        if (box == null) { _drag = Drag.Frame; return; }
        if (more) { Toggle(box.Pick); _drag = Drag.None; return; }
        if (_ids.Contains(IdOf(box.Pick)))
        {
            _reduce = !EditProject.WithGroups(_state, new[] { IdOf(box.Pick) }).SetEquals(_ids);
            SelectMany(_ids.ToList(), box.Pick);
        }
        else Select(box.Pick);
        if (box.Pick.Kind == PickKind.Clip) _clip = _state.Clips[box.Pick.Index];
        else _item = (Item?)_state.Overlays.Find(o => o.Id == box.Pick.Id) ?? _state.Sounds.Find(s => s.Id == box.Pick.Id);
        // Clips have no free place, so a group with a clip in it is moved like a clip.
        if (_drag == Drag.Item && _state.Clips.Exists(c => _ids.Contains(c.Id))) _drag = Drag.Clip;
        if (_drag is Drag.Clip or Drag.Item) GoTo(_grabTime);
    }

    private void GoTo(double time)
    {
        SetPosition(time);
        Moved?.Invoke(_position);
    }

    /// <summary>Nearby clip borders, item ends and the red line attract what is dragged.</summary>
    private double Snap(double time, bool dragging = false)
    {
        var places = new List<double> { 0, _position };
        for (int i = 0; i < _state.Clips.Count; i++) places.Add(_state.EndOf(i));
        places.AddRange(_state.Overlays.Where(o => !dragging || !_ids.Contains(o.Id)).SelectMany(o => new[] { o.Start, o.End }));
        places.AddRange(_state.Sounds.Where(o => !dragging || !_ids.Contains(o.Id)).SelectMany(o => new[] { o.Start, o.End }));
        double best = places.OrderBy(p => Math.Abs(p - time)).First();
        return Math.Abs(best - time) * _perSecond <= S(7) ? best : time;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drag == Drag.None)
        {
            At(e.Location, out var would);
            Cursor = JoinAt(e.Location) > 0 ? Cursors.Hand : e.Y < RulerHeight ? Cursors.IBeam : would is Drag.ClipLeft or Drag.ClipRight or Drag.ItemLeft or Drag.ItemRight ? Cursors.SizeWE
                : would == Drag.None ? Cursors.Default : Cursors.Hand;
            return;
        }
        _mouse = e.Location;
        if (_scroll.Visible && (e.X < S(14) || e.X > Width - S(14))) // zoomed in: moves on at the borders
        {
            _left += (e.X < S(14) ? -12 : 12) * Dpi / _perSecond;
            LayOut();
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
            case Drag.Frame: Invalidate(); break;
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
    private List<Item>? _newItems;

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

    private IEnumerable<Item> ItemsOf(IEnumerable<Guid> ids)
    {
        var set = ids as ICollection<Guid> ?? ids.ToList();
        return _state.Overlays.Where(o => set.Contains(o.Id)).Cast<Item>().Concat(_state.Sounds.Where(s => set.Contains(s.Id)));
    }

    private void DragItem(double by)
    {
        var i = _item!;
        var all = ItemsOf(_ids).ToList();
        if (_drag == Drag.Item)
        {
            double start = Snap(i.Start + by, true), end = Snap(i.End + by, true);
            if (start == i.Start + by && end != i.End + by) start = end - i.Length;
            // The first one stops at the beginning, and the distances inside the selection stay.
            by = Math.Clamp(start - i.Start, -all.Min(x => x.Start), Math.Max(0, _state.Length - 0.1 - i.Start));
            _newItems = all.Select(x => x with { Start = x.Start + by }).ToList();
        }
        else if (_drag == Drag.ItemRight)
        {
            double change = Math.Max(Snap(i.End + by, true) - i.End, 0.1 - i.Length);
            // Others of the selection that end at the same moment are trimmed too.
            _newItems = all.Where(x => x.Id == i.Id || Math.Abs(x.End - i.End) < 0.1)
                .Select(x => x with { Length = Math.Max(0.1, EditProject.Longest(x, x.Length + change)) }).ToList();
        }
        else
        {
            double cut = Snap(i.Start + by, true) - i.Start;
            _newItems = all.Where(x => x.Id == i.Id || Math.Abs(x.Start - i.Start) < 0.1).Select(x => CutBegin(x, cut)).ToList();
        }
        var changed = _newItems.ToDictionary(x => x.Id);
        _shown = _state with
        {
            Overlays = _state.Overlays.ConvertAll(o => changed.TryGetValue(o.Id, out var n) ? (Overlay)n : o),
            Sounds = _state.Sounds.ConvertAll(s => changed.TryGetValue(s.Id, out var n) ? (Sound)n : s)
        };
        LayOut();
    }

    private static Item CutBegin(Item i, double cut)
    {
        bool file = i is Sound { Loop: false } or Overlay { Kind: OverlayKind.Video };
        double before = i is Sound { Loop: false } x ? x.In / x.Speed : i is Overlay { Kind: OverlayKind.Video } y ? y.In : i.Start; // sound before the cut can be brought back
        cut = Math.Clamp(cut, -Math.Min(before, i.Start), Math.Max(0, i.Length - 0.1));
        if (!file) return i with { Start = i.Start + cut, Length = i.Length - cut };
        var item = i.WithoutBegin(cut);
        return item is Sound a ? a with { FadeIn = ((Sound)i).FadeIn } : ((Overlay)item) with { FadeIn = ((Overlay)i).FadeIn };
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var drag = _drag;
        _drag = Drag.None;
        int drop = _dropAt;
        _dropAt = -1;
        var (clip, items) = (_newClip, _newItems);
        (_clip, _newClip, _item, _newItems) = (null, null, null, null);
        _shown = _state;
        if (drag == Drag.Range && Math.Abs(e.X - _grabPoint.X) <= S(4) && Range != null) SetRange(null); // a click takes the selection away
        else if (drag == Drag.Frame)
        {
            if (Math.Abs(e.X - _grabPoint.X) + Math.Abs(e.Y - _grabPoint.Y) <= S(6)) { Select(Pick.None); GoTo(_grabTime); }
            else
            {
                var frame = Frame(e.Location);
                var inside = _boxes.Where(b => b.Area.IntersectsWith(frame)).ToList();
                var ids = EditProject.WithGroups(_state, inside.Select(b => IdOf(b.Pick)).Concat(ModifierKeys.HasFlag(Keys.Control) ? _ids : Enumerable.Empty<Guid>()));
                SelectMany(ids, inside.Count > 0 ? inside[0].Pick : ids.Count > 0 ? Selected : Pick.None);
            }
        }
        else if (drag == Drag.Clip && drop >= 0) ClipsMoved?.Invoke(_ids.ToList(), drop);
        else if (clip != null) ClipTrimmed?.Invoke(Selected.Index, clip);
        else if (items != null) ItemsChanged?.Invoke(items);
        else if (_reduce) Select(Selected);
        _reduce = false;
        LayOut();
    }

    private RectangleF Frame(Point now) => RectangleF.FromLTRB(Math.Min(now.X, _grabPoint.X), Math.Min(now.Y, _grabPoint.Y), Math.Max(now.X, _grabPoint.X) + 1, Math.Max(now.Y, _grabPoint.Y) + 1);

    /// <summary>Stops the current mouse action without changing anything. False when there was none.</summary>
    public bool CancelDrag()
    {
        if (_drag == Drag.None) return false;
        _drag = Drag.None;
        _dropAt = -1;
        (_clip, _newClip, _item, _newItems) = (null, null, null, null);
        _shown = _state;
        LayOut();
        return true;
    }

    // ------------------------------------------------------------- painting

    private static readonly Color[] GroupColours = { Color.Gold, Color.DeepSkyBlue, Color.LimeGreen, Color.HotPink, Color.Orange, Color.Violet, Color.Turquoise };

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
            TextRenderer.DrawText(g, "Drop videos here, or press \"Video\" on the left", big, ClientRectangle, Color.Silver, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }

        // Scale with a round distance, about every 90 pixels.
        double rough = 90 * Dpi / _perSecond;
        double step = new[] { 0.1, 0.2, 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.FirstOrDefault(v => v >= rough, 7200);
        int parts = step switch { 15 => 3, 30 or 60 or 1800 or 3600 => 6, 0.1 or 0.2 => 2, _ => 5 };
        using (var line = new Pen(Color.FromArgb(70, 70, 80)))
        {
            for (long n = (long)(Math.Max(0, _left) / step * parts); n * step / parts <= _shown.Length + 0.001 && X(n * step / parts) < Width; n++)
                g.DrawLine(line, X(n * step / parts), S(21), X(n * step / parts), RulerHeight - S(2));
            for (double t = Math.Floor(Math.Max(0, _left) / step) * step; t <= _shown.Length + 0.001 && X(t) < Width; t += step)
            {
                g.DrawLine(line, X(t), S(17), X(t), RulerHeight - S(2));
                g.DrawString(EditorForm.Time(t, step < 1), small, Brushes.Silver, X(t) + 1, S(1));
            }
        }

        if (Range is { } r)
            using (var fill = new SolidBrush(Color.FromArgb(60, 255, 170, 40)))
            using (var strong = new SolidBrush(Color.FromArgb(255, 170, 40)))
            {
                g.FillRectangle(fill, X(r.From), 0, X(r.To) - X(r.From), Height);
                g.FillRectangle(strong, X(r.From), RulerHeight - S(6), X(r.To) - X(r.From), S(4));
            }

        var groups = EditProject.Members(_shown).Where(m => m.Group != Guid.Empty).ToList();
        var numbers = groups.Select(m => m.Group).Distinct().ToList();
        var groupOf = groups.ToDictionary(m => m.Id, m => numbers.IndexOf(m.Group));
        foreach (var b in _boxes)
        {
            if (b.Area.Right < 0 || b.Area.Left > Width) continue;
            var (text, colour) = Describe(b.Pick);
            if (groupOf.TryGetValue(IdOf(b.Pick), out int own)) text = $"[Group {own + 1}] {text}";
            var area = RectangleF.Inflate(b.Area, -0.5f, 0);
            using var fill = new SolidBrush(colour);
            using var path = Round(area, Math.Min(S(5), area.Width / 3));
            g.FillPath(fill, path);
            bool first = b.Pick == Selected, chosen = first || _ids.Contains(IdOf(b.Pick));
            using (var pen = new Pen(first ? Color.White : chosen ? Color.FromArgb(190, 210, 255) : Color.FromArgb(24, 24, 29), chosen ? 2.2f : 1)) g.DrawPath(pen, path);
            bool grouped = groupOf.TryGetValue(IdOf(b.Pick), out int number);
            if (grouped) // coloured strip and number of the group
                using (var strip = new SolidBrush(GroupColours[number % GroupColours.Length])) g.FillRectangle(strip, area.Left + 1, area.Bottom - S(4), area.Width - 2, S(3));
            if (first && area.Width > S(20))
                foreach (float x in new[] { area.Left + S(4), area.Right - S(4) })
                    using (var grip = new Pen(Color.White, 2)) g.DrawLine(grip, x, area.Top + area.Height * 0.3f, x, area.Bottom - area.Height * 0.3f);
            if (area.Width > S(24))
            {
                // Behind the sign of a transition nothing could be read.
                var free = RectangleF.Inflate(area, -S(9), -1);
                float over = b.Pick.Kind == PickKind.Clip ? (float)(_shown.OverlapAt(b.Pick.Index) * _perSecond) : 0;
                if (over > 0) free = RectangleF.FromLTRB(Math.Min(free.Right, free.Left + over), free.Top, free.Right, free.Bottom);
                if (b.Pick.Kind == PickKind.Clip) // not below the buttons between the clips
                {
                    int n = b.Pick.Index;
                    if (n > 0 && JoinShown(n)) free = RectangleF.FromLTRB(Math.Min(free.Right, Math.Max(free.Left, JoinArea(n).Right + S(4))), free.Top, free.Right, free.Bottom);
                    if (n + 1 < _shown.Clips.Count && JoinShown(n + 1)) free = RectangleF.FromLTRB(free.Left, free.Top, Math.Max(free.Left, Math.Min(free.Right, JoinArea(n + 1).Left - S(2))), free.Bottom);
                }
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
        for (int i = 1; i < _shown.Clips.Count; i++)
        {
            bool target = _hintJoin == i, chosen = Selected.Kind == PickKind.Join && Selected.Index == i, named = JoinNamed(i);
            if (!target && !JoinShown(i)) continue;
            var area = JoinArea(i);
            var kind = _shown.Clips[i].Transition;
            using var shape = Round(target ? RectangleF.Inflate(area, S(5), S(5)) : area, target ? S(12) : S(8));
            using var back = new SolidBrush(target ? Color.Gold : kind != Transition.None ? Color.FromArgb(250, 28, 60, 105) : Color.FromArgb(245, 40, 130, 220));
            using var edge = new Pen(chosen || target ? Color.White : Color.FromArgb(200, 225, 255), chosen || target ? 3 : 1.3f);
            g.FillPath(back, shape);
            g.DrawPath(edge, shape);
            var ink = target ? Color.Black : Color.White;
            var centred = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            if (kind == Transition.None)
            {
                float cx = named ? area.X + S(14) : area.X + area.Width / 2, cy = area.Y + area.Height / 2, q = S(6);
                using (var plus = new Pen(ink, S(3))) { g.DrawLine(plus, cx - q, cy, cx + q, cy); g.DrawLine(plus, cx, cy - q, cx, cy + q); }
                if (named) TextRenderer.DrawText(g, "Transition", bold, Rectangle.Round(new RectangleF(area.X + S(22), area.Y, area.Width - S(24), area.Height)), ink, centred);
            }
            else
            {
                LibraryItem.PaintTransition(g, new RectangleF(area.X + S(4), area.Y + S(5), S(28), area.Height - S(10)), kind);
                if (!named) continue;
                var line = Rectangle.Round(new RectangleF(area.X + S(34), area.Y + S(2), area.Width - S(36), area.Height / 2 - S(1)));
                TextRenderer.DrawText(g, LibraryPanel.NameOf(kind), bold, line, ink, centred | TextFormatFlags.EndEllipsis);
                line.Offset(0, line.Height);
                TextRenderer.DrawText(g, $"{_shown.OverlapAt(i):0.0} s", small, line, ink, centred);
            }
        }
        // No room for the name in the button? Then name and duration stand on the edge of the clips.
        float labelsEnd = float.MinValue;
        for (int i = 1; i < _shown.Clips.Count; i++)
        {
            if (_shown.Clips[i].Transition == Transition.None || JoinNamed(i)) continue;
            string text = $"{LibraryPanel.NameOf(_shown.Clips[i].Transition)} {_shown.OverlapAt(i):0.0} s";
            int w = TextRenderer.MeasureText(g, text, small, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + S(8);
            float middle = X(_shown.StartOf(i) + _shown.OverlapAt(i) / 2);
            var label = new RectangleF(Math.Clamp(middle - w / 2f, 0, Math.Max(0, Width - w)), _videoTop + _videoHeight - S(15), w, S(15));
            if (middle < 0 || middle > Width || label.Left < labelsEnd) continue;
            labelsEnd = label.Right + S(2);
            using var plate = Round(label, S(4));
            using var dark = new SolidBrush(Color.FromArgb(235, 28, 60, 105));
            g.FillPath(dark, plate);
            TextRenderer.DrawText(g, text, small, Rectangle.Round(label), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        if (_dropAt >= 0)
        {
            float x = X(_dropAt < _shown.Clips.Count ? _shown.StartOf(_dropAt) : _shown.Length);
            using var pen = new Pen(Color.Yellow, S(4));
            g.DrawLine(pen, x, _videoTop - S(4), x, _videoTop + _videoHeight + S(4));
            using var ghost = new SolidBrush(Color.FromArgb(120, 120, 180, 240));
            g.FillRectangle(ghost, _mouse.X - S(45), _videoTop + S(8), S(90), _videoHeight - S(16));
        }
        if (_hint is { } h)
        {
            float x = X(h.From), end = Math.Max(x + S(30), X(h.To));
            using var pen = new Pen(Color.Yellow, S(3));
            using var ghost = new SolidBrush(Color.FromArgb(130, 255, 220, 60));
            if (h.Line) g.DrawLine(pen, x, RulerHeight - S(4), x, _videoTop + _videoHeight + S(6));
            else g.FillRectangle(ghost, x, RulerHeight, end - x, S(22));
            var size = TextRenderer.MeasureText(h.Text, bold);
            var label = new Rectangle((int)Math.Clamp(h.Line ? x - size.Width / 2f : x, 0, Math.Max(0, Width - size.Width - S(8))), h.Line ? _videoTop + S(4) : RulerHeight, size.Width + S(8), S(22));
            if (h.Line) g.FillRectangle(Brushes.Yellow, label);
            TextRenderer.DrawText(g, h.Text, bold, label, h.Line ? Color.Black : Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
        if (_drag == Drag.Frame && _mouse != _grabPoint)
        {
            var frame = Frame(_mouse);
            using var fill = new SolidBrush(Color.FromArgb(50, 120, 180, 255));
            using var pen = new Pen(Color.FromArgb(150, 200, 255)) { DashStyle = DashStyle.Dash };
            g.FillRectangle(fill, frame);
            g.DrawRectangle(pen, frame.X, frame.Y, frame.Width, frame.Height);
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
                OverlayKind.Blur => (o.Squares ? "Hidden area (squares)" : "Blurred area", Color.FromArgb(95, 95, 110)),
                OverlayKind.Shape => (EditorTemplates.NameOf(o.Shape), Color.FromArgb(150, 70, 110)),
                OverlayKind.Image => (Path.GetFileName(o.File), Color.FromArgb(150, 70, 110)),
                _ => (Path.GetFileName(o.Media!.File), Color.FromArgb(60, 110, 130))
            };
        }
        var s = _shown.Sounds.First(x => x.Id == pick.Id);
        return (s.Kind switch { SoundKind.Music => "Music  ", SoundKind.Voice => "Voice  ", SoundKind.Extra => "Audio  ", _ => "Sound  " } + Path.GetFileNameWithoutExtension(s.File),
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

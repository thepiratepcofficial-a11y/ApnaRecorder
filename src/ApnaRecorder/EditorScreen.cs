using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ApnaRecorder;

/// <summary>
/// The picture in the editor. The video is painted pixel by pixel, never stretched. Text, stickers and
/// images are painted on top, and can be moved with the mouse and resized at the corner. A group moves
/// together; with Ctrl only the part under the mouse.
/// </summary>
public sealed class PreviewScreen : Control
{
    private Bitmap? _picture;
    private double _time;
    private EditState _state = new();
    private Guid? _selected;
    private readonly Dictionary<Overlay, Bitmap?> _pictures = new();
    private Size _picturesFor;
    private IReadOnlyCollection<Guid> _ids = Array.Empty<Guid>();
    private Dictionary<Guid, Overlay> _dragged = new();
    private (Overlay Item, string Text)? _ghost;
    private bool _resizing;
    private Point _grab;
    private Overlay? _before;

    /// <summary>The user moved or resized an item. True = finished.</summary>
    public event Action<IReadOnlyCollection<Item>, bool>? ItemsChanged;
    /// <summary>True = only this one, without its group.</summary>
    public event Action<Guid?, bool>? ItemClicked;

    public PreviewScreen()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = Color.FromArgb(14, 14, 17);
    }

    /// <summary>Place of the video inside this control, in real pixels.</summary>
    public Rectangle Canvas
    {
        get
        {
            var shape = _state.Canvas(1080);
            double scale = Math.Min((Width - 12) / (double)shape.Width, (Height - 12) / (double)shape.Height);
            int w = Math.Max(16, CaptureCommand.Even((int)(shape.Width * scale))), h = Math.Max(16, CaptureCommand.Even((int)(shape.Height * scale)));
            return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
        }
    }

    public void SetState(EditState state, Guid? selected, IReadOnlyCollection<Guid> ids)
    {
        _ids = ids;
        _state = state;
        _selected = selected;
        // Forget pictures that are no longer used.
        var used = state.Overlays.Select(EditorDraw.PictureKey).ToHashSet();
        foreach (var old in _pictures.Keys.Where(k => !used.Contains(k)).ToList()) { _pictures[old]?.Dispose(); _pictures.Remove(old); }
        Invalidate();
    }

    public void Show(Bitmap picture, double time)
    {
        var old = _picture;
        _picture = picture;
        _time = time;
        old?.Dispose();
        Invalidate();
    }

    /// <summary>For items on top: the time moved, the video picture comes later.</summary>
    public void SetTime(double time) { _time = time; Invalidate(); }

    /// <summary>Position in the picture, 0..1. Null = not above the picture.</summary>
    public PointF? PlaceAt(Point p)
    {
        if (!ClientRectangle.Contains(p)) return null;
        var c = Canvas;
        return new PointF(Math.Clamp((p.X - c.X) / (float)c.Width, 0, 1), Math.Clamp((p.Y - c.Y) / (float)c.Height, 0, 1));
    }

    /// <summary>While it plays everything looks as in the finished video. Otherwise what is selected is shown completely: at the
    /// beginning of a fade or movement it would be invisible, right after it was added.</summary>
    public bool Playing { get => _playing; set { if (_playing == value) return; _playing = value; Invalidate(); } }
    private bool _playing;

    private bool Steady(Overlay o) => _dragged.ContainsKey(o.Id) || !_playing && _ids.Contains(o.Id);

    private double TimeOf(Overlay o) => !Steady(o) ? _time : o.Motion != TextMotion.Credits ? Math.Max(_time, o.Start + EditorDraw.SlideSeconds)
        : _dragged.ContainsKey(o.Id) ? o.Start + o.Length / 2 : _time;

    /// <summary>What is being dragged here from the library. Null = nothing.</summary>
    public void SetGhost(Overlay? item, string text = "") { if (item == null && _ghost == null) return; _ghost = item == null ? null : (item, text); Invalidate(); }

    private Bitmap? PictureOf(Overlay o)
    {
        var size = Canvas.Size;
        if (size != _picturesFor)
        {
            foreach (var p in _pictures.Values) p?.Dispose();
            _pictures.Clear();
            _picturesFor = size;
        }
        var key = EditorDraw.PictureKey(o);
        if (_pictures.TryGetValue(key, out var known)) return known;
        Bitmap? made = null;
        try { made = EditorDraw.Render(o, size); } catch { /* not an image */ }
        return _pictures[key] = made;
    }

    private RectangleF AreaOf(Overlay o)
    {
        var canvas = Canvas;
        SizeF size;
        if (o.Kind == OverlayKind.Blur) { var a = EditorGraph.BlurArea(o, canvas.Size); a.Offset(canvas.Location); return a; }
        if (o.Kind == OverlayKind.Video) { var (w, h) = EditorGraph.VideoSize(o, canvas.Size); size = new SizeF(w, h); }
        else if (PictureOf(o) is { } p) size = p.Size;
        else return RectangleF.Empty;
        var place = EditorDraw.Place(o, size, canvas.Size, TimeOf(o));
        return new RectangleF(canvas.X + place.X, canvas.Y + place.Y, size.Width, size.Height);
    }

    private IEnumerable<Overlay> OnScreen => _state.Overlays.Where(o => _time >= o.Start - 0.001 && _time < o.End);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var canvas = Canvas;
        if (_picture == null) { using var black = new SolidBrush(Color.Black); g.FillRectangle(black, canvas); }
        else
        {
            // Same size: copied exactly. Stretched only right after resizing the window, or while playing on a slow PC.
            g.InterpolationMode = _picture.Size == canvas.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(_picture, canvas);
            g.CompositingMode = CompositingMode.SourceOver;
        }
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.SetClip(canvas);
        foreach (var o in OnScreen)
        {
            if (o.Kind is OverlayKind.Video or OverlayKind.Blur || PictureOf(o) is not { } p) continue;
            var area = AreaOf(o);
            using var look = new ImageAttributes();
            look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)(Steady(o) ? o.Opacity : EditorDraw.OpacityAt(o, _time)) });
            g.DrawImage(p, new Rectangle((int)Math.Round(area.X), (int)Math.Round(area.Y), p.Width, p.Height), 0, 0, p.Width, p.Height, GraphicsUnit.Pixel, look);
        }
        if (_ghost is { } ghost) PaintGhost(g, ghost.Item, ghost.Text);
        g.ResetClip();
        // Thin frames around the other selected things.
        using (var thin = new Pen(Color.FromArgb(150, 200, 255), 1) { DashStyle = DashStyle.Dash })
            foreach (var o in OnScreen.Where(o => _ids.Contains(o.Id) && o.Id != _selected))
                if (AreaOf(o) is { IsEmpty: false } area) g.DrawRectangle(thin, area.X, area.Y, area.Width, area.Height);
        if (OnScreen.FirstOrDefault(o => o.Id == _selected) is not { } chosen) return;
        var frame = AreaOf(chosen);
        if (frame.IsEmpty) return;
        using var pen = new Pen(Color.FromArgb(255, 190, 60), 2) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, frame.X, frame.Y, frame.Width, frame.Height);
        g.FillRectangle(Brushes.Orange, Corner(frame));
    }

    private void PaintGhost(Graphics g, Overlay item, string text)
    {
        RectangleF area;
        if (item.Kind is OverlayKind.Text or OverlayKind.Shape && PictureOf(item with { Motion = TextMotion.None }) is { } p)
        {
            var place = EditorDraw.Place(item with { Motion = TextMotion.None }, p.Size, Canvas.Size, item.Start + item.Length / 2);
            area = new RectangleF(Canvas.X + place.X, Canvas.Y + place.Y, p.Width, p.Height);
            g.DrawImage(p, area);
        }
        else
        {
            float w = (float)item.Width * Canvas.Width, h = item.Height > 0 ? (float)item.Height * Canvas.Height : w * 0.5625f;
            area = new RectangleF(Canvas.X + (float)item.X * Canvas.Width - w / 2, Canvas.Y + (float)item.Y * Canvas.Height - h / 2, w, h);
            using var fill = new SolidBrush(Color.FromArgb(150, 60, 90, 130));
            g.FillRectangle(fill, area);
            TextRenderer.DrawText(g, text, Font, Rectangle.Round(area), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }
        using var pen = new Pen(Color.Yellow, 2) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, area.X, area.Y, area.Width, area.Height);
    }

    private RectangleF Corner(RectangleF area)
    {
        float s = 14 * DeviceDpi / 96f;
        return new RectangleF(area.Right - s / 2, area.Bottom - s / 2, s, s);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        Focus();
        if (e.Button != MouseButtons.Left) return;
        var chosen = OnScreen.FirstOrDefault(o => o.Id == _selected);
        _resizing = chosen != null && RectangleF.Inflate(Corner(AreaOf(chosen)), 4, 4).Contains(e.Location);
        var hit = _resizing ? chosen : OnScreen.LastOrDefault(o => AreaOf(o).Contains(e.Location));
        bool alone = ModifierKeys.HasFlag(Keys.Control);
        if (hit?.Id != _selected || alone) ItemClicked?.Invoke(hit?.Id, alone);
        _dragged.Clear();
        _before = hit;
        _grab = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_before == null)
        {
            var chosen = OnScreen.FirstOrDefault(o => o.Id == _selected);
            Cursor = chosen != null && Corner(AreaOf(chosen)).Contains(e.Location) ? Cursors.SizeNWSE
                : OnScreen.Any(o => AreaOf(o).Contains(e.Location)) ? Cursors.SizeAll : Cursors.Default;
            return;
        }
        double dx = (e.X - _grab.X) / (double)Canvas.Width, dy = (e.Y - _grab.Y) / (double)Canvas.Height;
        if (Math.Abs(e.X - _grab.X) + Math.Abs(e.Y - _grab.Y) < 3 && _dragged.Count == 0) return;
        if (_resizing)
        {
            double factor = Math.Clamp(1 + 2 * dx / Math.Max(0.02, AreaOf(_before).Width / Canvas.Width), 0.1, 10);
            Overlay next;
            if (_before.CanStretch) // width and height freely; the opposite corner stays
            {
                double w = Math.Clamp(_before.Width + dx, 0.01, 1.5), h = Math.Clamp(_before.Height + dy, 0.008, 1.5);
                next = _before with { Width = w, Height = h, X = _before.X + (w - _before.Width) / 2, Y = _before.Y + (h - _before.Height) / 2 };
            }
            else next = _before.Kind == OverlayKind.Text
                ? _before with { Size = Math.Clamp(_before.Size * factor, 0.015, 0.6), Width = Math.Clamp(_before.Width * Math.Max(1, factor), 0.05, 1) }
                : _before with { Width = Math.Clamp(_before.Width * factor, 0.02, 1.5) };
            _dragged[next.Id] = next;
        }
        else
        {
            if (_moving.Count == 0) _moving = _state.Overlays.Where(o => o.Id == _before.Id || _ids.Contains(_before.Id) && _ids.Contains(o.Id)).ToList();
            double x = _before.X + dx, y = _before.Y + dy;
            if (Math.Abs(x - 0.5) < 0.012) x = 0.5; // snaps to the middle
            if (Math.Abs(y - 0.5) < 0.012) y = 0.5;
            // All of them stay inside the picture and keep their distances.
            dx = Math.Clamp(x - _before.X, Math.Min(0, -_moving.Min(o => o.X)), Math.Max(0, 1 - _moving.Max(o => o.X)));
            dy = Math.Clamp(y - _before.Y, Math.Min(0, -_moving.Min(o => o.Y)), Math.Max(0, 1 - _moving.Max(o => o.Y)));
            foreach (var o in _moving) _dragged[o.Id] = o with { X = o.X + dx, Y = o.Y + dy };
        }
        ItemsChanged?.Invoke(_dragged.Values.ToList(), false);
    }

    private List<Overlay> _moving = new(); // as they were when the mouse was pressed

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var done = _dragged.Values.ToList();
        _dragged.Clear();
        _moving = new();
        _before = null;
        if (done.Count > 0) ItemsChanged?.Invoke(done, true);
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _picture?.Dispose();
            foreach (var p in _pictures.Values) p?.Dispose();
            _pictures.Clear();
        }
        base.Dispose(disposing);
    }
}

using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace ApnaRecorder;

/// <summary>
/// The picture in the editor. The video is painted pixel by pixel, never stretched. Text, stickers and
/// images are painted on top, and can be moved with the mouse and resized at the corner.
/// </summary>
public sealed class PreviewScreen : Control
{
    private Bitmap? _picture;
    private double _time;
    private EditState _state = new();
    private Guid? _selected;
    private readonly Dictionary<Overlay, Bitmap?> _pictures = new();
    private Size _picturesFor;
    private Overlay? _dragged;
    private bool _resizing;
    private Point _grab;
    private Overlay? _before;

    /// <summary>The user moved or resized an item. True = finished.</summary>
    public event Action<Overlay, bool>? ItemChanged;
    public event Action<Guid?>? ItemClicked;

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

    public void SetState(EditState state, Guid? selected)
    {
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
        if (o.Kind == OverlayKind.Video) { var (w, h) = EditorGraph.VideoSize(o, canvas.Size); size = new SizeF(w, h); }
        else if (PictureOf(o) is { } p) size = p.Size;
        else return RectangleF.Empty;
        var place = EditorDraw.Place(o, size, canvas.Size, _dragged?.Id == o.Id ? o.Start + EditorDraw.SlideSeconds : _time);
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
            // Same size: copied exactly. Only in the moment after resizing the window it is stretched.
            g.InterpolationMode = _picture.Size == canvas.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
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
            if (o.Kind == OverlayKind.Video || PictureOf(o) is not { } p) continue;
            var area = AreaOf(o);
            using var look = new ImageAttributes();
            look.SetColorMatrix(new ColorMatrix { Matrix33 = (float)(_dragged?.Id == o.Id ? o.Opacity : EditorDraw.OpacityAt(o, _time)) });
            g.DrawImage(p, new Rectangle((int)Math.Round(area.X), (int)Math.Round(area.Y), p.Width, p.Height), 0, 0, p.Width, p.Height, GraphicsUnit.Pixel, look);
        }
        g.ResetClip();
        if (OnScreen.FirstOrDefault(o => o.Id == _selected) is not { } chosen) return;
        var frame = AreaOf(chosen);
        if (frame.IsEmpty) return;
        using var pen = new Pen(Color.FromArgb(255, 190, 60), 2) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(pen, frame.X, frame.Y, frame.Width, frame.Height);
        g.FillRectangle(Brushes.Orange, Corner(frame));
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
        if (hit?.Id != _selected) ItemClicked?.Invoke(hit?.Id);
        _dragged = _before = hit;
        _grab = e.Location;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragged == null || _before == null)
        {
            var chosen = OnScreen.FirstOrDefault(o => o.Id == _selected);
            Cursor = chosen != null && Corner(AreaOf(chosen)).Contains(e.Location) ? Cursors.SizeNWSE
                : OnScreen.Any(o => AreaOf(o).Contains(e.Location)) ? Cursors.SizeAll : Cursors.Default;
            return;
        }
        double dx = (e.X - _grab.X) / (double)Canvas.Width, dy = (e.Y - _grab.Y) / (double)Canvas.Height;
        if (Math.Abs(e.X - _grab.X) + Math.Abs(e.Y - _grab.Y) < 3 && _dragged == _before) return;
        if (_resizing)
        {
            double factor = Math.Clamp(1 + 2 * dx / Math.Max(0.02, AreaOf(_before).Width / Canvas.Width), 0.1, 10);
            _dragged = _before.Kind == OverlayKind.Text
                ? _before with { Size = Math.Clamp(_before.Size * factor, 0.015, 0.6), Width = Math.Clamp(_before.Width * Math.Max(1, factor), 0.05, 1) }
                : _before with { Width = Math.Clamp(_before.Width * factor, 0.02, 1.5) };
        }
        else
        {
            double x = _before.X + dx, y = _before.Y + dy;
            if (Math.Abs(x - 0.5) < 0.012) x = 0.5; // snaps to the middle
            if (Math.Abs(y - 0.5) < 0.012) y = 0.5;
            _dragged = _before with { X = Math.Clamp(x, 0, 1), Y = Math.Clamp(y, 0, 1) };
        }
        ItemChanged?.Invoke(_dragged, false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        var done = _dragged != _before ? _dragged : null;
        _dragged = _before = null;
        if (done != null) ItemChanged?.Invoke(done, true);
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

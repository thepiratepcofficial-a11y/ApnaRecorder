using System.Drawing.Drawing2D;

namespace ApnaRecorder;

/// <summary>
/// The playing bar under the picture: play button, time, and a bar with a large knob. Click or drag anywhere on it to go forward or back.
/// It always shows the whole video, also when the time line below is zoomed in.
/// </summary>
public sealed class ScrubBar : Control
{
    private double _length, _position;
    private double[] _cuts = Array.Empty<double>();
    private bool _playing, _dragging, _overBar, _overPlay;

    /// <summary>The user moves the knob. True = let go.</summary>
    public event Action<double, bool>? Moved;
    public event Action? PlayClicked;

    /// <summary>True while the mouse holds the knob.</summary>
    public bool IsDragging => _dragging;

    public ScrubBar()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        SetStyle(ControlStyles.Selectable, false); // the keyboard stays with the time line
        BackColor = EditorUi.Side;
        AccessibleName = "Position in the video";
    }

    private float Dpi => DeviceDpi / 96f;
    private int S(double v) => (int)Math.Round(v * Dpi);
    private Rectangle PlayArea => new(S(6), (Height - S(30)) / 2, S(34), S(30));
    private Rectangle Bar => new(S(126), Height / 2 - S(4), Math.Max(S(20), Width - S(126) - S(92)), S(8));
    private float X(double time) => Bar.X + (float)(_length <= 0 ? 0 : Math.Clamp(time / _length, 0, 1) * Bar.Width);
    private double Time(int x) => Math.Clamp((x - Bar.X) / (double)Bar.Width, 0, 1) * _length;

    /// <param name="cuts">Borders between the clips, shown as small marks.</param>
    public void SetVideo(double length, IEnumerable<double> cuts)
    {
        _length = length;
        _cuts = cuts.ToArray();
        Invalidate();
    }

    public void SetPosition(double time)
    {
        if (_position == time) return;
        _position = time;
        Invalidate();
    }

    public void SetPlaying(bool playing) { if (_playing == playing) return; _playing = playing; Invalidate(); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _length <= 0) return;
        if (e.X < Bar.X - S(70)) { PlayClicked?.Invoke(); return; }
        _dragging = true;
        Go(e.X, false);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_dragging) { Go(e.X, false); return; }
        bool play = PlayArea.Contains(e.Location), bar = !play && e.X >= Bar.X - S(10) && e.X <= Bar.Right + S(10);
        Cursor = _length > 0 && (play || bar) ? Cursors.Hand : Cursors.Default;
        if (play == _overPlay && bar == _overBar) return;
        (_overPlay, _overBar) = (play, bar);
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        Go(e.X, true);
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!_dragging || Capture) return; // taken away by another window
        _dragging = false;
        Moved?.Invoke(_position, true);
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _overBar = _overPlay = false; Invalidate(); }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (_length <= 0) return;
        SetPosition(Math.Clamp(_position + (e.Delta > 0 ? 1 : -1), 0, _length));
        Moved?.Invoke(_position, true);
    }

    private void Go(int x, bool done)
    {
        SetPosition(Time(x));
        Invalidate();
        Moved?.Invoke(_position, done);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool any = _length > 0;
        using (var back = new SolidBrush(_overPlay && any ? ControlPaint.Light(EditorUi.Accent, 0.3f) : any ? EditorUi.Accent : Color.FromArgb(60, 60, 70)))
        using (var shape = Round(PlayArea, S(6))) g.FillPath(back, shape);
        float cx = PlayArea.X + PlayArea.Width / 2f, cy = Height / 2f;
        if (_playing) { g.FillRectangle(Brushes.White, cx - S(6), cy - S(7), S(4), S(14)); g.FillRectangle(Brushes.White, cx + S(2), cy - S(7), S(4), S(14)); }
        else g.FillPolygon(Brushes.White, new[] { new PointF(cx - S(5), cy - S(8)), new PointF(cx + S(8), cy), new PointF(cx - S(5), cy + S(8)) });

        using var font = new Font("Consolas", 11, FontStyle.Bold);
        const TextFormatFlags middle = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine;
        TextRenderer.DrawText(g, EditorForm.Time(_position), font, new Rectangle(PlayArea.Right, 0, Bar.X - PlayArea.Right - S(12), Height), EditorUi.Text, middle | TextFormatFlags.Right);
        TextRenderer.DrawText(g, EditorForm.Time(_length), font, new Rectangle(Bar.Right + S(12), 0, Width - Bar.Right - S(14), Height), EditorUi.Dim, middle | TextFormatFlags.Left);

        using (var rest = new SolidBrush(Color.FromArgb(84, 84, 96)))
        using (var shape = Round(Bar, S(4))) g.FillPath(rest, shape);
        if (!any) return;
        float x = X(_position);
        if (x - Bar.X > 1)
            using (var played = new SolidBrush(Color.FromArgb(255, 70, 70)))
            using (var shape = Round(new RectangleF(Bar.X, Bar.Y, x - Bar.X, Bar.Height), S(4))) g.FillPath(played, shape);
        using (var mark = new Pen(Color.FromArgb(210, 255, 255, 255), S(1.5)))
            foreach (double cut in _cuts) g.DrawLine(mark, X(cut), Bar.Y - S(3), X(cut), Bar.Bottom + S(3));
        float r = S(_dragging || _overBar ? 10 : 8.5);
        g.FillEllipse(Brushes.White, x - r, cy - r, 2 * r, 2 * r);
        using var ring = new Pen(Color.FromArgb(255, 70, 70), S(2.5));
        g.DrawEllipse(ring, x - r, cy - r, 2 * r, 2 * r);
    }

    private static GraphicsPath Round(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

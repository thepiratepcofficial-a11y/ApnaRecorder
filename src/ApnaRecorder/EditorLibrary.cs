using System.Drawing.Drawing2D;

namespace ApnaRecorder;

public enum LibraryKind { Overlay, Transition, Template, Video, Picture, VideoOnTop, Music, Voice, Sound }

/// <summary>One thing in the library that can be clicked or dragged.</summary>
public sealed record LibraryItem(LibraryKind Kind, string Name, string Tip)
{
    public Overlay? Overlay { get; init; }
    public Transition Transition { get; init; }
    public EditorTemplates.Template? Template { get; init; }

    public void Paint(Graphics g, RectangleF area)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        switch (Kind)
        {
            case LibraryKind.Overlay when Overlay!.Kind == OverlayKind.Shape:
            {
                float side = Math.Min(area.Width, area.Height) * 0.82f;
                var item = Overlay with { Width = Overlay.Height > 0 || Overlay.Shape == ShapeKind.Arrow ? 0.8 : Overlay.Shape is ShapeKind.Pointer ? 0.36 : 0.52,
                    Height = Overlay.Height <= 0 ? 0 : Overlay.Shape switch { ShapeKind.Line => 0.1, ShapeKind.Box => 0.75, _ => 0.4 } };
                using var picture = EditorDraw.Render(item, new Size((int)(side * 1.5f), (int)side));
                if (picture != null) g.DrawImage(picture, new RectangleF(area.X + (area.Width - picture.Width) / 2, area.Y + (area.Height - picture.Height) / 2, picture.Width, picture.Height));
                break;
            }
            case LibraryKind.Overlay when Overlay!.Kind == OverlayKind.Blur:
                Scene(g, area, 0);
                var hidden = RectangleF.Inflate(area, -area.Width * 0.28f, -area.Height * 0.25f);
                for (int y = 0; y < 3; y++)
                    for (int x = 0; x < 5; x++)
                        using (var square = new SolidBrush(Color.FromArgb(120 + (x * 37 + y * 61) % 110, 130 + (x * 53 + y * 29) % 90, 150)))
                            g.FillRectangle(square, hidden.X + x * hidden.Width / 5, hidden.Y + y * hidden.Height / 3, hidden.Width / 5 + 1, hidden.Height / 3 + 1);
                break;
            case LibraryKind.Overlay:
                Scene(g, area, 0);
                Parts(g, area, new[] { Overlay! with { Motion = TextMotion.None } }, bigger: 1.7);
                break;
            case LibraryKind.Template:
                var frame = area;
                if (Template!.Shape == CanvasShape.Tall9x16) { float w = area.Height * 0.62f; frame = new RectangleF(area.X + (area.Width - w) / 2, area.Y, w, area.Height); }
                Scene(g, frame, 0);
                Parts(g, frame, Template.Build(0, 10), bigger: 1.25);
                break;
            case LibraryKind.Transition: PaintTransition(g, area, Transition); break;
            default: Symbol(g, area); break;
        }
    }

    private static void Parts(Graphics g, RectangleF area, IEnumerable<Overlay> parts, double bigger)
    {
        // Painted four times larger and then reduced: very small letters stay readable that way.
        var canvas = new Size((int)area.Width * 4, (int)area.Height * 4);
        var state = g.Save();
        g.SetClip(area);
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        foreach (var part in parts)
        {
            var item = part.Kind == OverlayKind.Text ? part with { Size = part.Size * bigger, Width = Math.Min(1, part.Width * bigger), Text = part.Text.Split('\n')[0] } : part;
            if (item.Kind == OverlayKind.Video) { Scene(g, new RectangleF(area.X + area.Width * 0.62f, area.Y + area.Height * 0.52f, area.Width * 0.34f, area.Height * 0.3f), 1); continue; }
            using var picture = EditorDraw.Render(item, canvas);
            if (picture == null) continue;
            var place = EditorDraw.Place(item, picture.Size, canvas, item.Start + item.Length / 2);
            if (item.Motion == TextMotion.Credits) place.Y = (canvas.Height - picture.Height) / 2f;
            g.DrawImage(picture, new RectangleF(area.X + place.X / 4, area.Y + place.Y / 4, picture.Width / 4f, picture.Height / 4f));
        }
        g.Restore(state);
    }

    private static void Scene(Graphics g, RectangleF area, int number)
    {
        var (top, bottom) = number == 0 ? (Color.FromArgb(70, 110, 160), Color.FromArgb(40, 60, 90)) : (Color.FromArgb(220, 140, 70), Color.FromArgb(150, 70, 60));
        using var back = new LinearGradientBrush(RectangleF.Inflate(area, 1, 1), top, bottom, 90f);
        g.FillRectangle(back, area);
    }

    /// <summary>Small picture of what a transition does: blue is the old video, orange the new one.</summary>
    public static void PaintTransition(Graphics g, RectangleF area, Transition kind)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Scene(g, area, 0);
        if (kind == Transition.None) return;
        var state = g.Save();
        g.SetClip(area);
        float w = area.Width, h = area.Height, x = area.X, y = area.Y;
        void Half(float opacity)
        {
            using var back = new SolidBrush(Color.FromArgb((int)(255 * opacity), 215, 130, 65));
            g.FillRectangle(back, area);
        }
        void Arrow(float cx, float cy, float dx, float dy)
        {
            using var pen = new Pen(Color.White, Math.Max(2, h * 0.07f)) { StartCap = LineCap.Round };
            float length = (float)Math.Sqrt(dx * dx + dy * dy), size = h * 0.15f, ux = dx / length * size, uy = dy / length * size;
            float tx = cx + dx * h * 0.26f, ty = cy + dy * h * 0.26f;
            g.DrawLine(pen, cx - dx * h * 0.24f, cy - dy * h * 0.24f, tx - ux, ty - uy);
            g.FillPolygon(Brushes.White, new[] { new PointF(tx, ty), new PointF(tx - ux * 1.5f - uy, ty - uy * 1.5f + ux), new PointF(tx - ux * 1.5f + uy, ty - uy * 1.5f - ux) });
        }
        switch (kind)
        {
            case Transition.FadeBlack or Transition.FadeWhite:
                Scene(g, new RectangleF(x + w / 2, y, w / 2, h), 1);
                var c = kind == Transition.FadeBlack ? Color.Black : Color.White;
                using (var left = new LinearGradientBrush(new RectangleF(x, y, w / 2 + 1, h), Color.FromArgb(0, c), c, 0f)) g.FillRectangle(left, x, y, w / 2, h);
                using (var right = new LinearGradientBrush(new RectangleF(x + w / 2 - 1, y, w / 2 + 2, h), c, Color.FromArgb(0, c), 0f)) g.FillRectangle(right, x + w / 2, y, w / 2, h);
                break;
            case Transition.Wipe: Scene(g, new RectangleF(x + w * 0.5f, y, w * 0.5f, h), 1); Arrow(x + w * 0.5f, y + h / 2, -1, 0); break;
            case Transition.WipeRight: Scene(g, new RectangleF(x, y, w * 0.5f, h), 1); Arrow(x + w * 0.5f, y + h / 2, 1, 0); break;
            case Transition.Slide or Transition.SlideRight or Transition.SlideUp:
                bool up = kind == Transition.SlideUp;
                Scene(g, up ? new RectangleF(x, y + h * 0.5f, w, h * 0.5f) : new RectangleF(kind == Transition.Slide ? x + w * 0.5f : x, y, w * 0.5f, h), 1);
                using (var border = new Pen(Color.White, 2)) if (up) g.DrawLine(border, x, y + h / 2, x + w, y + h / 2); else g.DrawLine(border, x + w / 2, y, x + w / 2, y + h);
                if (up) Arrow(x + w / 2, y + h * 0.5f, 0, -1); else Arrow(x + w * 0.5f, y + h / 2, kind == Transition.Slide ? -1 : 1, 0);
                break;
            case Transition.ZoomIn:
                Scene(g, RectangleF.Inflate(area, -w * 0.28f, -h * 0.28f), 1);
                Arrow(x + w * 0.15f, y + h * 0.18f, -0.5f, -0.5f); Arrow(x + w * 0.85f, y + h * 0.82f, 0.5f, 0.5f);
                break;
            case Transition.Circle:
                using (var orange = new SolidBrush(Color.FromArgb(215, 130, 65))) g.FillEllipse(orange, x + w / 2 - h * 0.36f, y + h * 0.14f, h * 0.72f, h * 0.72f);
                break;
            case Transition.Pixels:
                for (int i = 0; i < 40; i++)
                    if ((i * 7 + i / 8 * 3) % 3 != 0) using (var square = new SolidBrush(Color.FromArgb(120 + i * 53 % 110, 100 + i * 31 % 60, 80 + i * 17 % 90)))
                        g.FillRectangle(square, x + i % 8 * w / 8, y + i / 8 * h / 5, w / 8 + 1, h / 5 + 1);
                break;
            case Transition.Grain:
                using (var dot = new SolidBrush(Color.FromArgb(225, 140, 70)))
                {
                    var random = new Random(3); // always the same dots
                    for (int i = 0; i < 300; i++) g.FillRectangle(dot, x + (float)random.NextDouble() * w, y + (float)random.NextDouble() * h, 2, 2);
                }
                break;
            case Transition.Blur:
                for (int i = 0; i < 9; i++) using (var stripe = new SolidBrush(Color.FromArgb(150, 225, 140, 70))) g.FillRectangle(stripe, x + w * (i * 5 % 9) / 14f, y + h * i / 9, w * 0.55f, h / 9 - 1);
                break;
            default:
                Half(0.45f);
                using (var a = new SolidBrush(Color.FromArgb(150, 90, 140, 200))) g.FillEllipse(a, x + w * 0.18f, y + h * 0.2f, h * 0.6f, h * 0.6f);
                using (var b = new SolidBrush(Color.FromArgb(170, 240, 160, 80))) g.FillEllipse(b, x + w * 0.82f - h * 0.6f, y + h * 0.2f, h * 0.6f, h * 0.6f);
                break;
        }
        g.Restore(state);
    }

    private void Symbol(Graphics g, RectangleF area)
    {
        using var pen = new Pen(Color.White, Math.Max(2, area.Height * 0.055f)) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        float h = area.Height * 0.66f, w = h * 1.35f, x = area.X + (area.Width - w) / 2, y = area.Y + (area.Height - h) / 2;
        using var light = new SolidBrush(Color.FromArgb(90, 150, 220));
        using var warm = new SolidBrush(Color.FromArgb(230, 150, 70));
        switch (Kind)
        {
            case LibraryKind.Video:
                g.DrawRectangle(pen, x, y, w, h);
                g.FillPolygon(warm, new[] { new PointF(x + w * 0.38f, y + h * 0.24f), new PointF(x + w * 0.38f, y + h * 0.76f), new PointF(x + w * 0.7f, y + h * 0.5f) });
                break;
            case LibraryKind.VideoOnTop:
                g.DrawRectangle(pen, x, y, w, h);
                g.FillRectangle(warm, x + w * 0.52f, y + h * 0.5f, w * 0.38f, h * 0.38f);
                break;
            case LibraryKind.Picture:
                g.DrawRectangle(pen, x, y, w, h);
                g.FillPolygon(light, new[] { new PointF(x + w * 0.08f, y + h * 0.9f), new PointF(x + w * 0.4f, y + h * 0.35f), new PointF(x + w * 0.62f, y + h * 0.68f), new PointF(x + w * 0.74f, y + h * 0.52f), new PointF(x + w * 0.93f, y + h * 0.9f) });
                g.FillEllipse(warm, x + w * 0.66f, y + h * 0.12f, h * 0.24f, h * 0.24f);
                break;
            case LibraryKind.Music:
                float r = h * 0.26f, c = area.X + area.Width / 2;
                g.FillEllipse(warm, c - h * 0.42f, y + h - r, r * 1.2f, r);
                g.FillEllipse(warm, c + h * 0.12f, y + h * 0.88f - r, r * 1.2f, r);
                g.DrawLines(pen, new[] { new PointF(c - h * 0.42f + r * 1.15f, y + h - r / 2), new PointF(c - h * 0.42f + r * 1.15f, y + h * 0.12f), new PointF(c + h * 0.12f + r * 1.15f, y), new PointF(c + h * 0.12f + r * 1.15f, y + h * 0.88f - r / 2) });
                break;
            case LibraryKind.Sound: // sound wave
                for (int i = 0; i < 9; i++)
                {
                    float high = h * new[] { 0.2f, 0.5f, 0.9f, 0.6f, 1f, 0.45f, 0.75f, 0.35f, 0.15f }[i], at = area.X + area.Width / 2 + (i - 4) * h * 0.16f;
                    using var bar = new Pen(i % 2 == 0 ? Color.FromArgb(230, 150, 70) : Color.White, h * 0.08f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLine(bar, at, y + h / 2 - high / 2, at, y + h / 2 + high / 2);
                }
                break;
            case LibraryKind.Voice:
                float m = area.X + area.Width / 2;
                using (var capsule = new Pen(Color.FromArgb(230, 90, 80), h * 0.3f) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(capsule, m, y + h * 0.17f, m, y + h * 0.42f);
                g.DrawArc(pen, m - h * 0.3f, y + h * 0.12f, h * 0.6f, h * 0.62f, 20, 140);
                g.DrawLine(pen, m, y + h * 0.75f, m, y + h * 0.95f);
                g.DrawLine(pen, m - h * 0.18f, y + h * 0.95f, m + h * 0.18f, y + h * 0.95f);
                break;
        }
    }
}

/// <summary>A library item as a tile with picture and name. Click = use it, drag = put it somewhere.</summary>
public sealed class LibraryTile : Control
{
    private Point? _down;
    private bool _dragging, _inside;
    private Bitmap? _icon; // painted once; letters and shapes are too slow to paint at every mouse move

    public LibraryItem Item { get; }
    public bool Chosen { get => _chosen; set { if (_chosen == value) return; _chosen = value; Invalidate(); } }
    private bool _chosen;
    public event Action<LibraryItem>? Used;
    /// <summary>Position on the screen; the last call has true.</summary>
    public event Action<LibraryItem, Point, bool>? Dragged;
    public event Action? Cancelled;

    public LibraryTile(LibraryItem item, ToolTip tips)
    {
        Item = item;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(92, 74);
        Margin = new Padding(2);
        Cursor = Cursors.Hand;
        AccessibleName = item.Name;
        tips.SetToolTip(this, item.Tip);
    }

    private int S(double v) => (int)Math.Round(v * DeviceDpi / 96.0);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? EditorUi.Side);
        Ui.Box(g, ClientRectangle, S(6), _dragging ? EditorUi.Accent : _inside ? EditorUi.Field : EditorUi.Card, Color.Transparent);
        var area = new Rectangle(S(5), S(5), Width - 2 * S(5), Height - S(26));
        if (_icon == null || _icon.Size != area.Size)
        {
            _icon?.Dispose();
            _icon = new Bitmap(Math.Max(1, area.Width), Math.Max(1, area.Height));
            using var paint = Graphics.FromImage(_icon);
            try { Item.Paint(paint, new RectangleF(0, 0, area.Width, area.Height)); } catch { /* the name is enough */ }
        }
        g.DrawImage(_icon, area);
        TextRenderer.DrawText(g, Item.Name, Font, new Rectangle(0, Height - S(21), Width, S(20)), EditorUi.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        if (_chosen) using (var pen = new Pen(EditorUi.Chosen, S(3))) g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
    }

    protected override void OnMouseEnter(EventArgs e) { _inside = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _inside = false; Invalidate(); base.OnMouseLeave(e); }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button == MouseButtons.Left) { _down = e.Location; Capture = true; }
        else CancelDrag();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_down is not { } start || Dragged == null) return;
        if (!_dragging && Math.Abs(e.X - start.X) + Math.Abs(e.Y - start.Y) < S(6)) return;
        if (!_dragging) { _dragging = true; Invalidate(); }
        Dragged(Item, PointToScreen(e.Location), false);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        bool click = _down != null && !_dragging && ClientRectangle.Contains(e.Location), drop = _dragging;
        End();
        if (drop) Dragged?.Invoke(Item, PointToScreen(e.Location), true);
        else if (click) Used?.Invoke(Item);
    }

    private void End() { _down = null; _dragging = false; Cursor = Cursors.Hand; Invalidate(); }

    public bool CancelDrag()
    {
        bool was = _dragging;
        End();
        if (was) Cancelled?.Invoke();
        return was;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (_dragging && !Capture) CancelDrag(); // another window came in front
    }

    protected override void Dispose(bool disposing) { if (disposing) _icon?.Dispose(); base.Dispose(disposing); }
}

/// <summary>Left side of the editor: everything that can be put into the video, with pictures.</summary>
public sealed class LibraryPanel : Panel
{
    private readonly ToolTip _tips;
    private readonly Label _title = new() { AutoSize = false, ForeColor = EditorUi.Text, Font = new Font("Segoe UI", 12, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };
    private readonly Label _hint = new() { AutoSize = false, ForeColor = EditorUi.Dim, Font = new Font("Segoe UI", 8.5f) };
    private readonly Panel _rail = new() { BackColor = EditorUi.Back };
    private readonly List<(FlatButton Button, FlowLayoutPanel Page, string Hint)> _pages = new();

    public event Action<LibraryItem>? Used;
    public event Action<LibraryItem, Point, bool>? Dragged;
    public event Action? Cancelled;

    public LibraryPanel(ToolTip tips)
    {
        _tips = tips;
        BackColor = EditorUi.Side;
        Controls.Add(_rail);
        Controls.Add(_title);
        Controls.Add(_hint);
        const string place = "Click: at the red line. Drag: onto the picture or the time line.";
        AddPage("Add", "plus", place, new LibraryItem[]
        {
            new(LibraryKind.Video, "Video", "Another video. You choose where: at the red line, at the beginning or at the end. Or drag it between two clips."),
            new(LibraryKind.VideoOnTop, "Video on top", "A small second video above the first (picture in picture)"),
            new(LibraryKind.Picture, "Picture / logo", "PNG or JPG, for example your logo"),
            new(LibraryKind.Overlay, "Blur area", "Hides a part of the picture: password, face, phone number") { Overlay = EditorTemplates.BlurredArea }
        });
        AddPage("Text", "text", place, EditorTemplates.Texts().Select(t => new LibraryItem(LibraryKind.Overlay, t.Name, t.Tip) { Overlay = t.Item }));
        AddPage("Stickers", "star", place, new[]
        {
            ShapeKind.Arrow, ShapeKind.Pointer, ShapeKind.Box, ShapeKind.Circle, ShapeKind.Highlight, ShapeKind.Line, ShapeKind.Bar, ShapeKind.Bubble, ShapeKind.Check,
            ShapeKind.Cross, ShapeKind.Question, ShapeKind.Warning, ShapeKind.Star, ShapeKind.Heart, ShapeKind.Bell, ShapeKind.Play
        }.Select(s => new LibraryItem(LibraryKind.Overlay, EditorTemplates.NameOf(s), $"{EditorTemplates.NameOf(s)}: colour and size can be changed on the right") { Overlay = EditorTemplates.Sticker(s) }));
        AddPage("Transitions", "trans", "Click: goes between the two clips nearest to the red line. Only one clip: it is cut at the red line.", Transitions.Skip(1));
        AddPage("Templates", "tmpl", "One click adds several parts together. Then select a part and change its text on the right.",
            EditorTemplates.All.Select(t => new LibraryItem(LibraryKind.Template, t.Name, t.Tip) { Template = t }));
        AddPage("Sound", "music", "Click: at the red line. Music lies under the whole video.", new LibraryItem[]
        {
            new(LibraryKind.Music, "Music", "Background music; it gets quieter while somebody speaks"),
            new(LibraryKind.Sound, "Audio file", "Any sound (MP3, WAV, M4A) at the place you choose. To exchange the sound of a video: select the clip, then Sound > Replace audio."),
            new(LibraryKind.Voice, "Voiceover", "Plays the video and records your voice")
        });
        Open(0);
    }

    public static readonly LibraryItem[] Transitions = new (Transition, string, string)[]
    {
        (Transition.None, "None", "Hard cut"), (Transition.Dissolve, "Crossfade", "One picture melts into the next"),
        (Transition.FadeBlack, "Fade black", "Through black"), (Transition.FadeWhite, "Fade white", "Through white"),
        (Transition.Wipe, "Wipe left", "The new picture uncovers from the right"), (Transition.WipeRight, "Wipe right", "The new picture uncovers from the left"),
        (Transition.Slide, "Slide left", "The new picture pushes the old one to the left"), (Transition.SlideRight, "Slide right", "The new picture pushes the old one to the right"),
        (Transition.SlideUp, "Slide up", "The new picture pushes the old one up"), (Transition.ZoomIn, "Zoom", "Into the old picture, then the new one appears"),
        (Transition.Circle, "Circle", "The new picture opens as a circle"), (Transition.Blur, "Blur", "Quick blur from one to the next"),
        (Transition.Pixels, "Pixels", "Through large squares"), (Transition.Grain, "Dissolve", "Dot by dot")
    }.Select(t => new LibraryItem(LibraryKind.Transition, t.Item2, t.Item3) { Transition = t.Item1 }).ToArray();

    private void AddPage(string name, string icon, string hint, IEnumerable<LibraryItem> items)
    {
        var page = new FlowLayoutPanel { AutoScroll = true, Visible = false, BackColor = EditorUi.Side };
        Ui.ScrollBars(page, dark: true);
        foreach (var item in items)
        {
            var tile = new LibraryTile(item, _tips) { Font = new Font("Segoe UI", 8.5f) };
            tile.Used += i => Used?.Invoke(i);
            tile.Dragged += (i, p, done) => Dragged?.Invoke(i, p, done);
            tile.Cancelled += () => Cancelled?.Invoke();
            page.Controls.Add(tile);
        }
        int number = _pages.Count;
        var b = new FlatButton { Text = name, Icon = icon, Look = ButtonLook.Rail, Font = new Font("Segoe UI", 8.25f) };
        b.Click += (_, _) => Open(number);
        _tips.SetToolTip(b, name);
        _rail.Controls.Add(b);
        _pages.Add((b, page, hint));
        Controls.Add(page);
    }

    /// <summary>Icons on the left, beside them the tiles in as many columns as there is room for.</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_pages.Count < 6) return;
        bool small = Width < this.Dpi(210);
        int rail = this.Dpi(small ? 70 : 74), edge = this.Dpi(small ? 6 : 12), room = Width - rail - 2 * edge, y = this.Dpi(6);
        _rail.SetBounds(0, 0, rail, Height);
        int high = Math.Clamp((Height - 2 * y) / _pages.Count, this.Dpi(36), this.Dpi(56));
        foreach (var page in _pages) { page.Button.SetBounds(this.Dpi(3), y, rail - this.Dpi(6), high - this.Dpi(2)); y += high; }
        _title.SetBounds(rail + edge, this.Dpi(8), room, this.Dpi(28));
        int hint = TextRenderer.MeasureText(_hint.Text, _hint.Font, new Size(room, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + this.Dpi(2), top = this.Dpi(40) + hint + this.Dpi(6);
        _hint.SetBounds(rail + edge, this.Dpi(38), room, hint);
        int gap = this.Dpi(3), tiles = Width - rail - edge, bar = SystemInformation.VerticalScrollBarWidth, columns = Math.Max(1, (tiles - bar) / this.Dpi(78)), tile = (tiles - bar) / columns - 2 * gap;
        foreach (var page in _pages)
        {
            page.Page.SetBounds(rail + edge - gap, top, tiles, Math.Max(10, Height - top));
            foreach (Control t in page.Page.Controls) { t.Margin = new Padding(gap); var size = new Size(tile, Math.Min(this.Dpi(84), tile * 56 / 100 + this.Dpi(26))); if (t.Size != size) t.Size = size; }
        }
    }

    public void Open(int number)
    {
        for (int i = 0; i < _pages.Count; i++)
        {
            _pages[i].Page.Visible = i == number;
            _pages[i].Button.Chosen = i == number;
        }
        _title.Text = _pages[number].Button.Text;
        _hint.Text = _pages[number].Hint;
        PerformLayout();
    }

    public const int TransitionPage = 3;
    public static string NameOf(Transition kind) => Transitions.First(t => t.Transition == kind).Name;

    /// <summary>Gold frame around the transition of the selected place. Null = none is selected.</summary>
    public void MarkTransition(Transition? kind)
    {
        foreach (LibraryTile t in _pages[TransitionPage].Page.Controls) t.Chosen = kind != null && t.Item.Transition == kind;
    }

    /// <summary>Esc: stop dragging. False when nothing was being dragged.</summary>
    public bool CancelDrag()
    {
        foreach (var page in _pages) foreach (LibraryTile t in page.Page.Controls) if (t.CancelDrag()) return true;
        return false;
    }
}

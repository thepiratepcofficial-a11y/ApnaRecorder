using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>The colours of the main window, light or dark, and everything its parts have in common.</summary>
public static class Ui
{
    public static bool Dark { get; private set; }
    /// <summary>The colours changed: every window paints itself again.</summary>
    public static event Action? Changed;

    public static void UseDark(bool dark) { if (Dark == dark) return; Dark = dark; Changed?.Invoke(); }

    private static Color Pick(int light, int dark) => Color.FromArgb(255, Color.FromArgb(Dark ? dark : light));

    public static Color Back => Pick(0xF2F4F6, 0x1B1E24);
    public static Color Card => Pick(0xFFFFFF, 0x252932);
    public static Color Ink => Pick(0x171A20, 0xF1F3F5);
    public static Color Soft => Pick(0x555C69, 0xB1B8C4);
    public static Color Edge => Pick(0xD9DDE3, 0x3A404C);
    public static Color Field => Pick(0xFFFFFF, 0x1F232B);
    public static Color FieldEdge => Pick(0x8A919E, 0x7C8594);
    public static Color On => Pick(0x0B6B58, 0x4CC3A5);
    public static Color OnInk => Pick(0xFFFFFF, 0x10241E);
    public static Color Tint => Pick(0xE3F1ED, 0x23403A);
    public static Color Bar => Pick(0xFFFFFF, 0x20242C);
    public static readonly Color Side = Color.FromArgb(0x17, 0x1A, 0x20), SideHover = Color.FromArgb(0x25, 0x2A, 0x33), SideOn = Color.FromArgb(0x31, 0x38, 0x45),
        SideInk = Color.FromArgb(0xC5, 0xCB, 0xD6), SideSoft = Color.FromArgb(0xA9, 0xB1, 0xBF), Record = Color.FromArgb(0xC9, 0x28, 0x2C), Dot = Color.FromArgb(0xE5, 0x38, 0x3B),
        Editor = Color.FromArgb(0xF2, 0xC1, 0x4E), EditorInk = Color.FromArgb(0x24, 0x1A, 0x02);

    public static Color Mix(Color a, Color b, double part) =>
        Color.FromArgb((int)(a.R + (b.R - a.R) * part), (int)(a.G + (b.G - a.G) * part), (int)(a.B + (b.B - a.B) * part));

    public static void AddRound(GraphicsPath path, RectangleF r, float radius)
    {
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
    }

    /// <summary>A filled box with round corners and a thin edge.</summary>
    public static void Box(Graphics g, Rectangle area, float radius, Color fill, Color edge, float line = 1)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = new GraphicsPath();
        AddRound(path, new RectangleF(area.X + line / 2, area.Y + line / 2, area.Width - line, area.Height - line), radius);
        using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        if (edge.A > 0 && edge != fill) using (var pen = new Pen(edge, line)) g.DrawPath(pen, path);
    }

    public const TextFormatFlags OneLine = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

    /// <summary>A larger or smaller font, which also follows when Windows changes the size of the first one.</summary>
    public static Font Sized(Font font, float factor, FontStyle style = FontStyle.Regular) => new(font.FontFamily, font.Size * factor, style, font.Unit);

    public static int Dpi(this Control c, double pixels) => (int)Math.Round(pixels * c.DeviceDpi / 96.0);

    /// <summary>
    /// Width of a text in one line. Never with <see cref="OneLine"/>: asked with "..." Windows first shortens the text to the offered room and
    /// then gives the width of what is left, so in v0.8.0 the buttons were only as wide as "Te...".
    /// </summary>
    public static int Wide(string text, Font font, TextFormatFlags more = 0) => text.Length == 0 ? 0
        : TextRenderer.MeasureText(text, font, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | more).Width;

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] private static extern int SetWindowTheme(IntPtr window, string? name, string? ids);

    /// <summary>Scroll bars in dark or light.</summary>
    public static void ScrollBars(Control c, bool dark)
    {
        void Use() { try { _ = SetWindowTheme(c.Handle, dark ? "DarkMode_Explorer" : "Explorer", null); } catch { /* an older Windows */ } }
        if (c.IsHandleCreated) Use(); else c.HandleCreated += (_, _) => Use();
    }

    /// <summary>The title bar of Windows in the same colours. Windows 10 version 2004 and newer.</summary>
    public static void TitleBar(Form form, bool dark)
    {
        try { int on = dark ? 1 : 0; _ = DwmSetWindowAttribute(form.Handle, 20, ref on, 4); } catch { /* an older Windows */ }
    }
}

public enum ButtonLook { Normal, Main, Record, Nav, Editor, Dark, DarkPlain, DarkGo, Rail }

/// <summary>Button with round corners and an icon of the app.</summary>
public class FlatButton : Button
{
    private bool _over, _down, _chosen;
    private string _icon = "";
    public ButtonLook Look { get; init; }
    public string Icon { get => _icon; set { _icon = value; Invalidate(); } }
    /// <summary>Only the icon; the text is shown when the mouse rests on it.</summary>
    public bool Short { get => _short; set { if (_short == value) return; _short = value; Invalidate(); } }
    private bool _short;
    /// <summary>For the menu on the left: this page is open.</summary>
    public bool Chosen { get => _chosen; set { if (_chosen == value) return; _chosen = value; Invalidate(); } }
    /// <summary>A colour the user chose, shown as a small field.</summary>
    /// <summary>Another colour for the whole button.</summary>
    public Color? Fill { get => _fill; set { _fill = value; Invalidate(); } }
    private Color? _fill;
    public Color? Sample { get => _sample; set { _sample = value; Invalidate(); } }
    private Color? _sample;
    public float Points { get; init; } = 10;

    public FlatButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = _down = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnMouseDown(MouseEventArgs e) { _down = true; Invalidate(); base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    /// <summary>Width that the icon and the whole text need.</summary>
    public int Wanted()
    {
        if (Short) return this.Dpi(38);
        int text = Ui.Wide(Text, Font);
        return text + (_icon.Length > 0 ? this.Dpi(26) : 0) + (_sample != null ? this.Dpi(24) : 0) + this.Dpi(26);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Back);
        bool on = Enabled;
        (Color fill, Color edge, Color ink) = Look switch
        {
            ButtonLook.Main => (Ui.On, Ui.On, Ui.OnInk),
            ButtonLook.Record => (Ui.Record, Ui.Record, Color.White),
            ButtonLook.Editor => (Ui.Editor, Ui.Editor, Ui.EditorInk),
            ButtonLook.Nav or ButtonLook.Rail => (_chosen ? Ui.SideOn : Ui.Side, Color.Transparent, _chosen || _over ? Color.White : Ui.SideInk),
            ButtonLook.Dark => (EditorUi.Field, Color.Transparent, EditorUi.Text),
            ButtonLook.DarkPlain => (Parent?.BackColor ?? EditorUi.Side, Color.Transparent, EditorUi.Text),
            ButtonLook.DarkGo => (EditorUi.Go, Color.Transparent, EditorUi.GoInk),
            _ => (Ui.Card, Ui.FieldEdge, Ui.Ink)
        };
        if (_fill is { } own) (fill, edge, ink) = (own, Color.Transparent, own.GetBrightness() > 0.5f ? EditorUi.GoInk : Color.White);
        if (!on && Look == ButtonLook.Record) (fill, edge, ink) = (Ui.Edge, Ui.Edge, Ui.Soft);
        else if (!on) (fill, edge, ink) = (Ui.Mix(fill, Parent?.BackColor ?? Ui.Back, 0.5), edge.A == 0 ? edge : Ui.Mix(edge, Parent?.BackColor ?? Ui.Back, 0.6), Ui.Mix(ink, fill, 0.55));
        else if (_over && !_chosen)
        {
            if (Look is ButtonLook.Nav or ButtonLook.Rail) fill = Ui.SideHover;
            else if (Look == ButtonLook.Normal) edge = Ui.Ink;
            else fill = Ui.Mix(fill, Color.White, Look is ButtonLook.Dark or ButtonLook.DarkPlain ? 0.1 : 0.14);
        }
        if (on && _down) fill = Ui.Mix(fill, Color.Black, 0.12);
        Ui.Box(g, ClientRectangle, this.Dpi(Look is ButtonLook.Record or ButtonLook.Editor ? 8 : 6), fill, edge);
        var inside = ClientRectangle;
        int size = this.Dpi(Look == ButtonLook.Editor ? 22 : Look is ButtonLook.Nav or ButtonLook.Rail or ButtonLook.Record ? 20 : 18);
        if (Look == ButtonLook.Rail) // icon above the text
        {
            bool named = Height >= this.Dpi(48);
            Icons.Draw(g, _icon, new RectangleF((Width - size) / 2f, named ? this.Dpi(8) : (Height - size) / 2f, size, size), ink);
            if (named) TextRenderer.DrawText(g, Text, Font, new Rectangle(0, this.Dpi(31), Width, Height - this.Dpi(33)), ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.NoPrefix);
        }
        else
        {
            bool left = Look is ButtonLook.Nav or ButtonLook.Editor;
            string text = Short ? "" : Text;
            int width = Ui.Wide(text, Font), gap = this.Dpi(left ? 12 : 7), all = width;
            int sample = _sample != null ? this.Dpi(16) : 0;
            if (_icon.Length > 0) all += size + (width > 0 ? gap : 0);
            if (sample > 0) all += sample + gap;
            int x = left ? this.Dpi(14) : Math.Max(this.Dpi(4), (Width - all) / 2);
            if (_icon.Length > 0) { Icons.Draw(g, _icon, new RectangleF(x, (Height - size) / 2f, size, size), ink); x += size + gap; }
            if (_sample is { } colour) { Ui.Box(g, new Rectangle(x, (Height - sample) / 2, sample, sample), 3, colour, Ui.FieldEdge); x += sample + gap; }
            if (text.Length > 0) TextRenderer.DrawText(g, text, Font, new Rectangle(x, 0, Math.Max(1, Width - x - this.Dpi(2)), Height), ink, Ui.OneLine);
        }
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Color.FromArgb(0x2F, 0x7D, 0xD1), 2)) g.DrawRectangle(pen, 2, 2, inside.Width - 5, inside.Height - 5);
    }
}

/// <summary>A switch with its text on the left and a smaller line of explanation below.</summary>
public sealed class Toggle : CheckBox
{
    private bool _over;
    public string Hint { get; init; } = "";
    /// <summary>In the colours of the editor.</summary>
    public bool InEditor { get; init; }

    public Toggle()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        AutoSize = false;
        UseMnemonic = false;
        Cursor = Cursors.Hand;
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var back = Parent?.BackColor ?? Ui.Card;
        g.Clear(back);
        int w = this.Dpi(44), h = this.Dpi(24), x = Width - w - 1, y = (Height - h) / 2, text = Math.Max(1, x - this.Dpi(12));
        Color normal = InEditor ? EditorUi.Text : Ui.Ink, lit = InEditor ? EditorUi.Accent : Ui.On, empty = InEditor ? EditorUi.Back : Ui.Field, line = InEditor ? EditorUi.Dim : Ui.FieldEdge, off = InEditor ? EditorUi.Field : Ui.Edge;
        var ink = Enabled ? normal : Ui.Mix(normal, back, 0.5);
        if (Hint.Length == 0) TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, text, Height), ink, Ui.OneLine | TextFormatFlags.NoPadding);
        else
        {
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, text, Height / 2 + this.Dpi(2)), ink, TextFormatFlags.SingleLine | TextFormatFlags.Bottom | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
            using var small = Ui.Sized(Font, 0.9f);
            TextRenderer.DrawText(g, Hint, small, new Rectangle(0, Height / 2 + this.Dpi(2), text, Height / 2), Enabled ? Ui.Soft : Ui.Mix(Ui.Soft, back, 0.5), TextFormatFlags.SingleLine | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        var track = !Enabled ? off : Checked ? lit : empty;
        Ui.Box(g, new Rectangle(x, y, w, h), h / 2f, track, !Enabled ? off : Checked ? lit : _over ? normal : line);
        float d = h - this.Dpi(8);
        using var knob = new SolidBrush(!Enabled ? back : Checked ? InEditor ? EditorUi.GoInk : Ui.OnInk : line);
        g.FillEllipse(knob, Checked ? x + w - d - this.Dpi(4) : x + this.Dpi(4), y + this.Dpi(4), d, d);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Color.FromArgb(0x2F, 0x7D, 0xD1), 2)) g.DrawRectangle(pen, x - 3, y - 3, w + 5, h + 5);
    }
}

/// <summary>A list to choose from, in the colours of the app.</summary>
public sealed class FlatCombo : ComboBox
{
    /// <summary>In the colours of the editor, and a little lower.</summary>
    public bool InEditor { get; init; }
    private Color Ink => InEditor ? EditorUi.Text : Ui.Ink;
    private Color Fill => InEditor ? EditorUi.Back : Ui.Field;
    private Color Line => InEditor ? Color.FromArgb(0x6B, 0x74, 0x83) : Ui.FieldEdge;

    public FlatCombo()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        DrawMode = DrawMode.OwnerDrawFixed;
        FlatStyle = FlatStyle.Flat;
        IntegralHeight = false;
        MaxDropDownItems = 14;
        Cursor = Cursors.Hand;
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        bool closed = (e.State & DrawItemState.ComboBoxEdit) != 0, over = !closed && (e.State & DrawItemState.Selected) != 0;
        if (closed) { Invalidate(); return; } // the closed list is painted in one piece, see PaintAll
        using (var back = new SolidBrush(over ? InEditor ? EditorUi.Field : Ui.Tint : Fill)) e.Graphics.FillRectangle(back, e.Bounds);
        if (e.Index < 0) return;
        var ink = Enabled ? Ink : Ui.Mix(Ink, Fill, 0.5);
        TextRenderer.DrawText(e.Graphics, Items[e.Index]?.ToString(), Font, Rectangle.Inflate(e.Bounds, -this.Dpi(4), 0), ink, Ui.OneLine);
    }

    protected override void WndProc(ref Message m)
    {
        // All of it at once. Before, Windows painted its own edge and arrow first and ours came on top, which flickered at every step.
        if (m.Msg == 0x0014) { m.Result = (IntPtr)1; return; } // WM_ERASEBKGND
        if (m.Msg != 0x000F) { base.WndProc(ref m); return; } // WM_PAINT
        var ps = new byte[72];
        var dc = BeginPaint(Handle, ps);
        try
        {
            if (Width < 2 || Height < 2) return;
            using var target = Graphics.FromHdc(dc);
            using var buffer = BufferedGraphicsManager.Current.Allocate(target, ClientRectangle);
            PaintAll(buffer.Graphics);
            buffer.Render();
        }
        finally { EndPaint(Handle, ps); }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, [System.Runtime.InteropServices.Out] byte[] info);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, byte[] info);

    /// <summary>The closed list with the chosen entry, its edge and the arrow.</summary>
    public void PaintAll(Graphics g)
    {
        using (var back = new SolidBrush(Fill)) g.FillRectangle(back, ClientRectangle);
        int arrow = this.Dpi(28);
        if (SelectedIndex >= 0)
            TextRenderer.DrawText(g, Items[SelectedIndex]?.ToString(), Font, Rectangle.Inflate(new Rectangle(3, 3, Math.Max(1, Width - arrow - 3), Height - 6), -this.Dpi(4), 0),
                Enabled ? Ink : Ui.Mix(Ink, Fill, 0.5), Ui.OneLine);
        using (var edge = new Pen(Line)) g.DrawRectangle(edge, 0, 0, Width - 1, Height - 1);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float x = Width - arrow / 2f - this.Dpi(2), y = Height / 2f, s = this.Dpi(4);
        using var pen = new Pen(Enabled ? Ink : Line, this.Dpi(2)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLines(pen, new[] { new PointF(x - s, y - s / 2), new PointF(x, y + s / 2), new PointF(x + s, y - s / 2) });
    }

    /// <summary>Turning the wheel moves the page and must not change a setting by accident.</summary>
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (DroppedDown || e is not HandledMouseEventArgs handled) { base.OnMouseWheel(e); return; }
        handled.Handled = true;
        for (Control? c = Parent; c != null; c = c.Parent) {
            if (c is PagePanel page) { page.Wheel(e.Delta); return; }
            if (c is EditorPanel panel) { panel.Wheel(e.Delta); return; }
        }
    }

    protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Fit(); }
    protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Fit(); }
    private void Fit() { int wanted = this.Dpi(InEditor ? 24 : 30); if (ItemHeight != wanted) ItemHeight = wanted; }
}

/// <summary>A value by pulling a knob.</summary>
public sealed class FlatSlider : Control
{
    private int _value = 100;
    public int Minimum { get; init; }
    public int Maximum { get; init; } = 150;
    public int Value { get => _value; set { value = Math.Clamp(value, Minimum, Maximum); if (_value == value) return; _value = value; Invalidate(); ValueChanged?.Invoke(this, EventArgs.Empty); } }
    public event EventHandler? ValueChanged;

    public FlatSlider()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
    }

    private void Follow(int x) { int r = this.Dpi(8); Value = Minimum + (int)Math.Round((x - r) / (double)Math.Max(1, Width - 2 * r) * (Maximum - Minimum)); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); if (e.Button == MouseButtons.Left) Follow(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) Follow(e.X); }
    protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
    protected override bool IsInputKey(Keys key) => key is Keys.Left or Keys.Right || base.IsInputKey(key);
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.KeyCode is Keys.Left or Keys.Right) Value += e.KeyCode == Keys.Left ? -5 : 5;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int r = this.Dpi(8);
        float y = Height / 2f, width = Width - 2 * r, x = r + width * (_value - Minimum) / Math.Max(1, Maximum - Minimum);
        var on = Enabled ? Ui.On : Ui.FieldEdge;
        using (var track = new Pen(Ui.Edge, this.Dpi(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) g.DrawLine(track, r, y, r + width, y);
        using (var used = new Pen(on, this.Dpi(5)) { StartCap = LineCap.Round, EndCap = LineCap.Round }) if (x > r + 1) g.DrawLine(used, r, y, x, y);
        using (var knob = new SolidBrush(on)) g.FillEllipse(knob, x - r, y - r, r * 2, r * 2);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Color.FromArgb(0x2F, 0x7D, 0xD1), 2)) g.DrawEllipse(pen, x - r - 2, y - r - 2, r * 2 + 4, r * 2 + 4);
    }
}

/// <summary>One of several large choices next to each other. Works like the old list: choosing one sets its number there.</summary>
public sealed class PickCard : Control
{
    private readonly ComboBox _list;
    private readonly int _number;
    private readonly string _icon, _hint;
    private bool _over;

    public PickCard(ComboBox list, int number, string icon, string text, string hint)
    {
        (_list, _number, _icon, _hint, Text) = (list, number, icon, hint, text);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.RadioButton;
        list.SelectedIndexChanged += (_, _) => Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _over = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _over = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); Focus(); _list.SelectedIndex = _number; }
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.KeyCode is Keys.Space or Keys.Enter) _list.SelectedIndex = _number; }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Back);
        bool on = _list.SelectedIndex == _number;
        Ui.Box(g, ClientRectangle, this.Dpi(8), on ? Ui.Tint : Ui.Card, on ? Ui.On : _over ? Ui.FieldEdge : Ui.Edge, on ? 2 : 1);
        int x = this.Dpi(14), s = this.Dpi(24);
        Icons.Draw(g, _icon, new RectangleF(x, this.Dpi(12), s, s), on ? Ui.On : Ui.Ink);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(x, this.Dpi(40), Width - 2 * x, this.Dpi(24)), Ui.Ink, Ui.OneLine | TextFormatFlags.NoPadding);
        using var small = Ui.Sized(Font, 0.9f);
        TextRenderer.DrawText(g, _hint, small, new Rectangle(x, this.Dpi(63), Width - 2 * x, this.Dpi(20)), Ui.Soft, Ui.OneLine | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues)
            using (var pen = new Pen(Color.FromArgb(0x2F, 0x7D, 0xD1), 2)) g.DrawRectangle(pen, 4, 4, Width - 9, Height - 9);
    }
}

/// <summary>
/// A white field with a heading. It puts its rows below each other and is as high as they need. In a row the parts share the width; a part that is
/// hidden leaves no gap.
/// </summary>
public class CardPanel : Panel
{
    private sealed record Part(Control Control, string Label, double Share, int Height);
    private readonly List<Part[]> _rows = new();
    private readonly string _title;
    private readonly bool _plain;
    public bool Plain => _plain;

    public CardPanel(string title, bool plain = false)
    {
        (_title, _plain) = (title, plain);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    /// <summary>A part with a small text above it.</summary>
    /// <param name="share">Its part of the width, 0 = only what it needs.</param>
    public static (Control, string, double) Named(string label, Control c, double share = 1) => (c, label, share);

    public CardPanel Row(params (Control Control, string Label, double Share)[] parts)
    {
        _rows.Add(parts.Select(p => new Part(p.Control, p.Label, p.Share, p.Control switch
        {
            Toggle t => t.Hint.Length > 0 ? 42 : 30,
            PickCard => 94,
            FlatSlider or LevelBar => 30,
            Label => 0,
            FlatButton or ComboBox or TextBox => 36,
            _ => p.Control.Height
        })).ToArray());
        foreach (var p in parts) Controls.Add(p.Control);
        return this;
    }

    public CardPanel Row(params Control[] parts) => Row(parts.Select(c => (c, "", c is FlatButton ? 0.0 : 1.0)).ToArray());

    /// <summary>Puts everything in its place for this width and says how high the field is.</summary>
    public int Arrange(int width)
    {
        int edge = this.Dpi(_plain ? 0 : 18), gap = this.Dpi(14), y = this.Dpi(_plain ? 0 : 16);
        if (_title.Length > 0) y += this.Dpi(32);
        int room = width - 2 * edge;
        _labels.Clear();
        foreach (var row in _rows)
        {
            var seen = row.Where(p => !_hidden.Contains(p.Control)).ToArray();
            if (seen.Length == 0) continue;
            int between = this.Dpi(row[0].Control is PickCard ? 12 : 14), free = room - between * (seen.Length - 1);
            int Natural(Part p) => p.Control is FlatButton b ? b.Wanted() : p.Control.Width;
            free -= seen.Where(p => p.Share <= 0).Sum(Natural);
            // Too narrow: what shares a row goes below each other.
            if (seen.Length > 1 && free < seen.Count(p => p.Share > 0) * this.Dpi(84)) { foreach (var p in seen) Place(new[] { p }, room); continue; }
            Place(seen, free);

            void Place(Part[] parts, int width)
            {
                int label = parts.Any(p => p.Label.Length > 0) ? this.Dpi(22) : 0, x = edge, high = 0;
                double shares = parts.Sum(p => p.Share);
                foreach (var p in parts)
                {
                    int w = p.Share > 0 ? (int)(width * p.Share / shares) : Math.Min(Natural(p), room);
                    int h = p.Control is Label l ? TextRenderer.MeasureText(l.Text.Length == 0 ? " " : l.Text, l.Font, new Size(w, 2000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height + this.Dpi(2) : this.Dpi(p.Height);
                    if (p.Control is WebcamSketch) h = w * 9 / 16;
                    if (p.Control is VideoList list) h = list.FullHeight;
                    p.Control.SetBounds(x, y + label + (p.Control is TextBox or ComboBox ? Math.Max(0, (h - p.Control.Height) / 2) : 0), w, h);
                    high = Math.Max(high, h);
                    x += w + between;
                }
                foreach (var p in parts) if (p.Label.Length > 0) _labels.Add((p.Control, p.Label));
                y += label + high + gap;
            }
        }
        Invalidate();
        return y - gap + this.Dpi(_plain ? 0 : 18);
    }

    /// <summary>Parts that do not belong to the present choice. (Visible is also false for everything on a page that is not open.)</summary>
    private readonly HashSet<Control> _hidden = new();
    private readonly List<(Control Of, string Text)> _labels = new();

    public void Show(Control c, bool show) { c.Visible = show; if (show) _hidden.Remove(c); else _hidden.Add(c); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Back);
        if (!_plain) Ui.Box(g, ClientRectangle, this.Dpi(8), BackColor, Ui.Edge);
        if (_title.Length > 0)
            using (var bold = Ui.Sized(Font, 1.1f, FontStyle.Bold))
                TextRenderer.DrawText(g, _title, bold, new Point(this.Dpi(_plain ? 0 : 18), this.Dpi(_plain ? 0 : 14)), Ui.Ink, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        using var small = Ui.Sized(Font, 0.95f);
        foreach (var (of, text) in _labels)
            TextRenderer.DrawText(g, text, small, new Rectangle(of.Left, of.Top - this.Dpi(22), of.Width, this.Dpi(20)), Ui.Soft, Ui.OneLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>
/// One page of the main window: a heading and cards, in one or two columns, whatever the window has room for. It scrolls by itself, and only up and
/// down: the scrolling of Windows Forms also moved pages to the left, below the menu.
/// </summary>
public sealed class PagePanel : Panel
{
    private sealed class Sheet : Panel
    {
        public Sheet() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        protected override void OnPaint(PaintEventArgs e) => ((PagePanel)Parent!).PaintHead(e.Graphics);
    }

    private readonly string _title, _text;
    private readonly List<CardPanel[]> _rows = new();
    private readonly Sheet _sheet = new();
    private bool _busy, _hasBar;
    private int _top, _high, _grip = -1; // scrolled so far, height of everything, where the bar was taken

    public IEnumerable<CardPanel> Cards => _rows.SelectMany(r => r);

    public PagePanel(string title, string text)
    {
        (_title, _text) = (title, text);
        Dock = DockStyle.Fill;
        Visible = false;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Controls.Add(_moving);
        Controls.Add(_sheet);
        _glide.Tick += (_, _) => Glide();
    }

    public PagePanel Add(params CardPanel[] cards)
    {
        _rows.Add(cards);
        _sheet.Controls.AddRange(cards);
        // With the Tab key the chosen part comes into view.
        foreach (var card in cards) foreach (Control c in card.Controls) c.Enter += (_, _) => { if (MouseButtons == MouseButtons.None) Reveal(c); };
        return this;
    }

    protected override void OnLayout(LayoutEventArgs e) { base.OnLayout(e); if (e.AffectedControl != _moving) Arrange(); }
    protected override void OnVisibleChanged(EventArgs e) { base.OnVisibleChanged(e); if (Visible) Arrange(); }

    private int Most => Math.Max(0, _high - Height);

    // ------------------------------------------------------------- scrolling
    //
    // While the page moves, a picture of it is shown and not the page. Every button and list is a window of its own, and Windows puts them on the
    // screen one after the other; however fast that was, on a slow PC they were seen moving one by one. A picture moves as one piece.
    // When it stands still, the real page is put behind it at the same place, painted, and the picture goes away.

    private sealed class Moving : Control
    {
        public Moving()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            SetStyle(ControlStyles.Selectable, false);
            Visible = false;
        }
        protected override void OnPaint(PaintEventArgs e) => ((PagePanel)Parent!).PaintMoving(e.Graphics);
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); ((PagePanel)Parent!).Settle(); }
    }

    private readonly Moving _moving = new();
    private readonly System.Windows.Forms.Timer _glide = new() { Interval = 10 };
    private readonly Dictionary<Control, Bitmap> _pictures = new(); // the heading (key: the sheet) and the cards that were seen so far
    private double _from;
    private int _goal;
    private long _sinceMove, _stillSince;
    private const double GlideMs = 55;

    /// <summary>Where the page is going to.</summary>
    public int Target => _moving.Visible ? _goal : _top;

    private void GlideTo(int top)
    {
        top = Math.Clamp(top, 0, Most);
        if (top == Target) return;
        if (!_moving.Visible)
        {
            try
            {
                _shown = _top;
                _moving.SetBounds(0, 0, _sheet.Width, Height);
                foreach (var (c, _) in InSight(_top)) Picture(c); // before anything changes on the screen
                _moving.Visible = true;
                _moving.BringToFront();
            }
            catch (Exception ex) { Diary.Add("Scrolling without a picture: " + ex.Message); Forget(); ScrollTo(top); return; }
        }
        (_from, _goal, _sinceMove, _stillSince) = (_shown, top, System.Diagnostics.Stopwatch.GetTimestamp(), 0);
        _glide.Start();
    }

    private double _shown; // the place of the picture now

    private void Glide()
    {
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(_sinceMove).TotalMilliseconds;
        double next = _goal + (_from - _goal) * Math.Exp(-ms / GlideMs); // from the clock, so a late step is not a slow one
        if (Math.Abs(next - _goal) < 0.7) next = _goal;
        if ((int)Math.Round(next) != (int)Math.Round(_shown))
        {
            _shown = next;
            _moving.Invalidate();
            _moving.Update();
            InvalidateBar();
            Update();
        }
        _shown = next;
        if (next != _goal) return;
        if (_stillSince == 0) { _stillSince = Environment.TickCount64; return; }
        if (Environment.TickCount64 - _stillSince > 140 && _grip < 0) Settle(); // not between two steps of the wheel
    }

    /// <summary>Puts the real page where its picture is.</summary>
    private void Settle()
    {
        if (!_moving.Visible) return;
        _glide.Stop();
        _shown = _goal;
        _moving.Invalidate();
        _moving.Update();
        ScrollTo(_goal);
        _moving.Visible = false;
        if (IsHandleCreated) RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x80 | 0x100);
        Forget();
    }

    private void Forget()
    {
        _glide.Stop();
        _moving.Visible = false;
        foreach (var picture in _pictures.Values) picture.Dispose();
        _pictures.Clear();
        foreach (var row in _rowPictures.Values) row.Dispose();
        _rowPictures.Clear();
    }

    /// <summary>The heading and the cards that can be seen when the page is moved up by so much.</summary>
    private IEnumerable<(Control Control, Rectangle Place)> InSight(int top)
    {
        var all = Cards.Select(c => ((Control)c, c.Bounds)).Prepend((_sheet, new Rectangle(0, 0, _sheet.Width, this.Dpi(84))));
        return all.Where(p => p.Item2.Bottom > top && p.Item2.Top < top + Height).Select(p => (p.Item1, new Rectangle(p.Item2.X, p.Item2.Y - top, p.Item2.Width, p.Item2.Height)));
    }

    private void PaintMoving(Graphics g)
    {
        g.Clear(BackColor);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        foreach (var (c, place) in InSight((int)Math.Round(_shown)))
        {
            g.DrawImageUnscaled(Picture(c), place.Location);
            // A long list is added row by row, or the first step would have to wait for all of them.
            foreach (var list in c.Controls.OfType<VideoList>().Where(l => c != _sheet && l.Visible))
                for (int i = 0; i < list.Items.Count; i++)
                {
                    int y = place.Y + list.Top + i * list.ItemHeight;
                    if (y + list.ItemHeight > 0 && y < Height) g.DrawImageUnscaled(Row(list, i), place.X + list.Left, y);
                }
        }
    }

    // Without transparency: text is painted by GDI, which leaves holes in a picture that has it, and then the letters look fatter.
    private const System.Drawing.Imaging.PixelFormat Solid = System.Drawing.Imaging.PixelFormat.Format32bppRgb;

    private readonly Dictionary<int, Bitmap> _rowPictures = new();
    private Bitmap Row(VideoList list, int i)
    {
        if (_rowPictures.TryGetValue(i, out var known)) return known;
        var row = _rowPictures[i] = new Bitmap(Math.Max(1, list.ClientSize.Width), list.ItemHeight, Solid);
        using var g = Graphics.FromImage(row);
        AsOnScreen(g, row.Size, inside => list.PaintRow(inside, i));
        return row;
    }

    private Bitmap Picture(Control c)
    {
        if (_pictures.TryGetValue(c, out var known)) return known;
        var picture = new Bitmap(Math.Max(1, c.Width), Math.Max(1, c == _sheet ? this.Dpi(84) : c.Height), Solid);
        _pictures[c] = picture;
        using var g = Graphics.FromImage(picture);
        if (c == _sheet) { AsOnScreen(g, picture.Size, PaintHead); return picture; }
        PaintControl(c, g, picture.Size);
        foreach (Control part in c.Controls) Add(part);
        return picture;

        void Add(Control part)
        {
            if (!part.Visible || part.Width < 1 || part.Height < 1 || part is VideoList) return;
            using var own = new Bitmap(part.Width, part.Height, Solid);
            if (part is TextBox) part.DrawToBitmap(own, new Rectangle(Point.Empty, own.Size)); // painted by Windows
            else using (var inside = Graphics.FromImage(own)) PaintControl(part, inside, own.Size);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImageUnscaled(own, part.Location);
        }
    }

    private void PaintControl(Control c, Graphics g, Size size) => AsOnScreen(g, size, inside =>
    {
        inside.Clear(c.BackColor.A == 255 ? c.BackColor : BackColor);
        if (c is FlatCombo combo) { combo.PaintAll(inside); return; }
        using var e = new PaintEventArgs(inside, new Rectangle(Point.Empty, size));
        InvokePaintBackground(c, e);
        InvokePaint(c, e);
    });

    /// <summary>Paints by way of a buffer that is like the one of every control, so each point is the same as on the screen.</summary>
    private void AsOnScreen(Graphics g, Size size, Action<Graphics> paint)
    {
        using var screen = Graphics.FromHwnd(Handle);
        using var buffer = BufferedGraphicsManager.Current.Allocate(screen, new Rectangle(Point.Empty, size));
        paint(buffer.Graphics);
        buffer.Render(g);
    }

    private void InvalidateBar() => Invalidate(new Rectangle(Width - this.Dpi(14), 0, this.Dpi(14), Height));

    protected override void Dispose(bool disposing)
    {
        if (disposing) { Forget(); _glide.Dispose(); }
        base.Dispose(disposing);
    }

    private void ScrollTo(int top)
    {
        top = Math.Clamp(top, 0, Most);
        if (top == _top && _sheet.Top == -top) return;
        _top = top;
        _busy = true; // only the sheet moves; putting everything in its place again at every step made the page dance
        try { _sheet.Location = new Point(0, -top); } finally { _busy = false; }
        InvalidateBar();
        // Everything that came into view is painted now and at once, not one control after the other.
        if (IsHandleCreated) RedrawWindow(Handle, IntPtr.Zero, IntPtr.Zero, 0x80 | 0x100); // ALLCHILDREN | UPDATENOW
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool RedrawWindow(IntPtr window, IntPtr part, IntPtr region, uint how);

    private void Reveal(Control c)
    {
        Settle();
        int y = _sheet.PointToClient(c.PointToScreen(Point.Empty)).Y, room = this.Dpi(28);
        if (y - room < _top) ScrollTo(y - room);
        else if (y + c.Height + room > _top + Height) ScrollTo(y + c.Height + room - Height);
    }

    protected override void OnMouseWheel(MouseEventArgs e) { base.OnMouseWheel(e); Wheel(e.Delta); }

    /// <summary>The wheel was turned here, or over a part that does not use it.</summary>
    public void Wheel(int delta)
    {
        // A touchpad sends many tiny steps; what is less than a pixel counts for the next one.
        int way = _rest + delta * this.Dpi(90);
        _rest = way % 120;
        GlideTo(Target - way / 120);
    }

    private int _rest;

    public void Arrange()
    {
        if (_busy || Width < 50 || Height < 10) return;
        Settle(); // the picture would be an old one
        _busy = true;
        try
        {
            // The bar needs a strip on the right, which makes the cards narrower and perhaps higher.
            int bar = this.Dpi(14);
            // Begins with what was right the last time, so nothing is moved there and back.
            _high = Place(_hasBar ? Width - bar : Width);
            if (_high > Height != _hasBar) { _hasBar = !_hasBar; _high = Place(_hasBar ? Width - bar : Width); }
            _sheet.SetBounds(0, -(_top = Math.Clamp(_top, 0, Most)), _hasBar ? Width - bar : Width, Math.Max(_high, Height));
        }
        finally { _busy = false; }
        Invalidate();
    }

    private int Place(int room)
    {
        int edge = this.Dpi(24), gap = this.Dpi(16), width = Math.Min(room, this.Dpi(1500)) - 2 * edge, y = this.Dpi(84);
        foreach (var row in _rows)
        {
            // A column needs about 340 pixels.
            int columns = Math.Clamp(width / this.Dpi(340), 1, row.Length), x = edge, high = 0, n = 0;
            int each = (width - gap * (columns - 1)) / columns;
            foreach (var card in row)
            {
                int h = card.Arrange(each);
                card.SetBounds(x, y, each, h);
                high = Math.Max(high, h);
                x += each + gap;
                if (++n % columns == 0 || n == row.Length) { y += high + gap; x = edge; high = 0; }
            }
        }
        return y + this.Dpi(4);
    }

    private Rectangle Bar
    {
        get
        {
            if (Most == 0) return Rectangle.Empty;
            int w = this.Dpi(8), h = Math.Max(this.Dpi(36), (int)((long)Height * Height / _high));
            return new Rectangle(Width - w - this.Dpi(3), (int)((long)(Height - h) * (_moving.Visible ? (int)Math.Round(_shown) : _top) / Most), w, h);
        }
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (Most == 0 || e.X < Width - this.Dpi(14)) return;
        if (e.Y < Bar.Top || e.Y > Bar.Bottom) GlideTo(Target + (e.Y < Bar.Top ? -1 : 1) * Height * 9 / 10);
        else _grip = e.Y - Bar.Top;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_grip >= 0 && Height > Bar.Height) GlideTo((int)((long)(e.Y - _grip) * Most / (Height - Bar.Height)));
    }

    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _grip = -1; }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(BackColor);
        if (Most > 0) Ui.Box(e.Graphics, Bar, this.Dpi(4), Ui.FieldEdge, Color.Transparent);
    }

    private void PaintHead(Graphics g)
    {
        g.Clear(BackColor);
        using var big = Ui.Sized(Font, 1.8f, FontStyle.Bold);
        int x = this.Dpi(24), y = this.Dpi(16);
        TextRenderer.DrawText(g, _title, big, new Point(x, y), Ui.Ink, TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(g, _text, Font, new Rectangle(x, y + this.Dpi(36), _sheet.Width - 2 * x, this.Dpi(24)), Ui.Soft, Ui.OneLine | TextFormatFlags.NoPadding);
    }
}

/// <summary>Shows how loud it is right now, so the user sees the voice arriving.</summary>
public sealed class LevelBar : Control
{
    private double _shown, _peak;
    private long _peakAt;

    public LevelBar() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    /// <param name="peak">0 to 1 as in the sound file. Shown like the ear hears it: 50 dB below full is the left end.</param>
    public void Show(float peak)
    {
        double now = peak <= 0.00001 ? 0 : Math.Clamp((20 * Math.Log10(peak) + 50) / 50, 0, 1);
        double shown = Math.Max(now, _shown - 0.06); // up at once, down softly
        long time = Environment.TickCount64;
        if (shown >= _peak || time - _peakAt > 1200) (_peak, _peakAt) = (shown, time);
        if (Math.Abs(shown - _shown) < 0.002 && shown != 0 || shown == 0 && _shown == 0 && _peak == 0) { _shown = shown; return; }
        _shown = shown;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Card);
        int gap = this.Dpi(3), w = this.Dpi(7), high = this.Dpi(16), y = (Height - high) / 2, count = Math.Max(1, (Width + gap) / (w + gap));
        for (int i = 0; i < count; i++)
        {
            double at = (i + 0.5) / count;
            var on = at > 0.93 ? Ui.Dot : at > 0.8 ? Ui.Editor : Ui.On; // red: too loud, the voice would crack
            bool lit = at <= _shown, mark = !lit && _peak > 0.02 && i == (int)(_peak * count);
            using var fill = new SolidBrush(lit || mark ? on : Ui.Edge);
            g.FillRectangle(fill, i * (w + gap), y, w, high);
        }
    }
}

/// <summary>Shows how the webcam will look in the video: shape, size, border and background, without switching the camera on.</summary>
public sealed class WebcamSketch : Control
{
    public CameraLook Look { get => _look; set { _look = value; Invalidate(); } }
    private CameraLook _look = CameraLook.Original;
    public bool Medium { get => _medium; set { _medium = value; Invalidate(); } }
    private bool _medium;

    public WebcamSketch() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? Ui.Card);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float w = Width, h = Height;
        Ui.Box(g, ClientRectangle, this.Dpi(6), Color.FromArgb(0x22, 0x31, 0x3F), Color.Transparent);
        void Bar(float x, float y, float bw, float bh, int colour) { using var b = new SolidBrush(Color.FromArgb(255, Color.FromArgb(colour))); g.FillRectangle(b, w * x, h * y, w * bw, h * bh); }
        Bar(.07f, .10f, .62f, .68f, 0xF5F7F9);
        Bar(.11f, .18f, .30f, .07f, 0x3A556E);
        for (int i = 0; i < 4; i++) Bar(.11f, .32f + i * .09f, i == 3 ? .26f : .52f - i % 2 * .04f, .035f, 0xC3CCD5);
        // A little larger than in the video, so it can be seen in this small picture.
        float cw = w * (_medium ? .27f : .2f), ch = cw * 9 / 16;
        if (_look.IsEqualSided) cw = ch = cw * .75f;
        var box = new RectangleF(w * .97f - cw, h * .95f - ch, cw, ch);
        using var shape = new GraphicsPath();
        if (_look.Shape is OverlayMask.Circle or OverlayMask.Oval) shape.AddEllipse(box);
        else Ui.AddRound(shape, box, _look.Shape == OverlayMask.Rounded ? Math.Min(cw, ch) * .14f : 0);
        var before = g.Save();
        g.SetClip(shape);
        using (var wall = new SolidBrush(_look.Background switch { CameraBackground.Colour => _look.Colour, CameraBackground.Blur => Color.FromArgb(0xA9, 0xB7, 0xBF), _ => Color.FromArgb(0xD8, 0xCD, 0xBB) })) g.FillRectangle(wall, box);
        float s = ch / 100, cx = box.X + cw / 2, top = box.Y;
        void Oval(float x, float y, float rw, float rh, int colour) { using var b = new SolidBrush(Color.FromArgb(255, Color.FromArgb(colour))); g.FillEllipse(b, cx + (x - rw) * s, top + (y - rh) * s, rw * 2 * s, rh * 2 * s); }
        Oval(0, 104, 38, 36, 0x2F5D8C);
        Oval(0, 66, 9, 14, 0xB98561);
        Oval(0, 36, 19, 20, 0x2A211C);
        Oval(0, 46, 16.5f, 20, 0xCB9670);
        g.Restore(before);
        if (_look.Border > 0) using (var pen = new Pen(_look.BorderColour, this.Dpi(_look.Border == 1 ? 2 : 5)) { Alignment = PenAlignment.Inset }) g.DrawPath(pen, shape);
    }
}

/// <summary>The recordings with their two most used buttons. It is still the old list, so a row can be chosen and double-clicked.</summary>
public sealed class VideoList : ListBox
{
    public event Action? PlayClicked, EditClicked;

    /// <summary>It is as high as all its rows, and the page scrolls. Two things that scroll in one another moved against each other.</summary>
    public int FullHeight => Math.Max(1, Items.Count) * this.Dpi(56) + 2;

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
        for (Control? c = Parent; c != null; c = c.Parent) if (c is PagePanel page) { page.Wheel(e.Delta); return; }
    }

    /// <summary>One row, for the moving picture of the page.</summary>
    public void PaintRow(Graphics g, int i) =>
        OnDrawItem(new DrawItemEventArgs(g, Font, new Rectangle(0, 0, ClientSize.Width, ItemHeight), i, i == SelectedIndex ? DrawItemState.Selected : DrawItemState.None));

    private (int Row, int Button) _over = (-1, -1);

    public VideoList()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        DoubleBuffered = true;
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); ItemHeight = this.Dpi(56); }

    private Rectangle ButtonAt(Rectangle row, int button)
    {
        int w = this.Dpi(84), h = this.Dpi(34);
        return new Rectangle(row.Right - (2 - button) * (w + this.Dpi(8)), row.Y + (row.Height - h) / 2, w, h);
    }

    private (int, int) At(Point p)
    {
        int row = IndexFromPoint(p);
        if (row < 0 || row >= Items.Count) return (-1, -1);
        var area = GetItemRectangle(row);
        return (row, ButtonAt(area, 0).Contains(p) ? 0 : ButtonAt(area, 1).Contains(p) ? 1 : -1);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var now = At(e.Location);
        if (now == _over) return;
        foreach (int row in new[] { _over.Row, now.Item1 }) if (row >= 0 && row < Items.Count) Invalidate(GetItemRectangle(row));
        _over = now;
        Cursor = now.Item2 >= 0 ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _over = (-1, -1); Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);
        var (row, button) = At(e.Location);
        if (button < 0) return;
        SelectedIndex = row;
        if (button == 0) PlayClicked?.Invoke(); else EditClicked?.Invoke();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        var g = e.Graphics;
        var r = e.Bounds;
        bool chosen = (e.State & DrawItemState.Selected) != 0;
        var back = chosen ? Ui.Tint : Ui.Card;
        using (var fill = new SolidBrush(back)) g.FillRectangle(fill, r);
        using (var line = new Pen(Ui.Edge)) g.DrawLine(line, r.X, r.Bottom - 1, r.Right, r.Bottom - 1);
        var thumb = new Rectangle(r.X + this.Dpi(8), r.Y + (r.Height - this.Dpi(36)) / 2, this.Dpi(60), this.Dpi(36));
        Ui.Box(g, thumb, 4, Color.FromArgb(0x22, 0x31, 0x3F), Color.Transparent);
        int s = this.Dpi(22);
        Icons.Draw(g, "videos", new RectangleF(thumb.X + (thumb.Width - s) / 2f, thumb.Y + (thumb.Height - s) / 2f, s, s), Color.White);
        var text = (Items[e.Index]?.ToString() ?? "").Split("   (");
        int x = thumb.Right + this.Dpi(14), width = ButtonAt(r, 0).X - x - this.Dpi(10);
        TextRenderer.DrawText(g, text[0], Font, new Rectangle(x, r.Y + this.Dpi(7), width, this.Dpi(22)), Ui.Ink, Ui.OneLine | TextFormatFlags.NoPadding);
        using var small = Ui.Sized(Font, 0.9f);
        if (text.Length > 1) TextRenderer.DrawText(g, text[1].TrimEnd(')'), small, new Rectangle(x, r.Y + this.Dpi(29), width, this.Dpi(18)), Ui.Soft, Ui.OneLine | TextFormatFlags.NoPadding);
        for (int b = 0; b < 2; b++)
        {
            var area = ButtonAt(r, b);
            bool over = _over == (e.Index, b);
            Ui.Box(g, area, this.Dpi(6), Ui.Card, over ? Ui.Ink : Ui.FieldEdge);
            int i = this.Dpi(16);
            Icons.Draw(g, b == 0 ? "play" : "edit", new RectangleF(area.X + this.Dpi(12), area.Y + (area.Height - i) / 2f, i, i), Ui.Ink);
            TextRenderer.DrawText(g, b == 0 ? "Play" : "Edit", Font, new Rectangle(area.X + this.Dpi(33), area.Y, area.Width - this.Dpi(33), area.Height), Ui.Ink, Ui.OneLine | TextFormatFlags.NoPadding);
        }
    }

    protected override void OnPaintBackground(PaintEventArgs e) { using var back = new SolidBrush(Ui.Card); e.Graphics.FillRectangle(back, ClientRectangle); }
}

using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Base of the side panel and the drawing palette.
///
/// One click, always: normal buttons only fire when the mouse is released and focus did not
/// change in between, and other windows of the app could change it. Here there are no
/// button controls and there is no focus. The panel paints its buttons itself and
/// acts at the moment the mouse button goes down.
///
/// Always on screen: all sizes are written for 100 % scaling and multiplied by the scaling
/// of the monitor the panel is on. If the screen is too small the whole panel shrinks.
/// </summary>
public abstract class FloatingPanel : Form
{
    protected sealed class PanelButton
    {
        public RectangleF Bounds;
        public required Action Click;
        /// <summary>Paints the inside; gets the area of the button.</summary>
        public required Action<Graphics, RectangleF> Draw;
        public Func<Color> Back = () => Normal;
        public Func<Color?> Border = () => null;
        public Func<bool> Shown = () => true;
    }

    protected static readonly Color Panel = Color.FromArgb(28, 28, 32), Normal = Color.FromArgb(52, 52, 58),
        Active = Color.FromArgb(20, 120, 215), Green = Color.FromArgb(22, 140, 70), Orange = Color.FromArgb(200, 120, 0),
        Danger = Color.FromArgb(190, 32, 32);

    private const int Margin100 = 8; // distance to the screen edge at 100 %

    protected readonly List<PanelButton> Buttons = new();
    private readonly System.Windows.Forms.Timer _flash = new() { Interval = 130 };
    private PanelButton? _hover, _pressed;
    private float _scale = 1;
    protected bool MouseInside { get; private set; }
    private bool _dragging, _movedByUser;
    private Point _grab;

    /// <summary>Size at 100 % scaling.</summary>
    protected abstract SizeF DesignSize { get; }

    /// <summary>Where the panel belongs inside the free area of the screen.</summary>
    protected abstract Point Home(Rectangle area, Size size, int margin);

    /// <summary>Paints everything except the buttons.</summary>
    protected virtual void DrawBackground(Graphics g) { }

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    /// <summary>The user wants to see side panel, drawing tools, live webcam window and countdown in the video too.</summary>
    public static bool InVideo { get; private set; }

    /// <summary>False for short messages and for the webcam window: they are never in a video. (The webcam itself is, once.)</summary>
    protected virtual bool MayBeSeen => true;

    /// <summary>Works at once, also in a running recording.</summary>
    public static void ShowInVideo(bool show)
    {
        InVideo = show;
        Apply(show);
    }

    private static void Apply(bool seen)
    {
        foreach (var panel in Application.OpenForms.OfType<FloatingPanel>().Where(p => p.MayBeSeen && p.IsHandleCreated))
            SetWindowDisplayAffinity(panel.Handle, seen ? 0u : 0x11); // only what is recorded changes; on the screen they stay
        Countdown.Current?.SetSeen(seen);
    }

    /// <summary>
    /// A picture of the screen with or without our panels, whatever is chosen for the video. If they are in the video but not
    /// wanted here, they are left out for the tenth of a second the picture takes, in a running video too.
    /// </summary>
    public static void WhileHidden(Action takePicture)
    {
        if (!InVideo) { takePicture(); return; }
        Apply(false);
        try
        {
            Thread.Sleep(70); // until Windows has painted the screen without them
            takePicture();
        }
        finally { Apply(true); }
    }

    [DllImport("user32.dll")] private static extern bool GetWindowDisplayAffinity(IntPtr window, out uint affinity);

    /// <summary>Windows before version 2004 cannot leave a single window out of a recording.</summary>
    protected bool IsLeftOut => GetWindowDisplayAffinity(Handle, out uint now) && now == 0x11;

    // ------------------------------------------------------------- always in front

    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int how);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Edges edges);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int length);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [StructLayout(LayoutKind.Sequential)] private struct Edges { public int Left, Top, Right, Bottom; }

    private static readonly HashSet<IntPtr> Stronger = new(); // windows that stay above us, like the start menu: no use in fighting them

    /// <summary>
    /// Side panel, drawing tools and webcam window stay in front of every program for the whole recording. Called about once a second: a program
    /// that puts itself in front of everything, or "Show desktop", would otherwise hide them for good.
    /// </summary>
    public static void KeepInFront()
    {
        // From the back to the front: the drawing area must not cover the buttons.
        var ours = Application.OpenForms.Cast<Form>().Where(f => f is FloatingPanel or DrawOverlay && f.Visible && f.IsHandleCreated && !f.IsDisposed)
            .OrderBy(f => f is DrawOverlay ? 0 : f is CameraWindow ? 1 : 2).ToList();
        if (ours.Count == 0) return;
        bool lost = false;
        foreach (var form in ours)
        {
            if (IsIconic(form.Handle)) { ShowWindow(form.Handle, 4); lost = true; } // SHOWNOACTIVATE
            if ((GetWindowLong(form.Handle, -20) & 0x8) == 0 || Above(form) != IntPtr.Zero) lost = true;
        }
        if (!lost) return;
        foreach (var form in ours) SetWindowPos(form.Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // NOSIZE | NOMOVE | NOACTIVATE
        foreach (var form in ours) if (Above(form) is var still && still != IntPtr.Zero && Control.FromHandle(still) == null) Stronger.Add(still);
    }

    /// <summary>A window that covers this one and should not.</summary>
    private static IntPtr Above(Form form)
    {
        GetWindowRect(form.Handle, out var own);
        int steps = 0;
        for (var w = GetWindow(form.Handle, 3); w != IntPtr.Zero && steps++ < 500; w = GetWindow(w, 3)) // the next one towards the front
        {
            if (!IsWindowVisible(w) || Stronger.Contains(w) || !GetWindowRect(w, out var r)) continue;
            if (r.Left >= own.Right || r.Right <= own.Left || r.Top >= own.Bottom || r.Bottom <= own.Top) continue;
            GetWindowThreadProcessId(w, out uint process);
            // Our own windows are in the order the user put them, only the drawing area must not be above the buttons.
            if (process == Environment.ProcessId) { if (form is not DrawOverlay && Control.FromHandle(w) is DrawOverlay) return w; continue; }
            try { if (DwmGetWindowAttribute(w, 14, out int cloaked, 4) == 0 && cloaked != 0) continue; } catch { /* no DWM */ } // not really visible
            var name = new System.Text.StringBuilder(64);
            GetClassName(w, name, 64);
            if (name.ToString() is "#32768" or "tooltips_class32") continue; // an open menu or a hint goes away by itself
            return w;
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    protected FloatingPanel()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        ShowInTaskbar = false;
        BackColor = Panel;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        SetStyle(ControlStyles.Selectable | ControlStyles.StandardDoubleClick, false);
        _flash.Tick += (_, _) => { _flash.Stop(); _pressed = null; Invalidate(); };
    }

    // WS_EX_TOPMOST is set here and not with the TopMost property: Windows Forms gives every
    // TopMost form the keyboard focus when it is shown.
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80 | 0x8; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TOPMOST
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, InVideo && MayBeSeen ? 0u : 0x11); // the user sees it in any case
        int round = 2;
        try { DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int)); } catch { /* Windows 10 has square corners */ }
    }

    // -------------------------------------------------------------- place and size

    /// <summary>Puts the panel at its home place on this screen, in the right size.</summary>
    public void PlaceOn(Screen screen)
    {
        _movedByUser = false;
        Fit(screen);
    }

    /// <summary>The user put the panel somewhere else.</summary>
    public event Action<Point>? MovedByUser;

    public void MoveTo(Point place)
    {
        _movedByUser = true;
        Location = place;
        Fit(Screen.FromPoint(new Point(place.X + Width / 2, place.Y + Height / 2)));
    }

    /// <summary>Place and size on this screen.</summary>
    /// <param name="wanted">Where the user dragged it to.</param>
    protected virtual (Rectangle Bounds, float Scale) Lay(Screen screen, Point? wanted) => Layout100(screen.WorkingArea, ScaleOf(screen), DesignSize, wanted, Home);

    protected float ScaleNow => _scale;

    private void Fit(Screen screen)
    {
        var (bounds, scale) = Lay(screen, _movedByUser ? Location : null);
        _scale = scale;
        Bounds = bounds;
        Invalidate();
    }

    /// <summary>Pure calculation, so every resolution and scaling can be tested.</summary>
    public static (Rectangle Bounds, float Scale) Layout100(Rectangle area, float monitorScale, SizeF design, Point? wanted,
        Func<Rectangle, Size, int, Point> home)
    {
        int margin = (int)Math.Ceiling(Margin100 * monitorScale);
        float scale = Math.Min(monitorScale,
            Math.Min((area.Width - 2 * margin) / design.Width, (area.Height - 2 * margin) / design.Height));
        var size = new Size((int)Math.Floor(design.Width * scale), (int)Math.Floor(design.Height * scale));
        var p = wanted ?? home(area, size, margin);
        return (new Rectangle(
            Math.Clamp(p.X, area.Left + margin, Math.Max(area.Left + margin, area.Right - margin - size.Width)),
            Math.Clamp(p.Y, area.Top + margin, Math.Max(area.Top + margin, area.Bottom - margin - size.Height)),
            size.Width, size.Height), scale);
    }

    protected static float ScaleOf(Screen screen)
    {
        try
        {
            if (GetDpiForMonitor(SystemInterop.MonitorHandle(screen.Bounds), 0, out var x, out _) >= 0 && x >= 96) return x / 96f;
        }
        catch { /* use 100 % */ }
        return 1;
    }

    private void FitAgain()
    {
        if (IsDisposed || _dragging) return;
        Fit(Screen.FromPoint(new Point(Left + Width / 2, Top + Height / 2)));
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_MOUSEACTIVATE = 0x21, WM_LBUTTONDOWN = 0x201, WM_LBUTTONDBLCLK = 0x203,
            WM_DPICHANGED = 0x2E0, WM_DISPLAYCHANGE = 0x7E, WM_SETTINGCHANGE = 0x1A;
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE:
                m.Result = (IntPtr)3; // MA_NOACTIVATE: take the click, leave the active window alone
                return;
            case WM_LBUTTONDBLCLK:
                m.Msg = WM_LBUTTONDOWN; // two quick clicks are two clicks
                break;
            case WM_DPICHANGED:
                Later(FitAgain); // own calculation instead of the size Windows suggests
                return;
            case WM_DISPLAYCHANGE:
            case WM_SETTINGCHANGE: // resolution, or taskbar moved
                Later(FitAgain);
                break;
        }
        base.WndProc(ref m);
    }

    private void Later(Action action)
    {
        try { if (IsHandleCreated) BeginInvoke(action); } catch (InvalidOperationException) { /* closing */ }
    }

    /// <summary>In front of all other windows, without taking the focus.</summary>
    public void Raise()
    {
        if (IsHandleCreated) SetWindowPos(Handle, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10); // NOSIZE | NOMOVE | NOACTIVATE
    }

    // --------------------------------------------------------------------- mouse

    private PanelButton? At(Point p)
    {
        var q = new PointF(p.X / _scale, p.Y / _scale);
        return Buttons.Find(b => b.Shown() && RectangleF.Inflate(b.Bounds, 1.5f, 1.5f).Contains(q)); // no dead gaps between buttons
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        var button = At(e.Location);
        if (button == null)
        {
            _dragging = true;
            _grab = e.Location;
            return;
        }
        _pressed = button;
        _flash.Stop();
        _flash.Start();
        Invalidate();
        Update(); // the user sees the press at once, even if the action takes a moment
        Later(button.Click);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!MouseInside) { MouseInside = true; Invalidate(); }
        if (_dragging)
        {
            Location = new Point(Left + e.X - _grab.X, Top + e.Y - _grab.Y);
            return;
        }
        var over = At(e.Location);
        if (over == _hover) return;
        _hover = over;
        Cursor = over == null ? Cursors.SizeAll : Cursors.Hand;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _movedByUser = true;
        FitAgain(); // back inside the screen, and right size if it is another monitor
        MovedByUser?.Invoke(Location);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        bool was = MouseInside;
        MouseInside = false;
        if (was) Invalidate();
        if (_hover == null) return;
        _hover = null;
        Invalidate();
    }

    // ------------------------------------------------------------------- painting

    private int _paintErrors;

    protected override void OnPaint(PaintEventArgs e)
    {
        // After an error Windows Forms paints only a red cross until the window is closed. One bad picture must not cost the window.
        try { Draw(e.Graphics, _scale); }
        catch (Exception ex) { if (_paintErrors++ < 3) Diary.Add($"{GetType().Name} could not paint: {ex.Message}"); }
    }

    public void Draw(Graphics g, float scale)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.ScaleTransform(scale, scale);
        DrawBackground(g);
        foreach (var b in Buttons)
        {
            if (!b.Shown()) continue;
            var color = b.Back();
            if (b == _pressed) color = Blend(color, 0.45f);
            else if (b == _hover) color = Blend(color, 0.15f);
            using var path = Rounded(b.Bounds, 5);
            using (var fill = new SolidBrush(color)) g.FillPath(fill, path);
            if (b.Border() is { } border)
                using (var pen = new Pen(border, 2.5f)) g.DrawPath(pen, path);
            b.Draw(g, b.Bounds);
        }
    }

    /// <summary>
    /// The panel exactly as it is on the screen, for a screenshot. Windows leaves it out of every picture of the screen, so it
    /// paints itself once more with the same code. In a running recording it stays as it is.
    /// </summary>
    public void PaintInto(Graphics target, Point place)
    {
        using var picture = new Bitmap(Math.Max(1, Width), Math.Max(1, Height), System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        var (pressed, hover) = (_pressed, _hover);
        (_pressed, _hover) = (null, null); // the button that took the screenshot
        try
        {
            using var g = Graphics.FromImage(picture);
            g.Clear(BackColor);
            Draw(g, _scale);
        }
        finally { (_pressed, _hover) = (pressed, hover); }
        var before = target.Save();
        target.TranslateTransform(place.X, place.Y);
        target.SmoothingMode = SmoothingMode.AntiAlias;
        target.PixelOffsetMode = PixelOffsetMode.Half;
        using var brush = new TextureBrush(picture, WrapMode.Clamp);
        using var shape = Outline();
        target.FillPath(brush, shape);
        target.Restore(before);
    }

    /// <summary>The visible shape in real pixels. Windows 11 rounds the corners of the panels.</summary>
    protected virtual GraphicsPath Outline()
    {
        var path = new GraphicsPath();
        if (Environment.OSVersion.Version.Build < 22000) { path.AddRectangle(new Rectangle(Point.Empty, Size)); return path; }
        path.Dispose();
        return Rounded(new RectangleF(0, 0, Width, Height), 8 * _scale);
    }

    private static Color Blend(Color c, float white) => Color.FromArgb(
        (int)(c.R + (255 - c.R) * white), (int)(c.G + (255 - c.G) * white), (int)(c.B + (255 - c.B) * white));

    protected static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = radius * 2;
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    protected static void DrawText(Graphics g, string text, RectangleF area, float pixels, Color color)
    {
        using var font = new Font("Segoe UI", pixels, FontStyle.Bold, GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var format = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip)
        { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(text, font, brush, area, format);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _flash.Dispose();
        base.Dispose(disposing);
    }
}

using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Small vertical control panel at the right edge while recording: time, sound
/// levels, Pause/Resume, Zoom, Webcam (with a slim button for its preview), Draw, Stop. Not visible in the video. Can
/// be dragged by its upper part.
/// </summary>
public sealed class OverlayBar : FloatingPanel
{
    public enum Cam { Off, Starting, On, Failed }

    private const float ButtonWidth = 56, ButtonHeight = 46, SlimHeight = 22, Edge = 5, FirstButton = 74;

    private string _time = "00:00";
    private bool _paused, _zoomed, _drawing, _view = true;
    private Cam _cam = Cam.Off;
    private float _mic, _speaker;

    public event Action? PauseClicked, ZoomClicked, CamClicked, ViewClicked, DrawClicked, ShotClicked, StopClicked;

    protected override SizeF DesignSize => new(ButtonWidth + 2 * Edge, FirstButton + 6 * (ButtonHeight + 4) + SlimHeight + 4 + 1);

    protected override Point Home(Rectangle area, Size size, int margin) =>
        new(area.Right - size.Width - margin, area.Top + Math.Max(margin, (area.Height - size.Height) / 3));

    public OverlayBar()
    {
        float y = FirstButton;
        void Add(Func<string> caption, Action<Graphics, PointF> icon, Func<Color> back, Action click)
        {
            Buttons.Add(new PanelButton
            {
                Bounds = new RectangleF(Edge, y, ButtonWidth, ButtonHeight), Back = back, Click = click,
                Draw = (g, r) =>
                {
                    icon(g, new PointF(r.X + r.Width / 2, r.Y + 17));
                    DrawText(g, caption(), new RectangleF(r.X, r.Bottom - 17, r.Width, 15), 10.5f, Color.White);
                }
            });
            y += ButtonHeight + 4;
        }
        Add(() => _paused ? "Resume" : "Pause", (g, c) => { if (_paused) PlayIcon(g, c); else PauseIcon(g, c); },
            () => _paused ? Green : Normal, () => PauseClicked?.Invoke());
        Add(() => _zoomed ? "Zoom ON" : "Zoom", (g, c) => ZoomIcon(g, c, _zoomed), () => _zoomed ? Green : Normal, () => ZoomClicked?.Invoke());
        Add(() => _cam switch { Cam.On => "Cam ON", Cam.Starting => "Wait...", Cam.Failed => "No cam", _ => "Cam" }, CamIcon,
            () => _cam switch { Cam.On => Green, Cam.Starting => Orange, Cam.Failed => Danger, _ => Normal }, () => CamClicked?.Invoke());
        Buttons.Add(new PanelButton
        {
            Bounds = new RectangleF(Edge, y, ButtonWidth, SlimHeight), Click = () => ViewClicked?.Invoke(),
            Back = () => _view && _cam != Cam.Off ? Green : Normal,
            Draw = (g, r) => DrawText(g, _view ? "View ON" : "View", r, 10.5f, _cam != Cam.Off ? Color.White : Color.Gray)
        });
        y += SlimHeight + 4;
        Add(() => _drawing ? "Draw ON" : "Draw", PencilIcon, () => _drawing ? Green : Normal, () => DrawClicked?.Invoke());
        Add(() => "Shot", CameraIcon, () => Normal, () => ShotClicked?.Invoke());
        Add(() => "Stop", StopIcon, () => Danger, () => StopClicked?.Invoke());
    }

    protected override void DrawBackground(Graphics g)
    {
        float w = DesignSize.Width;
        using (var dot = new SolidBrush(_paused || _problem.Length > 0 ? Color.Orange : Color.Red)) g.FillEllipse(dot, w / 2 - 5, 7, 10, 10);
        DrawText(g, _time, new RectangleF(0, 19, w, 18), _time.Length > 5 ? 13 : 16, Color.White);
        if (_problem.Length > 0 && !_paused)
        {
            if (_important) using (var back = new SolidBrush(Danger)) g.FillRectangle(back, 2, 37, w - 4, 12);
            DrawText(g, _problem, new RectangleF(0, 37, w, 12), _problem.Length > 8 ? 8.5f : 10, _important ? Color.White : Color.Orange);
        }
        Level(g, "MIC", 50, _mic, Color.LightGreen);
        Level(g, "PC", 61, _speaker, Color.DeepSkyBlue);
    }

    private static void Level(Graphics g, string name, float y, float level, Color color)
    {
        DrawText(g, name, new RectangleF(3, y, 22, 9), 8.5f, Color.Silver);
        using var back = new SolidBrush(Color.FromArgb(64, 64, 72));
        g.FillRectangle(back, 27, y + 2, 32, 5);
        using var fill = new SolidBrush(color);
        g.FillRectangle(fill, 27, y + 2, 32 * Math.Clamp(level * 1.5f, 0, 1), 5);
    }

    // Icons are drawn, not written with emoji: they look the same on every Windows and scaling.
    private static void PauseIcon(Graphics g, PointF c)
    {
        g.FillRectangle(Brushes.White, c.X - 7, c.Y - 8, 5, 16);
        g.FillRectangle(Brushes.White, c.X + 2, c.Y - 8, 5, 16);
    }

    private static void PlayIcon(Graphics g, PointF c) =>
        g.FillPolygon(Brushes.White, new[] { new PointF(c.X - 6, c.Y - 9), new PointF(c.X + 9, c.Y), new PointF(c.X - 6, c.Y + 9) });

    private static void StopIcon(Graphics g, PointF c) => g.FillRectangle(Brushes.White, c.X - 7, c.Y - 7, 14, 14);

    private static void ZoomIcon(Graphics g, PointF c, bool zoomed)
    {
        using var pen = new Pen(Color.White, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawEllipse(pen, c.X - 9, c.Y - 9, 13, 13);
        g.DrawLine(pen, c.X + 3, c.Y + 3, c.X + 9, c.Y + 9);
        g.DrawLine(pen, c.X - 5.5f, c.Y - 2.5f, c.X + 0.5f, c.Y - 2.5f);
        if (!zoomed) g.DrawLine(pen, c.X - 2.5f, c.Y - 5.5f, c.X - 2.5f, c.Y + 0.5f); // plus = zoom in, minus = zoom out
    }

    private void CamIcon(Graphics g, PointF c)
    {
        using var body = Rounded(new RectangleF(c.X - 10, c.Y - 6, 14, 12), 2);
        g.FillPath(Brushes.White, body);
        g.FillPolygon(Brushes.White, new[] { new PointF(c.X + 5, c.Y), new PointF(c.X + 11, c.Y - 5), new PointF(c.X + 11, c.Y + 5) });
        if (_cam is not (Cam.Off or Cam.Failed)) return;
        using var line = new Pen(Color.FromArgb(255, 90, 90), 2.4f);
        g.DrawLine(line, c.X - 10, c.Y + 9, c.X + 10, c.Y - 9);
    }

    /// <summary>Photo camera = screenshot.</summary>
    private static void CameraIcon(Graphics g, PointF c)
    {
        using var body = Rounded(new RectangleF(c.X - 11, c.Y - 6, 22, 14), 3);
        g.FillPath(Brushes.White, body);
        g.FillRectangle(Brushes.White, c.X - 4, c.Y - 9, 8, 4);
        using var lens = new Pen(Color.FromArgb(50, 50, 58), 2.2f);
        g.DrawEllipse(lens, c.X - 4, c.Y - 3, 8, 8);
    }

    private static void PencilIcon(Graphics g, PointF c)
    {
        var state = g.Save();
        g.TranslateTransform(c.X, c.Y);
        g.RotateTransform(45);
        g.FillRectangle(Brushes.White, -3, -10, 6, 14);
        g.FillPolygon(Brushes.White, new[] { new PointF(-3, 5), new PointF(3, 5), new PointF(0, 11) });
        g.Restore(state);
    }

    // ----------------------------------------------------------------- state

    public void SetTimer(TimeSpan t, bool paused)
    {
        var text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        Set(ref _time, text);
        Set(ref _paused, paused);
    }

    /// <summary>Tells the user during recording that the PC cannot keep up, or that no picture is recorded. Empty = all is well.</summary>
    public void SetProblem(string text, bool important) { Set(ref _important, important); Set(ref _problem, text); }
    private string _problem = "";
    private bool _important;
    public void SetZoom(bool zoomed) { Set(ref _zoomed, zoomed); Update(); }
    public void SetDraw(bool on) => Set(ref _drawing, on);
    /// <summary>Is the live webcam picture shown on the screen?</summary>
    public void SetView(bool on) => Set(ref _view, on);
    public void SetCam(Cam state) => Set(ref _cam, state);

    public void SetLevels(float mic, float speaker)
    {
        // Steps of 4 %: repaint only when something is visible.
        Set(ref _mic, MathF.Round(mic * 25) / 25);
        Set(ref _speaker, MathF.Round(speaker * 25) / 25);
    }

    private void Set<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Invalidate();
    }
}

/// <summary>
/// Zoom preview: a small live magnifier that follows the mouse and shows
/// exactly what the zoomed recording will look like, so the user can check
/// the zoom level before recording. Excluded from capture itself.
/// </summary>
public sealed class ZoomPreviewForm : Form
{
    private readonly PictureBox _picture = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.StretchImage };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 60 };
    private readonly double _factor;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);

    public ZoomPreviewForm(double factor)
    {
        _factor = Math.Max(1.1, factor);
        Text = $"Zoom preview {_factor:0.0}x - move mouse, close when done";
        ClientSize = new Size(520, 320);
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 16, area.Top + 16);
        Controls.Add(_picture);
        _timer.Tick += (_, _) => RefreshPreview();
        FormClosed += (_, _) => _timer.Stop();
        _timer.Start();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, 0x11); // not in the recording
    }

    private void RefreshPreview()
    {
        try
        {
            var screen = Screen.FromPoint(Cursor.Position).Bounds;
            int w = (int)(screen.Width / _factor), h = (int)(screen.Height / _factor);
            int x = Math.Clamp(Cursor.Position.X - w / 2, screen.X, screen.Right - w);
            int y = Math.Clamp(Cursor.Position.Y - h / 2, screen.Y, screen.Bottom - h);
            var bmp = new Bitmap(w, h);
            using (var g = Graphics.FromImage(bmp))
                g.CopyFromScreen(x, y, 0, 0, new Size(w, h));
            var old = _picture.Image;
            _picture.Image = bmp;
            old?.Dispose();
        }
        catch { /* screen locked etc: keep last frame */ }
    }
}

using System.Drawing;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Small vertical control bar shown at the right edge while recording:
/// timer, Pause/Resume, Zoom, Webcam on/off, Stop. It is excluded from
/// screen capture (WDA_EXCLUDEFROMCAPTURE), so viewers never see it in
/// the video, but the person recording always can. Drag it anywhere.
/// </summary>
public sealed class OverlayBar : Form
{
    private readonly Label _timer = new()
    {
        Text = "00:00",
        Font = new Font("Consolas", 13, FontStyle.Bold),
        ForeColor = Color.White,
        AutoSize = false,
        Width = 88,
        Height = 28,
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly Label _dot = new()
    {
        Text = "● REC",
        Font = new Font("Segoe UI", 9, FontStyle.Bold),
        ForeColor = Color.Red,
        AutoSize = false,
        Width = 88,
        Height = 22,
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly Button _pause = BarButton("⏸ Pause");
    private readonly Button _zoom = BarButton("🔍 Zoom");
    private readonly Button _cam = BarButton("📷 Cam off");
    private readonly Button _draw = BarButton("✏ Draw");
    private readonly Button _stop = BarButton("⏹ Stop");
    private readonly Label _micBar = new()
    {
        Text = "🎙 ░░░░░", ForeColor = Color.LightGreen, AutoSize = false,
        Width = 76, Height = 20, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 9)
    };
    private readonly Label _speakerBar = new()
    {
        Text = "🔊 ░░░░░", ForeColor = Color.DeepSkyBlue, AutoSize = false,
        Width = 76, Height = 20, TextAlign = ContentAlignment.MiddleCenter,
        Font = new Font("Segoe UI", 9)
    };

    public event Action? PauseClicked;
    public event Action? ZoomClicked;
    public event Action? CamClicked;
    public event Action? StopClicked;
    public event Action? DrawClicked;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    private static Button BarButton(string text) => new()
    {
        Text = text,
        Width = 88,
        Height = 40,
        FlatStyle = FlatStyle.Flat,
        BackColor = Color.FromArgb(45, 45, 48),
        ForeColor = Color.White,
        Font = new Font("Segoe UI", 9, FontStyle.Bold),
        Margin = new Padding(0)
    };

    public OverlayBar()
    {
        FormBorderStyle = FormBorderStyle.None;
        BackColor = Color.FromArgb(28, 28, 30);
        TopMost = true;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        ClientSize = new Size(96, 330);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 8, area.Top + 80);

        _stop.BackColor = Color.FromArgb(180, 30, 30);
        _pause.Click += (_, _) => PauseClicked?.Invoke();
        _zoom.Click += (_, _) => ZoomClicked?.Invoke();
        _cam.Click += (_, _) => CamClicked?.Invoke();
        _stop.Click += (_, _) => StopClicked?.Invoke();
        _draw.Click += (_, _) => DrawClicked?.Invoke();

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(4),
            WrapContents = false
        };
        layout.Controls.AddRange(new Control[] { _dot, _timer, _micBar, _speakerBar, _pause, _zoom, _cam, _draw, _stop });
        Controls.Add(layout);

        // Drag the bar by its background / timer area.
        Point dragStart = Point.Empty;
        void DragDown(object? s, MouseEventArgs e) => dragStart = e.Location;
        void DragMove(object? s, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
                Location = new Point(Location.X + e.X - dragStart.X, Location.Y + e.Y - dragStart.Y);
        }
        foreach (Control c in new Control[] { this, layout, _timer, _dot })
        {
            c.MouseDown += DragDown;
            c.MouseMove += DragMove;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Visible to the user, invisible in the recording.
        SetWindowDisplayAffinity(Handle, WDA_EXCLUDEFROMCAPTURE);
        // Rounded-corner card look.
        using var path = new System.Drawing.Drawing2D.GraphicsPath();
        int r = 18;
        path.AddArc(0, 0, r, r, 180, 90);
        path.AddArc(Width - r, 0, r, r, 270, 90);
        path.AddArc(Width - r, Height - r, r, r, 0, 90);
        path.AddArc(0, Height - r, r, r, 90, 90);
        path.CloseFigure();
        Region = new Region(path);
    }

    protected override bool ShowWithoutActivation => true;

    public void SetTimer(TimeSpan t, bool paused)
    {
        _timer.Text = t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
        _dot.Text = paused ? "❚❚ PAUSED" : _slow ? "● PC SLOW" : "● REC";
        _dot.ForeColor = paused || _slow ? Color.Orange : Color.Red;
        _pause.Text = paused ? "▶ Resume" : "⏸ Pause";
    }

    private bool _slow;

    /// <summary>Tells the user during recording that the PC cannot keep up (settings are never changed silently).</summary>
    public void SetSlow(bool slow) => _slow = slow;

    public void SetZoom(bool zoomed) => _zoom.Text = zoomed ? "🔍 Out" : "🔍 Zoom";

    /// <summary>Animated mic/speaker level bars (called on the UI timer).</summary>
    public void SetLevels(float mic, float speaker)
    {
        static string Bar(float level)
        {
            int filled = (int)Math.Clamp(level * 5, 0, 5);
            return new string('█', filled) + new string('░', 5 - filled);
        }
        _micBar.Text = "🎙 " + Bar(mic);
        _speakerBar.Text = "🔊 " + Bar(speaker);
    }
    public void SetCam(bool on)
    {
        _cam.Text = on ? "📷 Cam on" : "📷 Cam off";
        _cam.BackColor = on ? Color.FromArgb(20, 120, 60) : Color.FromArgb(45, 45, 48);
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

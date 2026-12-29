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
        Width = 76,
        Height = 26,
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly Label _dot = new()
    {
        Text = "● REC",
        Font = new Font("Segoe UI", 9, FontStyle.Bold),
        ForeColor = Color.Red,
        AutoSize = false,
        Width = 76,
        Height = 20,
        TextAlign = ContentAlignment.MiddleCenter
    };
    private readonly Button _pause = BarButton("Pause");
    private readonly Button _zoom = BarButton("Zoom in");
    private readonly Button _cam = BarButton("Cam off");
    private readonly Button _stop = BarButton("■ Stop");

    public event Action? PauseClicked;
    public event Action? ZoomClicked;
    public event Action? CamClicked;
    public event Action? StopClicked;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hWnd, uint affinity);
    private const uint WDA_EXCLUDEFROMCAPTURE = 0x11;

    private static Button BarButton(string text) => new()
    {
        Text = text,
        Width = 76,
        Height = 34,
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
        ClientSize = new Size(84, 232);
        var area = Screen.PrimaryScreen!.WorkingArea;
        Location = new Point(area.Right - Width - 8, area.Top + 80);

        _stop.BackColor = Color.FromArgb(180, 30, 30);
        _pause.Click += (_, _) => PauseClicked?.Invoke();
        _zoom.Click += (_, _) => ZoomClicked?.Invoke();
        _cam.Click += (_, _) => CamClicked?.Invoke();
        _stop.Click += (_, _) => StopClicked?.Invoke();

        var layout = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            Padding = new Padding(4),
            WrapContents = false
        };
        layout.Controls.AddRange(new Control[] { _dot, _timer, _pause, _zoom, _cam, _stop });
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
    }

    protected override bool ShowWithoutActivation => true;

    public void SetTimer(TimeSpan t, bool paused)
    {
        _timer.Text = t.TotalHours >= 1
            ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
            : $"{t.Minutes:00}:{t.Seconds:00}";
        _dot.Text = paused ? "❚❚ PAUSED" : "● REC";
        _dot.ForeColor = paused ? Color.Orange : Color.Red;
        _pause.Text = paused ? "Resume" : "Pause";
    }

    public void SetZoom(bool zoomed) => _zoom.Text = zoomed ? "Zoom out" : "Zoom in";
    public void SetCam(bool on)
    {
        _cam.Text = on ? "Cam on" : "Cam off";
        _cam.BackColor = on ? Color.FromArgb(20, 120, 60) : Color.FromArgb(45, 45, 48);
    }
}

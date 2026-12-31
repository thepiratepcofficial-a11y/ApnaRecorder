using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// "3 - 2 - 1" in the middle of the screen before a recording begins. Mouse clicks go through it and it
/// never takes the keyboard, so the program that is going to be recorded can already be prepared.
/// The window is gone before the capture starts, so it is never in the video.
/// </summary>
public sealed class Countdown : LayeredSurface
{
    private readonly int _seconds;
    private readonly DateTime _started = DateTime.UtcNow;
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private readonly TaskCompletionSource<bool> _done = new();

    private Countdown(int seconds, Rectangle area)
    {
        _seconds = seconds;
        int box = Math.Clamp(Math.Min(area.Width, area.Height) / 4, 140, 420);
        Size = new Size(box, box);
        Location = new Point(area.X + (area.Width - box) / 2, area.Y + (area.Height - box) / 2);
        CreateSurface(Size);
        _timer.Tick += (_, _) => Step();
    }

    /// <summary>Runs one countdown. True = finished, false = <see cref="Cancel"/> was called.</summary>
    /// <param name="opened">Gets the window, so it can be cancelled.</param>
    public static async Task<bool> RunAsync(int seconds, Rectangle area, Action<Countdown> opened)
    {
        using var window = new Countdown(seconds, area);
        opened(window);
        window.Step();
        SetWindowPos(window.Handle, new IntPtr(-1), window.Left, window.Top, window.Width, window.Height, 0x10 | 0x40); // above all, no focus, show
        window._timer.Start();
        bool finished = await window._done.Task;
        window._timer.Stop();
        SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x80); // hide
        return finished;
    }

    public void Cancel() => _done.TrySetResult(false);

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x20 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
            return cp;
        }
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

    private void Step()
    {
        double passed = (DateTime.UtcNow - _started).TotalSeconds;
        if (passed >= _seconds) { _done.TrySetResult(true); return; }
        using (var g = Graphics.FromImage(Surface)) Draw(g, Width, _seconds, passed);
        PresentAll();
    }

    public static void Draw(Graphics g, int box, int seconds, double passed)
    {
        int number = seconds - (int)passed;
        double part = passed - (int)passed;
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float line = box / 22f;
        var round = new RectangleF(line, line, box - 2 * line, box - 2 * line);
        using (var back = new SolidBrush(Color.FromArgb(205, 20, 24, 32))) g.FillEllipse(back, round);
        using (var ring = new Pen(Color.FromArgb(90, 255, 255, 255), line)) g.DrawEllipse(ring, round);
        using (var ring = new Pen(Color.FromArgb(255, 239, 68, 68), line) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(ring, round, -90, (float)(360 * (1 - part)));
        // As a shape, not as text: ClearType text has dirty edges on a transparent window.
        using var path = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        using var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        path.AddString(number.ToString(), family, (int)FontStyle.Bold, box * 0.46f, new RectangleF(0, -box * 0.05f, box, box), centre);
        path.AddString("Esc = cancel", family, (int)FontStyle.Regular, box * 0.075f, new RectangleF(0, box * 0.7f, box, box * 0.14f), centre);
        g.FillPath(Brushes.White, path);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Makes Windows put the whole screen picture together again. When a recording starts, the picture can still hold a
/// mouse pointer that Windows painted into it, and it would stay in the video at that place until something changes
/// there. An invisible window over the whole screen for a moment removes it.
/// </summary>
internal sealed class ScreenRefresh : Form
{
    private ScreenRefresh(Rectangle area)
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.Black;
        Bounds = area;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80000 | 0x20 | 0x80 | 0x8 | 0x08000000; // layered, mouse goes through, no Alt+Tab, on top, never active
            return cp;
        }
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colour, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);

    /// <summary>Call on the UI thread.</summary>
    public static async Task RunAsync(Rectangle area)
    {
        try
        {
            using var window = new ScreenRefresh(area);
            SetLayeredWindowAttributes(window.Handle, 0, 1, 2); // 1 of 255: cannot be seen, but Windows has to paint
            for (int i = 0; i < 2; i++)
            {
                SetWindowPos(window.Handle, new IntPtr(-1), area.X, area.Y, area.Width, area.Height, 0x10 | 0x40);
                await Task.Delay(120);
                SetWindowPos(window.Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x80);
                await Task.Delay(700);
            }
        }
        catch { /* only a help */ }
    }
}

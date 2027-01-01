using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// "3 - 2 - 1" in the middle of the screen before a recording begins, and "Preparing..." when something takes a moment. Mouse clicks go
/// through it and it never takes the keyboard, so the program that is going to be recorded can already be prepared.
/// The window is gone before the capture starts, so its beginning is never in the video. A countdown for a screenshot can run during a recording;
/// then it is in the video only when the user wants the panels there.
/// </summary>
public sealed class Countdown : LayeredSurface
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private readonly TaskCompletionSource<bool> _cancelled = new();
    private readonly Stopwatch _clock = new();
    private string? _text;
    private int _seconds;
    private bool _shown;

    /// <summary>The one on the screen now.</summary>
    public static Countdown? Current { get; private set; }

    public void SetSeen(bool seen) { if (IsHandleCreated) SetWindowDisplayAffinity(Handle, seen ? 0u : 0x11); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); SetSeen(FloatingPanel.InVideo); }
    public void PaintInto(Graphics target, Point place) => target.DrawImage(Surface, new Rectangle(place, Size));

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    public Countdown(Rectangle area)
    {
        int box = Math.Clamp(Math.Min(area.Width, area.Height) / 4, 140, 420);
        Size = new Size(box, box);
        Location = new Point(area.X + (area.Width - box) / 2, area.Y + (area.Height - box) / 2);
        CreateSurface(Size);
        _timer.Tick += (_, _) => Step();
    }

    /// <summary>Counts down. Throws <see cref="OperationCanceledException"/> after <see cref="Cancel"/>.</summary>
    public async Task CountAsync(int seconds)
    {
        (_text, _seconds) = (null, seconds);
        Open();
        await Until(Task.Delay(TimeSpan.FromSeconds(seconds)));
    }

    /// <summary>Waits for something. Only when it takes longer than a moment the text appears.</summary>
    public async Task WaitAsync(Task work, string text)
    {
        await Until(Task.WhenAny(work, Task.Delay(_shown ? 0 : 200)));
        if (work.IsCompleted) return;
        _text = text;
        Open();
        await Until(Task.WhenAny(work)); // its problems are handled by the caller
    }

    private async Task Until(Task work)
    {
        if (await Task.WhenAny(work, _cancelled.Task) == _cancelled.Task) throw new OperationCanceledException();
    }

    private void Open()
    {
        _clock.Restart();
        Step();
        if (_shown) return;
        _shown = true;
        Current = this;
        SetWindowPos(Handle, new IntPtr(-1), Left, Top, Width, Height, 0x10 | 0x40); // above all, no focus, show
        _timer.Start();
    }

    /// <summary>Takes it off the screen.</summary>
    public void Remove()
    {
        _timer.Stop();
        if (_shown) SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x80); // hide
        _shown = false;
        if (Current == this) Current = null;
    }

    public void Cancel() => _cancelled.TrySetResult(true);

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
        double passed = _clock.Elapsed.TotalSeconds;
        if (_text == null && passed >= _seconds) return;
        using (var g = Graphics.FromImage(Surface)) Draw(g, Width, _seconds, passed, _text);
        PresentAll();
    }

    /// <param name="text">Null = the number, otherwise this text with a running ring.</param>
    public static void Draw(Graphics g, int box, int seconds, double passed, string? text = null)
    {
        double part = passed - (int)passed;
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float line = box / 22f;
        var round = new RectangleF(line, line, box - 2 * line, box - 2 * line);
        using (var back = new SolidBrush(Color.FromArgb(205, 20, 24, 32))) g.FillEllipse(back, round);
        using (var ring = new Pen(Color.FromArgb(90, 255, 255, 255), line)) g.DrawEllipse(ring, round);
        using (var ring = new Pen(Color.FromArgb(255, 239, 68, 68), line) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(ring, round, text == null ? -90 : (float)(360 * part - 90), text == null ? (float)(360 * (1 - part)) : 80);
        // As a shape, not as text: ClearType text has dirty edges on a transparent window.
        using var path = new GraphicsPath();
        using var family = new FontFamily("Segoe UI");
        using var centre = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        if (text == null) path.AddString((seconds - (int)passed).ToString(), family, (int)FontStyle.Bold, box * 0.46f, new RectangleF(0, -box * 0.05f, box, box), centre);
        else path.AddString(text, family, (int)FontStyle.Bold, box * 0.11f, new RectangleF(0, -box * 0.04f, box, box), centre);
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

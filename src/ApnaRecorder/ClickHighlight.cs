using System.Drawing;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Shows where clicks happen, so tutorial viewers can follow:
///   left click  = red expanding ring
///   right click = blue expanding ring with a "Right click" label
///   middle click = green ring
/// A transparent, click-through, always-on-top overlay draws the rings;
/// the screen capture records them as part of the picture. A global
/// low-level mouse hook only observes button presses - it never blocks,
/// changes, or records anything else (no keyboard, no passwords).
/// </summary>
public sealed class ClickHighlightOverlay : Form
{
    private sealed record Ripple(Point Center, Color Color, string? Label, DateTime StartedUtc);

    private readonly List<Ripple> _ripples = new();
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 30 };
    private IntPtr _hook = IntPtr.Zero;
    private LowLevelMouseProc? _proc; // keep a reference so GC cannot collect the callback

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseHookStruct
    {
        public PointStruct Pt;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? moduleName);

    private const int WH_MOUSE_LL = 14;
    private const int WM_LBUTTONDOWN = 0x0201;
    private const int WM_RBUTTONDOWN = 0x0204;
    private const int WM_MBUTTONDOWN = 0x0207;

    public ClickHighlightOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        Bounds = SystemInformation.VirtualScreen;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;

        _timer.Tick += (_, _) =>
        {
            var cutoff = DateTime.UtcNow.AddMilliseconds(-700);
            _ripples.RemoveAll(r => r.StartedUtc < cutoff);
            Invalidate();
            if (_ripples.Count == 0) _timer.Stop();
        };
    }

    // Click-through + never takes focus, so it cannot disturb the app being recorded.
    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            const int WS_EX_TRANSPARENT = 0x20;
            const int WS_EX_LAYERED = 0x80000;
            const int WS_EX_NOACTIVATE = 0x08000000;
            cp.ExStyle |= WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    public void Start()
    {
        Show();
        _proc = HookCallback;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
    }

    public void Stop()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        _timer.Stop();
        _ripples.Clear();
        Hide();
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int message = wParam.ToInt32();
            if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
            {
                var data = Marshal.PtrToStructure<MouseHookStruct>(lParam);
                var (color, label) = message switch
                {
                    WM_RBUTTONDOWN => (Color.DodgerBlue, "Right click"),
                    WM_MBUTTONDOWN => (Color.LimeGreen, "Middle click"),
                    _ => (Color.Red, null)
                };
                // Desktop coordinates -> overlay form coordinates.
                var center = new Point(data.Pt.X - Bounds.X, data.Pt.Y - Bounds.Y);
                BeginInvoke(() =>
                {
                    _ripples.Add(new Ripple(center, color, label, DateTime.UtcNow));
                    _timer.Start();
                    Invalidate();
                });
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var now = DateTime.UtcNow;
        foreach (var ripple in _ripples)
        {
            double age = (now - ripple.StartedUtc).TotalMilliseconds / 700.0; // 0..1
            if (age is < 0 or > 1) continue;

            int radius = (int)(14 + 34 * age);          // ring expands
            int alpha = (int)(255 * (1 - age));          // ...and fades
            var color = Color.FromArgb(alpha, ripple.Color);

            using var pen = new Pen(color, 4);
            e.Graphics.DrawEllipse(pen,
                ripple.Center.X - radius, ripple.Center.Y - radius, radius * 2, radius * 2);
            using var brush = new SolidBrush(color);
            e.Graphics.FillEllipse(brush, ripple.Center.X - 5, ripple.Center.Y - 5, 10, 10);

            if (ripple.Label != null)
            {
                using var font = new Font("Segoe UI", 13, FontStyle.Bold);
                var textSize = e.Graphics.MeasureString(ripple.Label, font);
                var box = new RectangleF(ripple.Center.X + 18, ripple.Center.Y - 14,
                    textSize.Width + 14, textSize.Height + 8);
                using var back = new SolidBrush(Color.FromArgb(alpha, Color.Black));
                e.Graphics.FillRectangle(back, box);
                using var fore = new SolidBrush(Color.FromArgb(alpha, Color.White));
                e.Graphics.DrawString(ripple.Label, font, fore, box.X + 7, box.Y + 4);
            }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) Stop();
        base.Dispose(disposing);
    }
}

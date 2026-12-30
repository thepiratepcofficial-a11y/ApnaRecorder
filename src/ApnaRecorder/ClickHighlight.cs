using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Shows where clicks happen, so tutorial viewers can follow:
///   left click  = small red ring
///   right click = small blue ring (colour alone tells viewers it was right)
///   middle click = small green ring
///
/// Built to cost nothing while the mouse only moves. There is no mouse hook:
/// a low-level hook makes Windows wait for this app on every single mouse
/// movement, so whenever the app was busy for a moment the pointer of the whole
/// PC stuttered. Instead the button state is looked at 100 times a second on
/// a background thread. There is also no full-screen overlay: each click shows
/// one tiny window for half a second.
/// </summary>
public sealed class ClickHighlighter : IDisposable
{
    private readonly List<ClickRing> _rings = new();
    private readonly Control _ui = new();
    private readonly ManualResetEvent _stop = new(false);
    private Thread? _watcher;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);

    /// <summary>Call on the UI thread.</summary>
    public void Start()
    {
        _ = _ui.Handle; // creates the window that receives clicks from the watcher thread
        for (int i = 0; i < 3; i++) _rings.Add(new ClickRing()); // enough for fast double and triple clicks
        _watcher = new Thread(Watch) { IsBackground = true, Name = "Click watcher" };
        _watcher.Start();
    }

    private void Watch()
    {
        // GetAsyncKeyState reports the physical buttons, so respect "switch primary button".
        bool swapped = GetSystemMetrics(23) != 0;
        var buttons = new[] { (Key: 1, Color: swapped ? Color.DeepSkyBlue : Color.Red),
                              (Key: 2, Color: swapped ? Color.Red : Color.DeepSkyBlue),
                              (Key: 4, Color: Color.LimeGreen) };
        var wasDown = new bool[buttons.Length];
        while (!_stop.WaitOne(10))
        {
            for (int i = 0; i < buttons.Length; i++)
            {
                bool down = (GetAsyncKeyState(buttons[i].Key) & 0x8000) != 0;
                if (down && !wasDown[i] && GetCursorPos(out var p))
                {
                    var color = buttons[i].Color;
                    var center = new Point(p.X, p.Y);
                    try { _ui.BeginInvoke(() => ShowRing(center, color)); }
                    catch (InvalidOperationException) { return; } // closing
                }
                wasDown[i] = down;
            }
        }
    }

    private void ShowRing(Point center, Color color)
    {
        if (_rings.Count == 0) return;
        (_rings.Find(r => !r.IsPlaying) ?? _rings[0]).Play(center, color);
    }

    public void Dispose()
    {
        _stop.Set();
        _watcher?.Join(500);
        foreach (var ring in _rings) ring.Dispose();
        _rings.Clear();
        _ui.Dispose();
    }

    /// <summary>One animated ring in a 48 x 48 window that ignores the mouse and never takes focus.</summary>
    private sealed class ClickRing : LayeredSurface
    {
        private const int Box = 48, Milliseconds = 550;
        private readonly System.Windows.Forms.Timer _timer = new() { Interval = 15 };
        private DateTime _started;
        private Color _color;

        public ClickRing()
        {
            Size = new Size(Box, Box);
            CreateSurface(Size);
            _ = Handle; // create the hidden window now, not at the first click
            _timer.Tick += (_, _) => Step();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x20 | 0x08000000; // WS_EX_TRANSPARENT | WS_EX_NOACTIVATE
                return cp;
            }
        }

        protected override bool ShowWithoutActivation => true;

        public bool IsPlaying { get; private set; }

        // Shown and hidden by Windows directly. Form.Show would move the keyboard focus to the ring on
        // every click, and a button that loses the focus while it is pressed forgets the click.
        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, uint flags);
        private const uint NoSize = 0x1, NoMove = 0x2, NoActivate = 0x10, ShowIt = 0x40, HideIt = 0x80;

        public void Play(Point center, Color color)
        {
            _color = color;
            _started = DateTime.UtcNow;
            IsPlaying = true;
            Location = new Point(center.X - Box / 2, center.Y - Box / 2);
            Step();
            SetWindowPos(Handle, new IntPtr(-1), Left, Top, Box, Box, NoActivate | ShowIt); // -1 = above all others
            _timer.Start();
        }

        private void Step()
        {
            double age = (DateTime.UtcNow - _started).TotalMilliseconds / Milliseconds; // 0..1
            if (age >= 1)
            {
                _timer.Stop();
                IsPlaying = false;
                SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, NoSize | NoMove | NoActivate | HideIt);
                return;
            }
            using (var g = Graphics.FromImage(Surface)) DrawRing(g, Box, _color, Math.Max(0, age));
            PresentAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }
    }

    public static void DrawRing(Graphics g, int box, Color ringColor, double age)
    {
        double eased = 1 - Math.Pow(1 - age, 2);       // fast start, gentle stop
        float radius = (float)(5 + 11 * eased);        // small ring: 5 -> 16 px
        var color = Color.FromArgb((int)(230 * (1 - age)), ringColor); // ...and fades
        g.Clear(Color.Transparent);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float c = box / 2f;
        using var pen = new Pen(color, 3.5f);
        g.DrawEllipse(pen, c - radius, c - radius, radius * 2, radius * 2);
        using var brush = new SolidBrush(color);
        g.FillEllipse(brush, c - 2, c - 2, 4, 4);
    }
}

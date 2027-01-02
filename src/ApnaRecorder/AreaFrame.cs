using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Shows what is recorded when only a part of the screen is: a frame around that part, and everything else on the same monitor darker.
/// These are plain windows beside the area, none of them lies over it. So they cannot be in the video, whatever Windows does, and they cost
/// nothing: they never change. Mouse clicks go through them.
/// </summary>
public sealed class AreaFrame : IDisposable
{
    private const int Thick = 4;
    private readonly List<Pane> _panes = new();

    public AreaFrame(Rectangle area)
    {
        var outside = Rectangle.Inflate(area, Thick, Thick);
        foreach (var screen in Screen.AllScreens.Where(s => s.Bounds.IntersectsWith(area)))
            foreach (var part in Around(outside, screen.Bounds).Where(r => r.Width > 1 && r.Height > 1)) _panes.Add(new Pane(part, Color.Black, 130));
        // Only where there is room: at the edge of the screen the frame has no side there.
        foreach (var part in Around(area, outside).Select(r => Rectangle.Intersect(r, SystemInformation.VirtualScreen)).Where(r => r.Width > 1 && r.Height > 1)) _panes.Add(new Pane(part, Color.FromArgb(0xE5, 0x39, 0x35), 255));
    }

    /// <summary>The four strips of <paramref name="room"/> that are not in <paramref name="hole"/>.</summary>
    public static IEnumerable<Rectangle> Around(Rectangle hole, Rectangle room)
    {
        hole.Intersect(room);
        return new[]
        {
            Rectangle.FromLTRB(room.Left, room.Top, room.Right, hole.Top), Rectangle.FromLTRB(room.Left, hole.Bottom, room.Right, room.Bottom),
            Rectangle.FromLTRB(room.Left, hole.Top, hole.Left, hole.Bottom), Rectangle.FromLTRB(hole.Right, hole.Top, room.Right, hole.Bottom)
        }.Where(r => r.Width > 0 && r.Height > 0);
    }

    public void Show() { foreach (var pane in _panes) pane.Show(); }

    public void Dispose()
    {
        foreach (var pane in _panes) { pane.Close(); pane.Dispose(); }
        _panes.Clear();
    }

    private sealed class Pane : Form
    {
        private readonly byte _dark;
        private readonly Rectangle _place;

        public Pane(Rectangle place, Color colour, byte dark)
        {
            (_dark, _place) = (dark, place);
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            BackColor = colour;
            Bounds = place;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80000 | 0x20 | 0x08000000 | 0x80 | 0x8; // LAYERED | TRANSPARENT (for the mouse) | NOACTIVATE | TOOLWINDOW | TOPMOST
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SetLayeredWindowAttributes(Handle, 0, _dark, 2);
            SetWindowDisplayAffinity(Handle, 0x11); // also not in screenshots
        }

        protected override void OnShown(EventArgs e) { base.OnShown(e); Bounds = _place; } // Windows Forms keeps forms from being very small

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x2E0) return; // WM_DPICHANGED: the size is that of the area
            if (m.Msg == 0x24) { base.WndProc(ref m); Marshal.WriteInt32(m.LParam, 24, 1); Marshal.WriteInt32(m.LParam, 28, 1); return; } // WM_GETMINMAXINFO: may be 4 pixels high
            base.WndProc(ref m);
        }
    }

    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
}

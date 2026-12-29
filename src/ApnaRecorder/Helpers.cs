using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ApnaRecorder;

/// <summary>Lists open application windows the user can record.</summary>
public static class WindowEnumerator
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    public static List<WindowInfo> ListVisibleWindows()
    {
        var result = new List<WindowInfo>();
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd)) return true;
            var sb = new StringBuilder(256);
            GetWindowText(hWnd, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length > 0 && title != "ApnaRecorder")
                result.Add(new WindowInfo(hWnd, title));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public static Size WindowSize(IntPtr hWnd) =>
        GetWindowRect(hWnd, out var r)
            ? new Size(Math.Max(2, r.Right - r.Left), Math.Max(2, r.Bottom - r.Top))
            : new Size(1280, 720);
}

/// <summary>Full-screen overlay: drag to choose the recording area, Esc cancels.</summary>
public sealed class RegionSelectForm : Form
{
    private Point _start;
    private Rectangle _selection;
    private bool _dragging;

    public Rectangle? SelectedArea { get; private set; }

    public RegionSelectForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        Bounds = SystemInformation.VirtualScreen;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Black;
        Opacity = 0.35;
        Cursor = Cursors.Cross;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        _start = e.Location;
        _selection = new Rectangle(e.Location, Size.Empty);
        _dragging = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        _selection = Rectangle.FromLTRB(
            Math.Min(_start.X, e.X), Math.Min(_start.Y, e.Y),
            Math.Max(_start.X, e.X), Math.Max(_start.Y, e.Y));
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _dragging = false;
        if (_selection.Width >= 16 && _selection.Height >= 16)
        {
            // Convert form coordinates to desktop coordinates.
            SelectedArea = new Rectangle(
                Bounds.X + _selection.X, Bounds.Y + _selection.Y,
                _selection.Width, _selection.Height);
            DialogResult = DialogResult.OK;
        }
        else
        {
            DialogResult = DialogResult.Cancel;
        }
        Close();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Color.Red, 2);
        e.Graphics.DrawRectangle(pen, _selection);
        if (_selection.Width > 0)
        {
            var text = $"{_selection.Width} x {_selection.Height}   (Esc = cancel)";
            e.Graphics.DrawString(text, Font, Brushes.White,
                _selection.X, Math.Max(0, _selection.Y - 20));
        }
    }
}

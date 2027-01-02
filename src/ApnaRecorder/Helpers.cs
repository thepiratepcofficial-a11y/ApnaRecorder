using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace ApnaRecorder;

/// <summary>Lists open application windows the user can record.</summary>
public static class WindowEnumerator
{
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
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
            GetWindowThreadProcessId(hWnd, out uint owner);
            if (title.Length > 0 && owner != (uint)Environment.ProcessId)
                result.Add(new WindowInfo(hWnd, title));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out Rect value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

    /// <summary>Places of all windows that can be seen, the front one first. Without the invisible borders Windows puts around them.</summary>
    public static List<Rectangle> VisibleAreas()
    {
        var result = new List<Rectangle>();
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            GetWindowThreadProcessId(hWnd, out uint owner);
            if (owner == (uint)Environment.ProcessId && (GetWindowLong(hWnd, -20) & 0x80) != 0) return true; // our own small panels
            try { if (DwmGetWindowAttribute(hWnd, 14, out int cloaked, sizeof(int)) >= 0 && cloaked != 0) return true; } catch { /* no DWM */ } // sleeping Store apps, other desktops
            Rect r = default;
            try { if (DwmGetWindowAttribute(hWnd, 9, out r, Marshal.SizeOf<Rect>()) < 0) GetWindowRect(hWnd, out r); } catch { GetWindowRect(hWnd, out r); }
            if (r.Right > r.Left && r.Bottom > r.Top) result.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    /// <summary>The visible part of a window on the screen.</summary>
    public static Rectangle WindowBounds(IntPtr hWnd)
    {
        Rect r;
        try { if (DwmGetWindowAttribute(hWnd, 9, out r, Marshal.SizeOf<Rect>()) < 0) GetWindowRect(hWnd, out r); } catch { GetWindowRect(hWnd, out r); }
        return Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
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

    // A still picture of the desktop is the background, so the user sees what is being selected.
    private readonly Bitmap _desktop;

    public Rectangle? SelectedArea { get; private set; }

    public RegionSelectForm()
    {
        FormBorderStyle = FormBorderStyle.None;
        Bounds = SystemInformation.VirtualScreen;
        StartPosition = FormStartPosition.Manual;
        _desktop = new Bitmap(Bounds.Width, Bounds.Height);
        using (var g = Graphics.FromImage(_desktop)) g.CopyFromScreen(Bounds.Location, Point.Empty, Bounds.Size);
        Cursor = Cursors.Cross;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _desktop.Dispose();
        base.Dispose(disposing);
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
        var g = e.Graphics;
        g.DrawImage(_desktop, 0, 0, _desktop.Width, _desktop.Height);
        // Dim everything, then punch the selection back to full brightness
        // by excluding it from the dim layer.
        using (var dim = new SolidBrush(Color.FromArgb(110, Color.Black)))
        {
            if (_selection.Width > 0 && _selection.Height > 0)
            {
                using var region = new Region(ClientRectangle);
                region.Exclude(_selection);
                g.FillRegion(dim, region);
            }
            else
            {
                g.FillRectangle(dim, ClientRectangle);
            }
        }

        using var hintFont = new Font("Segoe UI", 14, FontStyle.Bold);
        var hint = "Drag to select the recording area   ·   Esc = cancel";
        var hintSize = g.MeasureString(hint, hintFont);
        var hintBox = new RectangleF((Width - hintSize.Width) / 2 - 14, 24, hintSize.Width + 28, hintSize.Height + 16);
        using (var back = new SolidBrush(Color.FromArgb(220, 28, 28, 32)))
            g.FillRectangle(back, hintBox);
        g.DrawString(hint, hintFont, Brushes.White, hintBox.X + 14, hintBox.Y + 8);

        if (_selection.Width <= 0 || _selection.Height <= 0) return;
        using var pen = new Pen(Color.FromArgb(255, 110, 40), 3);
        g.DrawRectangle(pen, _selection);
        // Corner handles
        foreach (var corner in new[]
                 {
                     new Point(_selection.Left, _selection.Top), new Point(_selection.Right, _selection.Top),
                     new Point(_selection.Left, _selection.Bottom), new Point(_selection.Right, _selection.Bottom),
                     new Point(_selection.Left + _selection.Width / 2, _selection.Top),
                     new Point(_selection.Left + _selection.Width / 2, _selection.Bottom)
                 })
        {
            g.FillRectangle(Brushes.White, corner.X - 5, corner.Y - 5, 10, 10);
            g.DrawRectangle(pen, corner.X - 5, corner.Y - 5, 10, 10);
        }
        var label = $"{_selection.Width} x {_selection.Height}";
        using var labelFont = new Font("Segoe UI", 12, FontStyle.Bold);
        var labelSize = g.MeasureString(label, labelFont);
        var labelBox = new RectangleF(_selection.Left, _selection.Bottom + 8, labelSize.Width + 20, labelSize.Height + 10);
        using (var back = new SolidBrush(Color.FromArgb(230, 28, 28, 32)))
            g.FillRectangle(back, labelBox);
        g.DrawString(label, labelFont, Brushes.White, labelBox.X + 10, labelBox.Y + 5);
    }
}

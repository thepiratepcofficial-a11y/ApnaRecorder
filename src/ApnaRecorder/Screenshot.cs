using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

public enum ShotKind { FullScreen, Area, Window }

/// <summary>Takes pictures of the screen and saves them as PNG. Works at any time, also while recording.</summary>
public static class Screenshot
{
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "ApnaRecorder");

    /// <summary>The monitor with the mouse, or what the user chooses on a still picture of the screen. Null = cancelled.</summary>
    /// <param name="panels">With the side panel, the drawing tools, the live webcam window and the countdown of ApnaRecorder, as the user sees them.</param>
    public static Bitmap? Take(ShotKind kind, bool panels = false)
    {
        if (kind == ShotKind.FullScreen) return Copy(Screen.FromPoint(Cursor.Position).Bounds, panels);
        using var form = new ShotForm(kind, panels);
        return form.ShowDialog() == DialogResult.OK ? form.TakeResult() : null;
    }

    public static Bitmap Copy(Rectangle area, bool panels = false)
    {
        var picture = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(picture);
        void Copy() => g.CopyFromScreen(area.Location, Point.Empty, area.Size);
        if (!panels) { FloatingPanel.WhileHidden(Copy); return picture; }
        Copy();
        // Windows leaves them out of every picture of the screen, except those the user wants in the video. The side panel is in front of the webcam picture.
        foreach (var panel in Application.OpenForms.OfType<FloatingPanel>().Where(p => p.Visible && p is not NotePanel && (p is CameraWindow || !FloatingPanel.InVideo) && p.Bounds.IntersectsWith(area)).OrderBy(p => p is CameraWindow ? 0 : 1).ToList())
            panel.PaintInto(g, new Point(panel.Left - area.Left, panel.Top - area.Top));
        if (!FloatingPanel.InVideo && Countdown.Current is { } count) count.PaintInto(g, new Point(count.Left - area.Left, count.Top - area.Top));
        return picture;
    }

    /// <summary>Saves under a name with date and time. Returns the file.</summary>
    public static string Save(Bitmap picture, string folder)
    {
        Directory.CreateDirectory(folder);
        string name = $"Screenshot {DateTime.Now:yyyy-MM-dd_HH-mm-ss}", file = Path.Combine(folder, name + ".png");
        for (int i = 2; File.Exists(file); i++) file = Path.Combine(folder, $"{name} ({i}).png");
        picture.Save(file, ImageFormat.Png);
        return file;
    }
}

/// <summary>
/// A still picture of all monitors, on which an area is drawn or a window is clicked. It is not in a running recording.
/// Esc or the right mouse button cancels.
/// </summary>
public sealed class ShotForm : Form
{
    private readonly ShotKind _kind;
    private readonly Bitmap _desktop;
    private readonly List<Rectangle> _windows = new(); // the front one first, in the coordinates of this form
    private Rectangle _chosen;
    private Point _start;
    private bool _dragging;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    public ShotForm(ShotKind kind, bool panels = false)
    {
        _kind = kind;
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        Bounds = SystemInformation.VirtualScreen;
        Cursor = kind == ShotKind.Window ? Cursors.Hand : Cursors.Cross;
        if (kind == ShotKind.Window)
            foreach (var window in WindowEnumerator.VisibleAreas())
            {
                var area = Rectangle.Intersect(window, Bounds);
                if (area.Width < 40 || area.Height < 30) continue;
                area.Offset(-Bounds.X, -Bounds.Y);
                _windows.Add(area);
            }
        _desktop = Screenshot.Copy(Bounds, panels);
        if (kind == ShotKind.Window) _chosen = WindowAt(new Point(Cursor.Position.X - Bounds.X, Cursor.Position.Y - Bounds.Y));
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, 0x11);
    }

    protected override void OnShown(EventArgs e) { base.OnShown(e); Activate(); }

    /// <summary>The chosen part, taken from the still picture, so it is exactly what was seen.</summary>
    public Bitmap TakeResult() => _desktop.Clone(_chosen, _desktop.PixelFormat);

    private Rectangle WindowAt(Point p) => _windows.FirstOrDefault(w => w.Contains(p));

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Right) { DialogResult = DialogResult.Cancel; return; }
        if (e.Button != MouseButtons.Left) return;
        if (_kind == ShotKind.Window)
        {
            _chosen = WindowAt(e.Location);
            if (!_chosen.IsEmpty) DialogResult = DialogResult.OK;
            return;
        }
        (_start, _dragging, _chosen) = (e.Location, true, Rectangle.Empty);
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var before = _chosen;
        if (_kind == ShotKind.Window) _chosen = WindowAt(e.Location);
        else if (_dragging) _chosen = Rectangle.Intersect(ClientRectangle, Rectangle.FromLTRB(Math.Min(_start.X, e.X), Math.Min(_start.Y, e.Y), Math.Max(_start.X, e.X), Math.Max(_start.Y, e.Y)));
        if (before == _chosen) return;
        // Only what changed, so it stays quick on large and several monitors.
        foreach (var r in new[] { before, _chosen }) Invalidate(Rectangle.FromLTRB(r.Left - 6, r.Top - 6, Math.Max(r.Right, r.Left + 160) + 6, r.Bottom + 44));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        if (_chosen.Width >= 4 && _chosen.Height >= 4) DialogResult = DialogResult.OK;
    }

    protected override void OnKeyDown(KeyEventArgs e) { if (e.KeyCode == Keys.Escape) DialogResult = DialogResult.Cancel; }

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var part = e.ClipRectangle;
        g.DrawImage(_desktop, part, part, GraphicsUnit.Pixel);
        using (var dim = new SolidBrush(Color.FromArgb(110, Color.Black)))
        using (var around = new Region(part))
        {
            around.Exclude(_chosen);
            g.FillRegion(dim, around);
        }
        using var font = new Font("Segoe UI", 12, FontStyle.Bold);
        // The hint is on the main monitor, not on the border between two.
        var main = Screen.PrimaryScreen!.Bounds;
        string hint = _kind == ShotKind.Window ? "Click a window   ·   Esc = cancel" : "Drag over the part you want   ·   Esc = cancel";
        var size = g.MeasureString(hint, font);
        var box = new RectangleF(main.X - Bounds.X + (main.Width - size.Width) / 2 - 14, main.Y - Bounds.Y + 24, size.Width + 28, size.Height + 14);
        using var back = new SolidBrush(Color.FromArgb(225, 28, 28, 32));
        if (!_dragging) { g.FillRectangle(back, box); g.DrawString(hint, font, Brushes.White, box.X + 14, box.Y + 7); }
        if (_chosen.IsEmpty) return;
        using var pen = new Pen(Color.FromArgb(255, 196, 0), 3);
        g.DrawRectangle(pen, _chosen);
        string text = $"{_chosen.Width} x {_chosen.Height}";
        var label = g.MeasureString(text, font);
        float y = _chosen.Bottom + 8 + label.Height > Height ? _chosen.Bottom - label.Height - 8 : _chosen.Bottom + 8;
        g.FillRectangle(back, _chosen.Left, y, label.Width + 12, label.Height + 4);
        g.DrawString(text, font, Brushes.White, _chosen.Left + 6, y + 2);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _desktop.Dispose();
        base.Dispose(disposing);
    }
}

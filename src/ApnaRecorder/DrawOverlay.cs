using System.Drawing;

namespace ApnaRecorder;

/// <summary>
/// On-screen drawing for tutorials: pen, line, rectangle and circle in
/// bright colours, drawn on a transparent overlay that the recording
/// captures (like the annotation tools in the reference screenshots).
/// Esc or the Exit button leaves drawing mode; drawings stay until cleared.
/// </summary>
public sealed class DrawOverlay : Form
{
    private enum Tool { Pen, Line, Rectangle, Circle }

    private readonly List<(Tool Tool, Color Color, int Width, List<Point> Points)> _shapes = new();
    private List<Point>? _current;
    private Tool _tool = Tool.Pen;
    private Color _color = Color.Red;
    private int _width = 4;

    private readonly Panel _palette = new()
    {
        BackColor = Color.FromArgb(28, 28, 32),
        Width = 300,
        Height = 44
    };

    public DrawOverlay()
    {
        FormBorderStyle = FormBorderStyle.None;
        Bounds = SystemInformation.VirtualScreen;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.Magenta;
        TransparencyKey = Color.Magenta;
        TopMost = true;
        ShowInTaskbar = false;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        KeyPreview = true;

        BuildPalette();
        _palette.Location = new Point(16, 16);
        Controls.Add(_palette);

        MouseDown += (_, e) =>
        {
            if (_palette.Bounds.Contains(e.Location)) return;
            _current = new List<Point> { e.Location };
        };
        MouseMove += (_, e) =>
        {
            if (_current == null) return;
            if (_tool == Tool.Pen) _current.Add(e.Location);
            else if (_current.Count == 1) _current.Add(e.Location);
            else _current[1] = e.Location;
            Invalidate();
        };
        MouseUp += (_, _) =>
        {
            if (_current is { Count: > 1 })
                _shapes.Add((_tool, _color, _width, _current));
            _current = null;
            Invalidate();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Escape) Close();
            if (e.KeyCode == Keys.Z && e.Control && _shapes.Count > 0)
            {
                _shapes.RemoveAt(_shapes.Count - 1);
                Invalidate();
            }
        };
    }

    private void BuildPalette()
    {
        int x = 6;
        Button Make(string text, int w, Action click)
        {
            var b = new Button
            {
                Text = text, Width = w, Height = 32, Left = x, Top = 6,
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(45, 45, 50),
                ForeColor = Color.White, Font = new Font("Segoe UI", 9, FontStyle.Bold)
            };
            b.Click += (_, _) => click();
            _palette.Controls.Add(b);
            x += w + 4;
            return b;
        }
        foreach (var (name, tool) in new[] { ("Pen", Tool.Pen), ("Line", Tool.Line),
                                             ("Box", Tool.Rectangle), ("Oval", Tool.Circle) })
            Make(name, 44, () => _tool = tool);
        foreach (var color in new[] { Color.Red, Color.Yellow, Color.LimeGreen, Color.DeepSkyBlue, Color.White })
        {
            var c = color;
            var swatch = Make("", 24, () => _color = c);
            swatch.BackColor = c;
        }
        Make("Undo", 48, () =>
        {
            if (_shapes.Count > 0) _shapes.RemoveAt(_shapes.Count - 1);
            Invalidate();
        });
        Make("Clear", 48, () => { _shapes.Clear(); Invalidate(); });
        Make("Exit ✕", 56, Close);
        _palette.Width = x + 4;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        foreach (var shape in _shapes)
            DrawShape(e.Graphics, shape.Tool, shape.Color, shape.Width, shape.Points);
        if (_current is { Count: > 1 })
            DrawShape(e.Graphics, _tool, _color, _width, _current);
    }

    private static void DrawShape(Graphics g, Tool tool, Color color, int width, List<Point> points)
    {
        using var pen = new Pen(color, width)
        {
            StartCap = System.Drawing.Drawing2D.LineCap.Round,
            EndCap = System.Drawing.Drawing2D.LineCap.Round,
            LineJoin = System.Drawing.Drawing2D.LineJoin.Round
        };
        switch (tool)
        {
            case Tool.Pen:
                if (points.Count > 1) g.DrawLines(pen, points.ToArray());
                break;
            case Tool.Line:
                g.DrawLine(pen, points[0], points[^1]);
                break;
            case Tool.Rectangle:
            case Tool.Circle:
                var rect = Rectangle.FromLTRB(
                    Math.Min(points[0].X, points[^1].X), Math.Min(points[0].Y, points[^1].Y),
                    Math.Max(points[0].X, points[^1].X), Math.Max(points[0].Y, points[^1].Y));
                if (tool == Tool.Rectangle) g.DrawRectangle(pen, rect);
                else g.DrawEllipse(pen, rect);
                break;
        }
    }
}

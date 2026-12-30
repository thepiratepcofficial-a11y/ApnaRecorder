using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace ApnaRecorder;

public enum DrawTool { Pen, Marker, Line, Arrow, Box, Oval, Text, Eraser }

/// <summary>
/// The drawing itself, without any window: a list of strokes painted onto a
/// bitmap. Finished strokes are kept in a second bitmap, so while the mouse
/// moves only the small area around the current stroke is painted again.
/// </summary>
public sealed class DrawBoard : IDisposable
{
    private sealed class Item
    {
        public DrawTool Tool;
        public Color Color;
        public float Width;
        public string Text = "";
        public readonly List<Point> Points = new();
    }

    // Almost invisible instead of empty: Windows sends mouse clicks through empty pixels.
    private static readonly Color Blank = Color.FromArgb(1, 0, 0, 0);

    private readonly Bitmap _target, _finished;
    private readonly List<Item> _items = new();
    private Item? _current;
    private Rectangle _currentBounds;

    public DrawTool Tool { get; set; } = DrawTool.Pen;
    public Color Color { get; set; } = Color.Red;

    /// <summary>1 (thin) to 4 (very thick).</summary>
    public int Thickness { get; set; } = 2;

    public bool IsTyping => _current is { Tool: DrawTool.Text };
    public bool IsEmpty => _items.Count == 0 && _current == null;

    public DrawBoard(Bitmap target)
    {
        _target = target;
        _finished = new Bitmap(target.Width, target.Height, target.PixelFormat);
        RepaintAll();
    }

    private Rectangle Everything => new(0, 0, _target.Width, _target.Height);

    private float WidthFor(DrawTool tool) => tool switch
    {
        DrawTool.Marker => 10 + Thickness * 6,
        DrawTool.Eraser => 10 + Thickness * 12,
        DrawTool.Text => 12 + Thickness * 8, // letter height
        _ => new[] { 2f, 4f, 8f, 14f }[Math.Clamp(Thickness, 1, 4) - 1]
    };

    // Every method returns the area that changed and must be shown again.

    public Rectangle Begin(Point p)
    {
        var changed = Finish(); // a text still being typed
        _current = new Item
        {
            Tool = Tool,
            Width = WidthFor(Tool),
            Color = Tool == DrawTool.Marker ? Color.FromArgb(110, Color) : Color
        };
        _current.Points.Add(p);
        return Union(changed, RepaintCurrent());
    }

    public Rectangle MoveTo(Point p)
    {
        if (_current == null || _current.Tool == DrawTool.Text) return Rectangle.Empty;
        var points = _current.Points;
        if (_current.Tool is DrawTool.Pen or DrawTool.Marker or DrawTool.Eraser)
        {
            if (points[^1] == p) return Rectangle.Empty;
            points.Add(p);
        }
        else if (points.Count == 1) points.Add(p);
        else points[1] = p;
        return RepaintCurrent();
    }

    /// <summary>Mouse released: keeps the stroke. Text stays open until <see cref="Finish"/>.</summary>
    public Rectangle EndStroke() => IsTyping ? Rectangle.Empty : Finish();

    public Rectangle Type(char c)
    {
        if (!IsTyping) return Rectangle.Empty;
        if (c == '\b') { if (_current!.Text.Length > 0) _current.Text = _current.Text[..^1]; }
        else if (c == '\n') _current!.Text += "\n";
        else if (!char.IsControl(c)) _current!.Text += c;
        return RepaintCurrent();
    }

    public Rectangle Finish()
    {
        if (_current == null) return Rectangle.Empty;
        var item = _current;
        var area = _currentBounds;
        _current = null;
        _currentBounds = Rectangle.Empty;
        bool keep = item.Tool switch
        {
            DrawTool.Text => item.Text.Trim().Length > 0,
            DrawTool.Pen or DrawTool.Marker or DrawTool.Eraser => true, // a single click makes a dot
            _ => item.Points.Count > 1
        };
        if (keep)
        {
            _items.Add(item);
            using var g = Graphics.FromImage(_finished);
            Paint(g, item, typing: false);
        }
        CopyFinished(area);
        return area;
    }

    public Rectangle Undo()
    {
        if (_current != null) { _current = null; _currentBounds = Rectangle.Empty; }
        else if (_items.Count > 0) _items.RemoveAt(_items.Count - 1);
        else return Rectangle.Empty;
        return RepaintAll();
    }

    public Rectangle Clear()
    {
        _items.Clear();
        _current = null;
        _currentBounds = Rectangle.Empty;
        return RepaintAll();
    }

    private Rectangle RepaintAll()
    {
        using (var g = Graphics.FromImage(_finished))
        {
            g.Clear(Blank);
            foreach (var item in _items) Paint(g, item, typing: false);
        }
        CopyFinished(Everything);
        return Everything;
    }

    private Rectangle RepaintCurrent()
    {
        var bounds = BoundsOf(_current!);
        var changed = Rectangle.Intersect(Union(_currentBounds, bounds), Everything);
        _currentBounds = Rectangle.Intersect(bounds, Everything);
        if (changed.IsEmpty) return changed;
        CopyFinished(changed);
        using var g = Graphics.FromImage(_target);
        g.SetClip(changed);
        Paint(g, _current!, typing: true);
        return changed;
    }

    private void CopyFinished(Rectangle area)
    {
        if (area.IsEmpty) return;
        using var g = Graphics.FromImage(_target);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(_finished, area, area, GraphicsUnit.Pixel);
    }

    private static Rectangle Union(Rectangle a, Rectangle b) =>
        a.IsEmpty ? b : b.IsEmpty ? a : Rectangle.Union(a, b);

    private Rectangle BoundsOf(Item item)
    {
        if (item.Tool == DrawTool.Text)
        {
            using var g = Graphics.FromImage(_finished);
            using var font = FontFor(item);
            var size = g.MeasureString(item.Text + "||", font);
            return Rectangle.Inflate(new Rectangle(item.Points[0], Size.Ceiling(size)), 12, 12);
        }
        int left = item.Points.Min(p => p.X), right = item.Points.Max(p => p.X);
        int top = item.Points.Min(p => p.Y), bottom = item.Points.Max(p => p.Y);
        int extra = (int)(item.Tool == DrawTool.Arrow ? ArrowHead(item.Width) : item.Width) + 4;
        return Rectangle.Inflate(Rectangle.FromLTRB(left, top, right + 1, bottom + 1), extra, extra);
    }

    private static Font FontFor(Item item) => new("Segoe UI", item.Width, FontStyle.Bold, GraphicsUnit.Pixel);
    private static float ArrowHead(float width) => 10 + width * 3.2f;

    private static void Paint(Graphics g, Item item, bool typing)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;
        g.CompositingMode = item.Tool == DrawTool.Eraser ? CompositingMode.SourceCopy : CompositingMode.SourceOver;
        using var pen = new Pen(item.Tool == DrawTool.Eraser ? Blank : item.Color, item.Width)
        {
            StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round
        };
        Point a = item.Points[0], b = item.Points[^1];
        switch (item.Tool)
        {
            case DrawTool.Pen:
            case DrawTool.Marker:
            case DrawTool.Eraser:
                if (item.Points.Count == 1) g.DrawLine(pen, a.X, a.Y, a.X + 0.1f, a.Y);
                else g.DrawLines(pen, item.Points.ToArray()); // one path: a marker does not darken itself
                break;
            case DrawTool.Line:
                if (a != b) g.DrawLine(pen, a, b);
                break;
            case DrawTool.Arrow:
                DrawArrow(g, pen, a, b);
                break;
            case DrawTool.Box:
            case DrawTool.Oval:
                var rect = Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
                if (rect.Width < 1 && rect.Height < 1) break;
                if (item.Tool == DrawTool.Box) g.DrawRectangle(pen, rect);
                else g.DrawEllipse(pen, rect);
                break;
            case DrawTool.Text:
                using (var font = FontFor(item))
                using (var shadow = new SolidBrush(Color.FromArgb(150, item.Color.GetBrightness() > 0.35 ? Color.Black : Color.White)))
                using (var brush = new SolidBrush(item.Color))
                {
                    var text = item.Text + (typing ? "|" : "");
                    g.DrawString(text, font, shadow, a.X + 2, a.Y + 2); // readable on any background
                    g.DrawString(text, font, brush, a.X, a.Y);
                }
                break;
        }
    }

    private static void DrawArrow(Graphics g, Pen pen, Point from, Point to)
    {
        double dx = to.X - from.X, dy = to.Y - from.Y, length = Math.Sqrt(dx * dx + dy * dy);
        if (length < 3) return;
        float head = (float)Math.Min(ArrowHead(pen.Width), length);
        float ux = (float)(dx / length), uy = (float)(dy / length);
        var neck = new PointF(to.X - ux * head, to.Y - uy * head);
        float half = head * 0.45f;
        // The line ends inside the head, so its round end does not stick out of the tip.
        g.DrawLine(pen, from, new PointF(to.X - ux * head * 0.8f, to.Y - uy * head * 0.8f));
        using var brush = new SolidBrush(pen.Color);
        g.FillPolygon(brush, new[]
        {
            new PointF(to.X, to.Y),
            new PointF(neck.X - uy * half, neck.Y + ux * half),
            new PointF(neck.X + uy * half, neck.Y - ux * half)
        });
    }

    public void Dispose() => _finished.Dispose();
}

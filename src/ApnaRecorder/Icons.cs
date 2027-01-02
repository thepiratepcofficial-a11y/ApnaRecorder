using System.Drawing.Drawing2D;
using System.Globalization;

namespace ApnaRecorder;

/// <summary>
/// The own icons of the app, drawn as lines, so they are sharp at every scaling and need no icon font. Each is a few shapes on a field of
/// 24 x 24: O = circle, R = rectangle with round corners, everything else as in an SVG path. ! = filled, * = thick line.
/// </summary>
public static class Icons
{
    private static readonly Dictionary<string, string> Shapes = new()
    {
        ["area"] = "M4 4h4M12 4h3M20 4v3M20 11v3M4 8v4M4 16v4h4M12 20h3|!R14 14 7 7 1",
        ["blur"] = "M4 7h16M6 12h12M8 17h8",
        ["cam"] = "R3 6 13 12 2|M16 10.5l5-3v9l-5-3",
        ["check"] = "M5 12.5l4.5 4.5L19 7",
        ["chip"] = "R6 6 12 12 2|M9 2v4M15 2v4M9 18v4M15 18v4M2 9h4M2 15h4M18 9h4M18 15h4",
        ["copy"] = "R8 8 12 12 2|M16 8V5a1 1 0 0 0-1-1H5a1 1 0 0 0-1 1v10a1 1 0 0 0 1 1h3",
        ["cutpart"] = "M7 4H4v16h3M17 4h3v16h-3M9.5 9.5l5 5M14.5 9.5l-5 5",
        ["draw"] = "M4 20l1-4L16 5l3 3L8 19zM14 7l3 3",
        ["edit"] = "O6 6 2.5|O6 18 2.5|M8.2 7.5L20 17M8.2 16.5L20 7",
        ["export"] = "M12 15V4M8 8l4-4 4 4M5 14v5h14v-5",
        ["fit"] = "M3 12h18M7 8l-4 4 4 4M17 8l4 4-4 4",
        ["folder"] = "M3 7a2 2 0 0 1 2-2h4l2 2.5h8a2 2 0 0 1 2 2V17a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z",
        ["freeze"] = "M12 3v18M4.2 7.5l15.6 9M19.8 7.5l-15.6 9",
        ["from"] = "M9 4H5v16h4M12 12h8M16 8l4 4-4 4",
        ["full"] = "M4 9V4h5M15 4h5v5M20 15v5h-5M9 20H4v-5",
        ["group"] = "R4 4 10 10 1.5|R10 10 10 10 1.5",
        ["keep"] = "M7 4H4v16h3M17 4h3v16h-3|*M8 12h8",
        ["layers"] = "R3 5 18 14 2|!R12 11 7 6 1",
        ["mic"] = "R9 3 6 11 3|M5 11a7 7 0 0 0 14 0M12 18v3",
        ["mon"] = "R3 4 18 12 2|M9 20h6M12 16v4",
        ["mons"] = "R2 6 11 8 1.5|R15 6 7 8 1.5|M5 18h5M16.5 18h4",
        ["music"] = "M9 18V6l10-2v12|O6.5 18 2.5|O16.5 16 2.5",
        ["pause"] = "*M8 5v14M16 5v14",
        ["play"] = "!M8 5v14l11-7z",
        ["plus"] = "M12 5v14M5 12h14",
        ["rec"] = "O12 12 9|!O12 12 3.5",
        ["redo"] = "M15 7l5 5-5 5M20 12H10a6 6 0 0 0-6 6",
        ["refresh"] = "M19 8a8 8 0 1 0 1 6M20 4v5h-5",
        ["report"] = "M6 3h8l4 4v14H6zM14 3v4h4M9 12h6M9 16h6",
        ["save"] = "M12 15V4M8 8l4-4 4 4M5 14v5h14v-5",
        ["settings"] = "M4 7h10M18 7h2M4 17h2M10 17h10|O16 7 2|O8 17 2",
        ["shot"] = "M4 8V5a1 1 0 0 1 1-1h3M16 4h3a1 1 0 0 1 1 1v3M20 16v3a1 1 0 0 1-1 1h-3M8 20H5a1 1 0 0 1-1-1v-3|O12 12 3",
        ["sound"] = "R9 3 6 11 3|M5 11a7 7 0 0 0 14 0M12 18v3",
        ["speaker"] = "M4 9v6h4l5 4V5L8 9zM16.5 8.5a5 5 0 0 1 0 7M19 6a8.5 8.5 0 0 1 0 12",
        ["star"] = "M12 3.5l2.6 5.5 6 .8-4.4 4.1 1.1 5.9L12 17l-5.3 2.8 1.1-5.9L3.4 9.8l6-.8z",
        ["stop"] = "!R6 6 12 12 1.5",
        ["text"] = "M5 6V4h14v2M12 4v16M9 20h6",
        ["tmpl"] = "R3 4 18 7 1.5|R3 14 8 6 1.5|R14 14 7 6 1.5",
        ["to"] = "M15 4h4v16h-4M12 12H4M8 8l-4 4 4 4",
        ["trans"] = "R3 5 18 14 2|M12 5v14M15 9l3 3-3 3",
        ["trash"] = "M4 7h16M9 7V4h6v3M6 7l1 13h10l1-13M10 11v5M14 11v5",
        ["undo"] = "M9 7L4 12l5 5M4 12h10a6 6 0 0 1 6 6",
        ["ungroup"] = "R3 3 8 8 1.5|R13 13 8 8 1.5",
        ["videos"] = "R3 5 18 14 2|!M10 9.5v5l4.5-2.5z",
        ["win"] = "R3 4 18 16 2|M3 9h18M6.5 6.5h.01M9.5 6.5h.01",
        ["zoom"] = "O10.5 10.5 6.5|M15.5 15.5L21 21M10.5 7.5v6M7.5 10.5h6",
        ["mouse"] = "M6 3l12 9.5-5.4 1 3 5.8-2.8 1.4-2.9-5.9L6 18.5z",
        ["zoomin"] = "O10.5 10.5 6.5|M15.5 15.5L21 21M10.5 7.5v6M7.5 10.5h6|M8 11h6M11 8v6",
        ["zoomout"] = "O10.5 10.5 6.5|M15.5 15.5L21 21M10.5 7.5v6M7.5 10.5h6|M8 11h6",
    };

    private static readonly Dictionary<string, List<(GraphicsPath Path, bool Filled, bool Thick)>> Ready = new();

    public static void Draw(Graphics g, string name, RectangleF area, Color color, float line = 1.8f)
    {
        if (!Ready.TryGetValue(name, out var parts))
            Ready[name] = parts = Shapes.TryGetValue(name, out var text) ? text.Split('|').Select(Read).ToList() : new();
        var before = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(area.X, area.Y);
        g.ScaleTransform(area.Width / 24, area.Height / 24);
        using var brush = new SolidBrush(color);
        foreach (var (path, filled, thick) in parts)
        {
            using var pen = new Pen(color, thick ? 3 : line) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
            if (filled) g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
        g.Restore(before);
    }

    private static (GraphicsPath, bool, bool) Read(string text)
    {
        bool filled = text.StartsWith('!');
        if (filled) text = text[1..];
        bool thick = text.StartsWith('*');
        if (thick) text = text[1..];
        var path = new GraphicsPath();
        if (text[0] is 'O' or 'R')
        {
            var n = text[1..].Split(' ').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
            if (text[0] == 'O') path.AddEllipse(n[0] - n[2], n[1] - n[2], n[2] * 2, n[2] * 2);
            else Ui.AddRound(path, new RectangleF(n[0], n[1], n[2], n[3]), n[4]);
            return (path, filled, thick);
        }
        int at = 0;
        char step = 'M';
        PointF now = default, first = default;
        void Space() { while (at < text.Length && text[at] is ' ' or ',') at++; }
        bool More() { Space(); return at < text.Length && !char.IsLetter(text[at]); }
        float Number()
        {
            Space();
            int from = at;
            if (text[at] is '-' or '+') at++;
            bool dot = false;
            while (at < text.Length && (char.IsDigit(text[at]) || text[at] == '.' && !dot)) { dot |= text[at] == '.'; at++; }
            return float.Parse(text[from..at], NumberStyles.Float, CultureInfo.InvariantCulture);
        }
        float Flag() { Space(); return text[at++] - '0'; } // the two switches of an arc may stand without a space
        void To(PointF p) { path.AddLine(now, p); now = p; }
        while (true)
        {
            Space();
            if (at >= text.Length) break;
            if (char.IsLetter(text[at])) step = text[at++];
            bool near = char.IsLower(step);
            PointF Point() { float x = Number(), y = Number(); return near ? new PointF(now.X + x, now.Y + y) : new PointF(x, y); }
            switch (char.ToUpperInvariant(step))
            {
                case 'M': path.StartFigure(); now = first = Point(); step = near ? 'l' : 'L'; break;
                case 'L': To(Point()); break;
                case 'H': { float x = Number(); To(new PointF(near ? now.X + x : x, now.Y)); break; }
                case 'V': { float y = Number(); To(new PointF(now.X, near ? now.Y + y : y)); break; }
                case 'Z': path.CloseFigure(); now = first; path.StartFigure(); break;
                case 'A': { float rx = Number(), ry = Number(); Number(); bool big = Flag() == 1, right = Flag() == 1; Arc(path, now, now = Point(), rx, ry, big, right); break; }
                default: return (path, filled, thick);
            }
            if (!More() && at >= text.Length) break;
        }
        return (path, filled, thick);
    }

    /// <summary>An arc as SVG describes it: from here to there on an ellipse of this size.</summary>
    private static void Arc(GraphicsPath path, PointF from, PointF to, float rx, float ry, bool big, bool right)
    {
        double x = (from.X - to.X) / 2.0, y = (from.Y - to.Y) / 2.0;
        double size = x * x / (rx * rx) + y * y / (ry * ry);
        if (size > 1) { float more = (float)Math.Sqrt(size); rx *= more; ry *= more; size = 1; }
        double k = size <= 0 ? 0 : Math.Sqrt(Math.Max(0, 1 / size - 1)) * (big == right ? -1 : 1);
        double cx = k * rx * y / ry, cy = -k * ry * x / rx;
        double a1 = Math.Atan2((y - cy) / ry, (x - cx) / rx), a2 = Math.Atan2((-y - cy) / ry, (-x - cx) / rx), sweep = a2 - a1;
        if (right && sweep < 0) sweep += 2 * Math.PI;
        if (!right && sweep > 0) sweep -= 2 * Math.PI;
        cx += (from.X + to.X) / 2.0;
        cy += (from.Y + to.Y) / 2.0;
        path.AddArc((float)cx - rx, (float)cy - ry, rx * 2, ry * 2, (float)(a1 * 180 / Math.PI), (float)(sweep * 180 / Math.PI));
    }
}

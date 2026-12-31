using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;

namespace ApnaRecorder;

/// <summary>
/// Paints text, stickers and pictures for the editor. Windows does the writing, so every language
/// works, Urdu included. Preview and export use the same pictures, only in different sizes.
/// </summary>
public static class EditorDraw
{
    /// <summary>The picture of an item at full opacity. Null for videos and empty text.</summary>
    public static Bitmap? Render(Overlay o, Size canvas) => o.Kind switch
    {
        OverlayKind.Text => Text(o, canvas),
        OverlayKind.Shape => Shape(o, canvas),
        OverlayKind.Image => Image(o, canvas),
        _ => null
    };

    /// <summary>Two items with the same key have the same picture.</summary>
    public static Overlay PictureKey(Overlay o) => o with
    { Id = Guid.Empty, Group = Guid.Empty, Start = 0, Length = 0, X = 0, Y = 0, Opacity = 1, FadeIn = 0, FadeOut = 0, Motion = TextMotion.None };

    /// <summary>Top left corner of the picture at this moment (movement included), in canvas pixels.</summary>
    public static PointF Place(Overlay o, SizeF picture, SizeF canvas, double time)
    {
        double x = o.X * canvas.Width - picture.Width / 2, y = o.Y * canvas.Height - picture.Height / 2, t = time - o.Start;
        if (o.Kind == OverlayKind.Text && picture.Width <= canvas.Width) x = Math.Clamp(x, 0, canvas.Width - picture.Width); // text stays readable in every shape
        if (o.Motion == TextMotion.Credits) y = canvas.Height - (canvas.Height + picture.Height) * t / Math.Max(0.1, o.Length);
        else if (o.Motion == TextMotion.SlideIn && t < SlideSeconds) x -= (x + picture.Width) * Math.Pow(1 - t / SlideSeconds, 3);
        return new PointF((float)x, (float)y);
    }

    public const double SlideSeconds = 0.5;

    /// <summary>Opacity at this moment, fades included.</summary>
    public static double OpacityAt(Overlay o, double time)
    {
        double t = time - o.Start, left = o.End - time, value = o.Opacity;
        if (o.FadeIn > 0) value *= Math.Clamp(t / o.FadeIn, 0, 1);
        if (o.FadeOut > 0) value *= Math.Clamp(left / o.FadeOut, 0, 1);
        return value;
    }

    private static Bitmap? Text(Overlay o, Size canvas)
    {
        if (string.IsNullOrWhiteSpace(o.Text)) return null;
        float pixels = (float)Math.Max(4, o.Size * Math.Min(canvas.Width, canvas.Height)), edge = pixels * (o.Box.A > 0 ? 0.35f : 0.18f);
        using var family = Family(o.Font);
        var style = o.Bold && family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular : FontStyle.Bold;
        using var font = new Font(family, pixels, style, GraphicsUnit.Pixel);
        using var format = new StringFormat(StringFormat.GenericTypographic) { Alignment = o.Align, FormatFlags = StringFormatFlags.NoClip };
        // "Near" means right in right-to-left writing, so Urdu text on "left" has to be asked for as "far".
        if (IsRightToLeft(o.Text))
        {
            format.FormatFlags |= StringFormatFlags.DirectionRightToLeft;
            if (o.Align != StringAlignment.Center) format.Alignment = o.Align == StringAlignment.Near ? StringAlignment.Far : StringAlignment.Near;
        }
        float line = (float)Math.Max(pixels, o.Width * canvas.Width);
        SizeF size;
        using (var probe = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(probe))
        {
            g.TextRenderingHint = TextRenderingHint.AntiAlias;
            size = g.MeasureString(o.Text, font, new SizeF(line, 100000), format);
        }
        int w = (int)Math.Ceiling(Math.Min(size.Width, line) + pixels * 0.2f + 2 * edge), h = (int)Math.Ceiling(Math.Min(size.Height, 8 * canvas.Height) + 2 * edge);
        var picture = new Bitmap(CaptureCommand.Even(w + 1), CaptureCommand.Even(h + 1), PixelFormat.Format32bppArgb);
        picture.SetResolution(96, 96);
        using (var g = Graphics.FromImage(picture))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            if (o.Box.A > 0)
                using (var back = new SolidBrush(o.Box))
                using (var path = Rounded(new RectangleF(0, 0, picture.Width, picture.Height), pixels * 0.18f)) g.FillPath(back, path);
            using var letters = new GraphicsPath();
            letters.AddString(o.Text, family, (int)style, pixels, new RectangleF(edge, edge, picture.Width - 2 * edge, picture.Height), format);
            if (o.Outline)
                using (var pen = new Pen(Color.FromArgb(230, 0, 0, 0), Math.Max(1.5f, pixels * 0.13f)) { LineJoin = LineJoin.Round }) g.DrawPath(pen, letters);
            using var brush = new SolidBrush(o.Colour);
            g.FillPath(brush, letters);
        }
        return picture;
    }

    private static FontFamily Family(string name)
    {
        try { return new FontFamily(name); } catch (ArgumentException) { return new FontFamily(GenericFontFamilies.SansSerif); }
    }

    private static bool IsRightToLeft(string text) => text.Any(c => c is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFC');

    private static Bitmap? Image(Overlay o, Size canvas)
    {
        if (!File.Exists(o.File)) return null;
        // Read into memory first, or the file would stay locked while the editor is open.
        using var data = new MemoryStream(File.ReadAllBytes(o.File));
        using var source = new Bitmap(data);
        var part = new Rectangle(0, 0, source.Width, source.Height);
        if (EditorShape.IsEqualSided(o))
        {
            int side = Math.Min(source.Width, source.Height);
            part = new Rectangle((source.Width - side) / 2, (source.Height - side) / 2, side, side);
        }
        int w = Math.Max(2, (int)Math.Round(o.Width * canvas.Width)), h = Math.Max(2, (int)Math.Round(w * (double)part.Height / part.Width));
        var picture = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        picture.SetResolution(96, 96);
        using (var g = Graphics.FromImage(picture))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var clean = new ImageAttributes();
            clean.SetWrapMode(WrapMode.TileFlipXY); // no pale line around the picture
            g.DrawImage(source, new Rectangle(0, 0, w, h), part.X, part.Y, part.Width, part.Height, GraphicsUnit.Pixel, clean);
        }
        return EditorShape.IsPlain(o) ? picture : Shaped(picture, o, canvas);
    }

    /// <summary>Cuts the picture to its outline and adds border and shadow.</summary>
    private static Bitmap Shaped(Bitmap picture, Overlay o, Size canvas)
    {
        int w = picture.Width, h = picture.Height;
        if (o.Mask is OverlayMask.Rounded or OverlayMask.Circle or OverlayMask.Oval)
        {
            var mask = EditorShape.Mask(o, w, h);
            var data = picture.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var line = new byte[w * 4];
            for (int y = 0; y < h; y++)
            {
                System.Runtime.InteropServices.Marshal.Copy(data.Scan0 + y * data.Stride, line, 0, line.Length);
                for (int x = 0; x < w; x++) line[x * 4 + 3] = (byte)(line[x * 4 + 3] * mask[y * w + x] / 255);
                System.Runtime.InteropServices.Marshal.Copy(line, 0, data.Scan0 + y * data.Stride, line.Length);
            }
            picture.UnlockBits(data);
        }
        if (EditorShape.Frame(o, w, h, canvas) is not { } frame) return picture;
        using var edge = new Bitmap(frame.W, frame.H, PixelFormat.Format32bppArgb);
        edge.SetResolution(96, 96);
        var bits = edge.LockBits(new Rectangle(0, 0, frame.W, frame.H), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        for (int y = 0; y < frame.H; y++) System.Runtime.InteropServices.Marshal.Copy(frame.Data, y * frame.W * 4, bits.Scan0 + y * bits.Stride, frame.W * 4);
        edge.UnlockBits(bits);
        var result = new Bitmap(frame.W, frame.H, PixelFormat.Format32bppArgb);
        result.SetResolution(96, 96);
        using (var g = Graphics.FromImage(result))
        {
            g.DrawImage(picture, new Rectangle((frame.W - w) / 2, (frame.H - h) / 2, w, h));
            g.DrawImage(edge, new Rectangle(0, 0, frame.W, frame.H));
        }
        picture.Dispose();
        return result;
    }

    private static Bitmap Shape(Overlay o, Size canvas)
    {
        double shape = o.Shape switch { ShapeKind.Arrow => 0.5, ShapeKind.Box => 0.62, ShapeKind.Highlight => 0.22, ShapeKind.Bubble => 0.7, ShapeKind.Bar => 0.3, ShapeKind.Line => 0.06, ShapeKind.Pointer => 1.4, _ => 1.0 };
        int w = Math.Max(8, (int)Math.Round(o.Width * canvas.Width)), h = Math.Max(4, (int)Math.Round(o.Height > 0 ? o.Height * canvas.Height : w * shape));
        var picture = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        picture.SetResolution(96, 96);
        using var g = Graphics.FromImage(picture);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float t = Math.Max(2, o.Height > 0 ? Math.Min(canvas.Width, canvas.Height) * 0.009f : w * 0.05f), m = t * 0.75f; // line thickness, margin
        using var pen = new Pen(o.Colour, t) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        using var brush = new SolidBrush(o.Colour);
        PointF P(double x, double y) => new((float)(x * w), (float)(y * h));
        switch (o.Shape)
        {
            case ShapeKind.Arrow:
                g.FillPolygon(brush, new[] { P(0.02, 0.36), P(0.60, 0.36), P(0.60, 0.06), P(0.98, 0.50), P(0.60, 0.94), P(0.60, 0.64), P(0.02, 0.64) });
                break;
            case ShapeKind.Box: g.DrawRectangle(pen, m, m, w - 2 * m, h - 2 * m); break;
            case ShapeKind.Circle: g.DrawEllipse(pen, m, m, w - 2 * m, h - 2 * m); break;
            case ShapeKind.Highlight:
                using (var marker = new SolidBrush(Color.FromArgb(110, o.Colour))) g.FillRectangle(marker, 0, 0, w, h);
                break;
            case ShapeKind.Check: pen.Width = w * 0.16f; g.DrawLines(pen, new[] { P(0.14, 0.54), P(0.40, 0.80), P(0.86, 0.22) }); break;
            case ShapeKind.Cross: pen.Width = w * 0.16f; g.DrawLine(pen, P(0.16, 0.16), P(0.84, 0.84)); g.DrawLine(pen, P(0.84, 0.16), P(0.16, 0.84)); break;
            case ShapeKind.Star:
                g.FillPolygon(brush, Enumerable.Range(0, 10).Select(i =>
                {
                    double a = Math.PI * (i / 5.0 - 0.5), r = i % 2 == 0 ? 0.49 : 0.20;
                    return P(0.5 + r * Math.Cos(a), 0.52 + r * Math.Sin(a));
                }).ToArray());
                break;
            case ShapeKind.Heart:
                using (var heart = new GraphicsPath())
                {
                    heart.AddBezier(P(0.5, 0.94), P(-0.35, 0.40), P(0.22, -0.18), P(0.5, 0.26));
                    heart.AddBezier(P(0.5, 0.26), P(0.78, -0.18), P(1.35, 0.40), P(0.5, 0.94));
                    g.FillPath(brush, heart);
                }
                break;
            case ShapeKind.Bar: g.FillRectangle(brush, 0, 0, w, h); break;
            case ShapeKind.Line: pen.Width = Math.Max(2, h * 0.6f); g.DrawLine(pen, h * 0.5f, h * 0.5f, w - h * 0.5f, h * 0.5f); break;
            case ShapeKind.Pointer: // mouse pointer
                using (var edge = new Pen(Color.Black, Math.Max(1.5f, w * 0.07f)) { LineJoin = LineJoin.Round })
                {
                    var arrow = new[] { P(0.06, 0.04), P(0.06, 0.80), P(0.30, 0.61), P(0.47, 0.96), P(0.66, 0.88), P(0.50, 0.55), P(0.88, 0.55) };
                    g.FillPolygon(brush, arrow);
                    g.DrawPolygon(edge, arrow);
                }
                break;
            case ShapeKind.Play:
                g.FillEllipse(brush, 0, 0, w - 1, h - 1);
                g.FillPolygon(Brushes.White, new[] { P(0.38, 0.27), P(0.38, 0.73), P(0.76, 0.50) });
                break;
            case ShapeKind.Bell:
                using (var bell = new GraphicsPath())
                {
                    bell.AddBezier(P(0.12, 0.76), P(0.30, 0.60), P(0.16, 0.14), P(0.5, 0.12));
                    bell.AddBezier(P(0.5, 0.12), P(0.84, 0.14), P(0.70, 0.60), P(0.88, 0.76));
                    bell.CloseFigure();
                    g.FillPath(brush, bell);
                }
                g.FillEllipse(brush, 0.43f * w, 0.02f * h, 0.14f * w, 0.14f * h);
                g.FillPie(brush, 0.38f * w, 0.70f * h, 0.24f * w, 0.24f * h, 0, 180);
                break;
            case ShapeKind.Question: Sign("?", Brushes.White, circle: true); break;
            case ShapeKind.Warning: Sign("!", Brushes.Black, circle: false); break;
            case ShapeKind.Bubble:
                using (var body = Rounded(new RectangleF(0, 0, w, h * 0.78f), w * 0.12f)) g.FillPath(brush, body);
                g.FillPolygon(brush, new[] { P(0.18, 0.74), P(0.42, 0.74), P(0.14, 0.99) });
                break;
        }
        return picture;

        void Sign(string letter, Brush ink, bool circle)
        {
            if (circle) g.FillEllipse(brush, 0, 0, w - 1, h - 1);
            else using (var round = new Pen(o.Colour, w * 0.08f) { LineJoin = LineJoin.Round })
            {
                var triangle = new[] { P(0.5, 0.10), P(0.94, 0.90), P(0.06, 0.90) };
                g.FillPolygon(brush, triangle);
                g.DrawPolygon(round, triangle);
            }
            using var path = new GraphicsPath();
            using var family = Family("Segoe UI");
            path.AddString(letter, family, (int)FontStyle.Bold, h * 0.7f, PointF.Empty, StringFormat.GenericTypographic);
            var size = path.GetBounds();
            using var move = new Matrix(1, 0, 0, 1, w * 0.5f - size.X - size.Width / 2, h * (circle ? 0.5f : 0.60f) - size.Y - size.Height / 2);
            path.Transform(move);
            g.FillPath(ink, path);
        }
    }

    private static GraphicsPath Rounded(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    /// <summary>Raw pixels for FFmpeg (blue, green, red, opacity).</summary>
    public static void WriteRaw(Bitmap picture, string path)
    {
        var data = picture.LockBits(new Rectangle(Point.Empty, picture.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var bytes = new byte[picture.Width * picture.Height * 4];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); // 4 bytes per pixel: no row padding
            File.WriteAllBytes(path, bytes);
        }
        finally { picture.UnlockBits(data); }
    }
}

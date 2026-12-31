using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace ApnaRecorder;

/// <summary>New ones only at the end: the number is saved in the settings.</summary>
public enum PointerShape { Windows, Arrow, Hand, Dot, Ring, Cross, Target, Spotlight, OwnPicture }

/// <summary>How the mouse pointer looks in the video. On the screen it does not change.</summary>
/// <param name="Percent">100 = the size Windows uses.</param>
/// <param name="File">Picture for <see cref="PointerShape.OwnPicture"/>.</param>
/// <param name="PointInMiddle">The middle of that picture is the mouse place, otherwise its upper left corner.</param>
public sealed record PointerLook(PointerShape Shape, Color Colour, int Percent, string File = "", bool PointInMiddle = false)
{
    public static readonly PointerLook Windows = new(PointerShape.Windows, Color.Gold, 100);
}

/// <summary>
/// Mouse pointer of the recording. The capture leaves the pointer out, and our FFmpeg filter "apnapointer"
/// paints it: always at the place it had at the exact time of each picture, so it moves evenly
/// even when the capture does not. An own look is one picture for the whole recording.
/// </summary>
public static class Pointers
{
    /// <summary>The filter reads the picture from here; FFmpeg is started in this folder.</summary>
    public static string Folder { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ApnaRecorder");

    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);

    /// <summary>Height of a normal Windows pointer on this monitor in screen pixels.</summary>
    private static double WindowsSize(IntPtr monitor)
    {
        double dpi = 96, size = 32;
        try { if (monitor != IntPtr.Zero && GetDpiForMonitor(monitor, 0, out uint x, out _) >= 0) dpi = x; } catch { /* 100 % */ }
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Cursors"); // larger pointer from the Windows settings
            if (key?.GetValue("CursorBaseSize") is int own && own is >= 32 and <= 256) size = own;
        }
        catch { /* normal size */ }
        return size * dpi / 96;
    }

    /// <summary>Text for FFmpeg. Writes the picture file when an own look is chosen.</summary>
    public static string Filter(RecordingSettings s, CaptureMethod method)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        bool window = s.Kind == CaptureKind.Window;
        var from = window ? s.SourceSize : s.Area.Size;
        double sx = w / (double)Math.Max(1, from.Width), sy = h / (double)Math.Max(1, from.Height);
        double size = Math.Clamp(WindowsSize(s.MonitorHandle) * s.Pointer.Percent / 100 * sy, 10, 400);
        FormattableString place = window
            ? (FormattableString)$"window={s.WindowHandle.ToInt64()}:stretch={(method == CaptureMethod.Gdi ? 1 : 0)}"
            : $"left={s.Area.X}:top={s.Area.Y}:scale_x={sx:0.######}:scale_y={sy:0.######}";
        string filter = FormattableString.Invariant($"apnapointer=rate={s.Fps}:size={(int)Math.Round(size)}:") + FormattableString.Invariant(place);
        if (s.Pointer.Shape == PointerShape.Windows) return filter;
        try
        {
            var (picture, point) = Render(s.Pointer, size);
            using (picture)
                return filter + FormattableString.Invariant($":image={Save(picture)}:w={picture.Width}:h={picture.Height}:hot_x={point.X}:hot_y={point.Y}");
        }
        catch { return filter; } // the own picture is gone or damaged: the pointer of Windows is better than none
    }

    private static string Save(Bitmap picture)
    {
        var bytes = new byte[picture.Width * picture.Height * 4];
        var data = picture.LockBits(new Rectangle(Point.Empty, picture.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try { for (int y = 0; y < picture.Height; y++) Marshal.Copy(data.Scan0 + y * data.Stride, bytes, y * picture.Width * 4, picture.Width * 4); }
        finally { picture.UnlockBits(data); }
        // The name depends on the content, so a running recording never reads a half written file.
        uint sum = 2166136261;
        foreach (byte b in bytes) sum = unchecked((sum ^ b) * 16777619);
        string name = $"pointer-{picture.Width}x{picture.Height}-{sum:x8}.bgra", path = Path.Combine(Folder, name);
        Directory.CreateDirectory(Folder);
        if (File.Exists(path) && new FileInfo(path).Length == bytes.Length) return name;
        foreach (var old in Directory.GetFiles(Folder, "pointer-*.bgra")) try { File.Delete(old); } catch { /* in use */ }
        File.WriteAllBytes(path, bytes);
        return name;
    }

    /// <summary>Picture of a pointer and the point in it that is the mouse place.</summary>
    /// <param name="size">Height in pixels of a normal pointer with this setting.</param>
    public static (Bitmap Picture, Point Point) Render(PointerLook look, double size)
    {
        float s = (float)size;
        if (look.Shape == PointerShape.OwnPicture)
        {
            using var file = Image.FromFile(look.File);
            double scale = size * 1.3 / Math.Max(file.Width, file.Height);
            var own = new Bitmap(Math.Clamp((int)Math.Round(file.Width * scale), 1, 500), Math.Clamp((int)Math.Round(file.Height * scale), 1, 500), PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(own))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(file, new Rectangle(Point.Empty, own.Size), 0, 0, file.Width, file.Height, GraphicsUnit.Pixel);
            }
            return (own, look.PointInMiddle ? new Point(own.Width / 2, own.Height / 2) : Point.Empty);
        }

        bool dark = look.Colour.R * 0.3 + look.Colour.G * 0.59 + look.Colour.B * 0.11 < 150; // the edge must be visible on every background
        Color edge = dark ? Color.White : Color.FromArgb(20, 20, 20);
        var colour = Color.FromArgb(255, look.Colour);
        bool middle = look.Shape is not (PointerShape.Arrow or PointerShape.Hand);
        float box = look.Shape == PointerShape.Spotlight ? s * 2f : s * 1.15f;
        int side = Math.Clamp((int)Math.Ceiling(box) + 2, 8, 500);
        var picture = new Bitmap(side, side, PixelFormat.Format32bppArgb);
        using var paint = Graphics.FromImage(picture);
        paint.SmoothingMode = SmoothingMode.AntiAlias;
        paint.PixelOffsetMode = PixelOffsetMode.HighQuality;
        using var fill = new SolidBrush(colour);
        float line = Math.Max(1.2f, s * 0.055f), c = side / 2f;

        void Shape(PointF[] points)
        {
            using var pen = new Pen(edge, line * 1.6f) { LineJoin = LineJoin.Round };
            paint.DrawPolygon(pen, points);
            paint.FillPolygon(fill, points);
        }
        void Circle(Pen pen, float radius) => paint.DrawEllipse(pen, c - radius, c - radius, radius * 2, radius * 2);

        switch (look.Shape)
        {
            case PointerShape.Arrow: Shape(ArrowPoints(s * 0.95f, line)); return (picture, new Point((int)line, (int)line));
            case PointerShape.Hand:
            {
                using var hand = HandPath(s * 0.95f, line);
                using var pen = new Pen(edge, line * 1.6f) { LineJoin = LineJoin.Round };
                paint.DrawPath(pen, hand);
                paint.FillPath(fill, hand);
                using var fold = new Pen(Color.FromArgb(170, edge), line * 0.9f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                float u = s * 0.95f / 32;
                foreach (float x in new[] { 15.6f, 19.6f, 23.4f }) paint.DrawLine(fold, line + x * u, line + 15 * u, line + x * u, line + 19 * u);
                return (picture, new Point((int)(line + 12.4f * u), (int)line));
            }
            case PointerShape.Dot:
                using (var pen = new Pen(edge, line * 1.4f)) { paint.FillEllipse(fill, c - s * 0.3f, c - s * 0.3f, s * 0.6f, s * 0.6f); Circle(pen, s * 0.3f); }
                break;
            case PointerShape.Ring:
                using (var outer = new Pen(edge, s * 0.17f)) Circle(outer, s * 0.42f);
                using (var inner = new Pen(colour, s * 0.1f)) Circle(inner, s * 0.42f);
                break;
            case PointerShape.Cross:
                foreach (var (tone, width) in new[] { (edge, s * 0.2f), (colour, s * 0.1f) })
                    using (var pen = new Pen(tone, width))
                    {
                        float r = tone == edge ? s * 0.52f : s * 0.47f;
                        paint.DrawLine(pen, c - r, c, c + r, c);
                        paint.DrawLine(pen, c, c - r, c, c + r);
                    }
                break;
            case PointerShape.Target:
                foreach (var (tone, width) in new[] { (edge, s * 0.15f), (colour, s * 0.08f) })
                    using (var pen = new Pen(tone, width))
                    {
                        Circle(pen, s * 0.34f);
                        foreach (var (x, y) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                            paint.DrawLine(pen, c + x * s * 0.2f, c + y * s * 0.2f, c + x * s * 0.54f, c + y * s * 0.54f);
                    }
                paint.FillEllipse(fill, c - s * 0.06f, c - s * 0.06f, s * 0.12f, s * 0.12f);
                break;
            case PointerShape.Spotlight: // coloured light around a white arrow
                using (var light = new SolidBrush(Color.FromArgb(105, colour))) paint.FillEllipse(light, c - s * 0.95f, c - s * 0.95f, s * 1.9f, s * 1.9f);
                using (var pen = new Pen(Color.FromArgb(190, colour), line)) Circle(pen, s * 0.93f);
                var arrow = ArrowPoints(s * 0.95f, 0).Select(p => new PointF(p.X + c, p.Y + c)).ToArray();
                using (var black = new Pen(Color.FromArgb(20, 20, 20), line * 1.6f) { LineJoin = LineJoin.Round }) paint.DrawPolygon(black, arrow);
                paint.FillPolygon(Brushes.White, arrow);
                break;
        }
        return (picture, middle ? new Point((int)c, (int)c) : Point.Empty);
    }

    /// <summary>Tip at (0,0) + shift.</summary>
    private static PointF[] ArrowPoints(float height, float shift)
    {
        var raw = new (float X, float Y)[] { (0, 0), (0, 27), (6.2f, 21.3f), (10.4f, 31), (14.8f, 29.1f), (10.7f, 19.8f), (19.2f, 19.8f) };
        return raw.Select(p => new PointF(p.X * height / 32 + shift, p.Y * height / 32 + shift)).ToArray();
    }

    private static GraphicsPath HandPath(float height, float shift)
    {
        // One finger up, three bent, thumb on the left side.
        var raw = new (float X, float Y)[]
        {
            (12.4f, 0), (14.6f, 2.2f), (14.8f, 10.5f), (17.4f, 9.8f), (18.8f, 11.6f), (21.4f, 11.2f), (22.8f, 13), (25.2f, 13.2f), (26.8f, 15.4f),
            (26.8f, 22), (24.6f, 27), (24.4f, 31), (11.6f, 31), (11, 28), (5.4f, 20.8f), (3.4f, 17), (5.6f, 15.4f), (10, 19), (10, 2.2f)
        };
        var path = new GraphicsPath();
        path.AddClosedCurve(raw.Select(p => new PointF(p.X * height / 32 + shift, p.Y * height / 32 + shift)).ToArray(), 0.18f);
        return path;
    }
}

namespace ApnaRecorder;

/// <summary>Outline of a video or picture on top. New ones only at the end.</summary>
public enum OverlayMask { Rectangle, Rounded, Circle, Oval, Square }

/// <summary>
/// Outline, border and shadow of videos and pictures on top. Everything is calculated from the distance to the
/// edge, so preview and export are the same and every edge is smooth.
/// </summary>
public static class EditorShape
{
    public static bool IsPlain(Overlay o) => o.Mask is OverlayMask.Rectangle or OverlayMask.Square && o.Border <= 0 && !o.Shadow;

    /// <summary>Circle and square show the middle part of the picture.</summary>
    public static bool IsEqualSided(Overlay o) => o.Mask is OverlayMask.Circle or OverlayMask.Square;

    /// <summary>Distance to the edge in pixels, negative inside.</summary>
    public static double Distance(OverlayMask mask, double x, double y, double w, double h)
    {
        double px = Math.Abs(x - w / 2), py = Math.Abs(y - h / 2);
        if (mask is OverlayMask.Circle or OverlayMask.Oval)
        {
            double rx = w / 2, ry = h / 2;
            double a = Math.Sqrt(px * px / (rx * rx) + py * py / (ry * ry)), b = Math.Sqrt(px * px / (rx * rx * rx * rx) + py * py / (ry * ry * ry * ry));
            return b < 1e-9 ? -Math.Min(rx, ry) : a * (a - 1) / b;
        }
        double r = mask == OverlayMask.Rounded ? Math.Min(w, h) * 0.14 : 0;
        double qx = px - w / 2 + r, qy = py - h / 2 + r;
        return Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0)) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    /// <summary>One byte per pixel: 255 = visible.</summary>
    public static byte[] Mask(Overlay o, int w, int h)
    {
        var data = new byte[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                data[y * w + x] = (byte)Math.Round(Math.Clamp(0.5 - Distance(o.Mask, x + 0.5, y + 0.5, w, h), 0, 1) * 255);
        return data;
    }

    /// <summary>Border and shadow as BGRA picture that is laid over the video. Null when there are none.</summary>
    public static (byte[] Data, int W, int H)? Frame(Overlay o, int w, int h, Size canvas)
    {
        if (o.Border <= 0 && !o.Shadow) return null;
        double small = Math.Min(canvas.Width, canvas.Height);
        double border = o.Border <= 0 ? 0 : Math.Max(1, o.Border * small), shadow = o.Shadow ? Math.Max(3, small * 0.022) : 0, down = shadow * 0.35;
        int margin = CaptureCommand.Even((int)Math.Ceiling(border + shadow + down) + 3), fw = w + 2 * margin, fh = h + 2 * margin;
        var data = new byte[fw * fh * 4];
        for (int y = 0; y < fh; y++)
            for (int x = 0; x < fw; x++)
            {
                double px = x + 0.5 - margin, py = y + 0.5 - margin, d = Distance(o.Mask, px, py, w, h);
                if (d < -2) continue;
                // One pixel over the edge of the video, so no line of the background is left between them.
                double ring = border <= 0 ? 0 : Math.Clamp(d + 1.5, 0, 1) * Math.Clamp(border - d + 0.5, 0, 1);
                double dark = 0;
                if (shadow > 0)
                {
                    double t = Math.Clamp(1 - (Distance(o.Mask, px, py - down, w, h) - border) / shadow, 0, 1);
                    dark = 0.5 * t * t * Math.Clamp(d + 0.5, 0, 1);
                }
                double alpha = ring + dark * (1 - ring);
                if (alpha <= 0) continue;
                int i = (y * fw + x) * 4;
                data[i] = (byte)Math.Round(o.BorderColour.B * ring / alpha);
                data[i + 1] = (byte)Math.Round(o.BorderColour.G * ring / alpha);
                data[i + 2] = (byte)Math.Round(o.BorderColour.R * ring / alpha);
                data[i + 3] = (byte)Math.Round(alpha * 255);
            }
        return (data, fw, fh);
    }
}

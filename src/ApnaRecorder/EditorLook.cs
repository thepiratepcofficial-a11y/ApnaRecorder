using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// Colour settings of a clip, each from -1 to 1. All of them together become one colour table, which
/// FFmpeg applies in a single step: preview and export are equal, and ten sliders cost no more than one.
/// </summary>
public sealed record ColourLook(double Exposure = 0, double Brightness = 0, double Contrast = 0, double Saturation = 0, double Warmth = 0,
    string Filter = "None", double Strength = 1, string CubeFile = "")
{
    public static readonly ColourLook Neutral = new();
    public static readonly string[] Filters = { "None", "Vivid", "Warm", "Cool", "Cinema", "Faded", "Black and white", "Sepia" };
    public const string OwnFile = "Own .cube file";

    public bool IsNeutral => this == Neutral || this with { Strength = 1, CubeFile = "" } == Neutral;

    public (double R, double G, double B) Apply(double r, double g, double b, CubeTable? own = null)
    {
        double light = Math.Pow(2, Exposure * 1.5 / 2.2); // 1.5 camera stops, applied to light and not to pixel values
        r *= light * (1 + 0.22 * Warmth);
        g *= light * (1 + 0.02 * Warmth);
        b *= light * (1 - 0.22 * Warmth);
        double contrast = Contrast >= 0 ? 1 + Contrast : 1 + Contrast * 0.7;
        double Tone(double v) => (v - 0.5) * contrast + 0.5 + Brightness * 0.35;
        (r, g, b) = Saturate(Tone(r), Tone(g), Tone(b), 1 + Saturation);
        (r, g, b) = (Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
        var f = Filter == OwnFile && own != null ? own.Apply(r, g, b) : Preset(r, g, b);
        double s = Filter == "None" ? 0 : Strength;
        return (Math.Clamp(r + (f.R - r) * s, 0, 1), Math.Clamp(g + (f.G - g) * s, 0, 1), Math.Clamp(b + (f.B - b) * s, 0, 1));
    }

    private static (double, double, double) Saturate(double r, double g, double b, double amount)
    {
        double grey = Grey(r, g, b);
        return (grey + (r - grey) * amount, grey + (g - grey) * amount, grey + (b - grey) * amount);
    }

    private static double Grey(double r, double g, double b) => 0.2126 * r + 0.7152 * g + 0.0722 * b;

    private (double R, double G, double B) Preset(double r, double g, double b)
    {
        double grey = Grey(r, g, b);
        static double Curve(double v) => v * v * (3 - 2 * v); // more contrast in the middle
        switch (Filter)
        {
            case "Vivid":
                var v = Saturate(r, g, b, 1.35);
                return (v.Item1 * 0.7 + Curve(Math.Clamp(v.Item1, 0, 1)) * 0.3, v.Item2 * 0.7 + Curve(Math.Clamp(v.Item2, 0, 1)) * 0.3, v.Item3 * 0.7 + Curve(Math.Clamp(v.Item3, 0, 1)) * 0.3);
            case "Warm": return (r * 1.08 + 0.02, g * 1.01 + 0.005, b * 0.86);
            case "Cool": return (r * 0.88, g * 1.0, b * 1.08 + 0.02);
            case "Cinema": // shadows to teal, highlights to orange
                double c = Curve(grey);
                return (r + 0.10 * c - 0.06 * (1 - c), g + 0.02 * c + 0.01 * (1 - c), b - 0.08 * c + 0.07 * (1 - c));
            case "Faded":
                var p = Saturate(r, g, b, 0.75);
                return (p.Item1 * 0.82 + 0.10, p.Item2 * 0.82 + 0.10, p.Item3 * 0.82 + 0.12);
            case "Black and white": return (Curve(grey) * 0.4 + grey * 0.6, Curve(grey) * 0.4 + grey * 0.6, Curve(grey) * 0.4 + grey * 0.6);
            case "Sepia": return (grey * 1.07 + 0.03, grey * 0.90 + 0.02, grey * 0.68);
            default: return (r, g, b);
        }
    }

    /// <summary>The colour table as a .cube file.</summary>
    public void WriteCube(string path)
    {
        const int n = 25;
        CubeTable? own = Filter == OwnFile ? CubeTable.Read(CubeFile) : null;
        var text = new StringBuilder($"LUT_3D_SIZE {n}\n");
        for (int b = 0; b < n; b++)
            for (int g = 0; g < n; g++)
                for (int r = 0; r < n; r++)
                {
                    var c = Apply(r / (n - 1.0), g / (n - 1.0), b / (n - 1.0), own);
                    text.Append(CultureInfo.InvariantCulture, $"{c.R:0.#####} {c.G:0.#####} {c.B:0.#####}\n");
                }
        File.WriteAllText(path, text.ToString());
    }
}

/// <summary>A colour table (.cube, 3D) that the user brings along.</summary>
public sealed class CubeTable
{
    private readonly int _size;
    private readonly float[] _values;

    private CubeTable(int size, float[] values) { _size = size; _values = values; }

    public static CubeTable Read(string path)
    {
        int size = 0;
        var values = new List<float>();
        foreach (var raw in File.ReadLines(path))
        {
            var part = raw.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            if (part.Length == 0 || part[0].StartsWith('#')) continue;
            if (part[0] == "LUT_3D_SIZE" && part.Length > 1) size = int.Parse(part[1], CultureInfo.InvariantCulture);
            else if (part.Length >= 3 && float.TryParse(part[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var r)
                     && float.TryParse(part[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var g)
                     && float.TryParse(part[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var b)) values.AddRange(new[] { r, g, b });
        }
        if (size is < 2 or > 129 || values.Count != size * size * size * 3)
            throw new InvalidOperationException($"\"{Path.GetFileName(path)}\" is not a 3D colour table (.cube).");
        return new CubeTable(size, values.ToArray());
    }

    public (double R, double G, double B) Apply(double r, double g, double b)
    {
        double At(int channel)
        {
            double sum = 0;
            var (r0, fr) = Place(r);
            var (g0, fg) = Place(g);
            var (b0, fb) = Place(b);
            for (int i = 0; i < 8; i++)
            {
                double weight = ((i & 1) != 0 ? fr : 1 - fr) * ((i & 2) != 0 ? fg : 1 - fg) * ((i & 4) != 0 ? fb : 1 - fb);
                if (weight > 0) sum += weight * _values[((b0 + (i >> 2)) * _size * _size + (g0 + (i >> 1 & 1)) * _size + r0 + (i & 1)) * 3 + channel];
            }
            return sum;
        }
        return (At(0), At(1), At(2));
    }

    private (int, double) Place(double v)
    {
        double at = Math.Clamp(v, 0, 1) * (_size - 1);
        int first = Math.Min((int)at, _size - 2);
        return (first, at - first);
    }
}

using System.Runtime.InteropServices;

namespace ApnaRecorder;

public enum CameraBackground { Original, Blur, Colour }

/// <summary>What happens to the room behind the person in the webcam picture, and the outline of the picture.</summary>
public sealed record CameraLook(CameraBackground Background, Color Colour)
{
    /// <summary>Decides the size of the picture too, so it cannot change while recording.</summary>
    public OverlayMask Shape { get; init; }
    /// <summary>0 = none, 1 = thin, 2 = thick.</summary>
    public int Border { get; init; }
    public Color BorderColour { get; init; } = Color.White;

    /// <summary>Outline and border do not change with the background.</summary>
    public bool SameOutline(CameraLook other) => Shape == other.Shape && Border == other.Border && BorderColour == other.BorderColour;
    public bool HasOutline => Shape is OverlayMask.Rounded or OverlayMask.Circle or OverlayMask.Oval || Border > 0;
    public bool IsEqualSided => Shape is OverlayMask.Circle or OverlayMask.Square;
    public static readonly CameraLook Original = new(CameraBackground.Original, Color.FromArgb(0, 120, 90));
}

/// <summary>Cuts the webcam picture to a circle, oval, ... and paints its border. Calculated once, then only applied.</summary>
public sealed class CameraOutline
{
    private readonly byte[] _visible, _border;
    private readonly byte[] _colour;
    public CameraLook Look { get; }

    public CameraOutline(CameraLook look, Size size)
    {
        Look = look;
        _visible = EditorShape.Mask(new Overlay { Mask = look.Shape }, size.Width, size.Height);
        _border = new byte[_visible.Length];
        _colour = new[] { look.BorderColour.B, look.BorderColour.G, look.BorderColour.R };
        if (look.Border <= 0) return;
        double thick = Math.Max(2, Math.Min(size.Width, size.Height) * (look.Border == 1 ? 0.022 : 0.045));
        for (int y = 0; y < size.Height; y++)
            for (int x = 0; x < size.Width; x++)
                _border[y * size.Width + x] = (byte)Math.Round(Math.Clamp(EditorShape.Distance(look.Shape, x + 0.5, y + 0.5, size.Width, size.Height) + thick + 0.5, 0, 1) * 255);
    }

    public void Apply(byte[] picture)
    {
        for (int i = 0, p = 0; i < _visible.Length; i++, p += 4)
        {
            int b = _border[i];
            if (b > 0)
                for (int c = 0; c < 3; c++) picture[p + c] = (byte)((picture[p + c] * (255 - b) + _colour[c] * b + 127) / 255);
            picture[p + 3] = _visible[i];
        }
    }
}

/// <summary>
/// Blurs or replaces the background of camera pictures, on this PC, without internet.
/// Not thread safe: each camera has its own.
/// </summary>
public sealed class CameraEffect
{
    private const int MaskW = PersonMask.Width, MaskH = PersonMask.Height, SoftW = 128, SoftH = 72;

    private readonly PersonMask? _person;
    private readonly float[] _mask = new float[MaskW * MaskH];
    private bool _hasMask;
    private float[] _soft = new float[SoftW * SoftH * 4], _soft2 = new float[SoftW * SoftH * 4];

    /// <summary>Set when persons cannot be found. The whole picture is covered then: never show a room the user wanted to hide.</summary>
    public string? Problem { get; private set; }

    public CameraEffect()
    {
        try { _person = new PersonMask(); }
        catch (Exception ex) { Problem = ex.Message; }
    }

    /// <summary>A person was in the last picture.</summary>
    public bool PersonFound { get; private set; }

    /// <summary>The last picture was made with the person of the one before.</summary>
    public bool Kept { get; private set; }

    /// <summary>Forget the last person, for example after the effect was off.</summary>
    public void Reset() => _hasMask = false;

    /// <param name="picture">Blue, green, red, 255 for each pixel. Stays unchanged.</param>
    public void Apply(byte[] picture, byte[] result, Size size, CameraLook look, bool keepPerson = false)
    {
        Kept = keepPerson && _hasMask && Problem == null;
        if (!Kept) FindPerson(picture, size);
        if (look.Background == CameraBackground.Blur) BlurBackground(picture, size);
        Mix(picture, result, size, look);
    }

    private void FindPerson(byte[] picture, Size size)
    {
        if (_person == null || Problem != null) { Array.Clear(_mask); return; }
        try
        {
            var pixels = MemoryMarshal.Cast<byte, uint>(picture);
            var input = _person.Input;
            for (int y = 0, i = 0; y < MaskH; y++)
            {
                var (y0, y1, fy) = PersonMask.Between(y, size.Height, MaskH);
                for (int x = 0; x < MaskW; x++, i += 3)
                {
                    var (x0, x1, fx) = PersonMask.Between(x, size.Width, MaskW);
                    uint a = pixels[y0 * size.Width + x0], b = pixels[y0 * size.Width + x1],
                        c = pixels[y1 * size.Width + x0], d = pixels[y1 * size.Width + x1];
                    float wa = (1 - fx) * (1 - fy), wb = fx * (1 - fy), wc = (1 - fx) * fy, wd = fx * fy;
                    float Channel(int shift) => ((a >> shift & 255) * wa + (b >> shift & 255) * wb + (c >> shift & 255) * wc + (d >> shift & 255) * wd) / 255f;
                    input[i] = Channel(16);
                    input[i + 1] = Channel(8);
                    input[i + 2] = Channel(0);
                }
            }
            var found = _person.Run();
            for (int i = 0; i < _mask.Length; i++)
            {
                float p = found[i];
                // Where the network is unsure keep some of the last picture, so the edge does not
                // flicker. Where it is sure use the new value at once, so nothing trails behind.
                if (_hasMask) p += (_mask[i] - p) * 0.7f * (1 - Math.Abs(2 * p - 1));
                _mask[i] = p;
            }
            _hasMask = true;
            int covered = 0;
            foreach (float p in _mask) if (p > 0.5f) covered++;
            PersonFound = covered > _mask.Length * 0.012;
        }
        catch (Exception ex) { Problem = ex.Message; Array.Clear(_mask); }
    }

    /// <summary>
    /// Blur of the background alone: person pixels are left out of the average,
    /// otherwise a glow in the colour of the clothes surrounds the person. A small picture is enough for it.
    /// </summary>
    private void BlurBackground(byte[] picture, Size size)
    {
        var pixels = MemoryMarshal.Cast<byte, uint>(picture);
        for (int y = 0, i = 0; y < SoftH; y++)
        {
            int top = y * size.Height / SoftH, bottom = Math.Max(top + 1, (y + 1) * size.Height / SoftH);
            for (int x = 0; x < SoftW; x++, i += 4)
            {
                int left = x * size.Width / SoftW, right = Math.Max(left + 1, (x + 1) * size.Width / SoftW);
                float b = 0, g = 0, r = 0;
                for (int py = top; py < bottom; py++)
                    foreach (uint p in pixels.Slice(py * size.Width + left, right - left))
                    {
                        b += p & 255; g += p >> 8 & 255; r += p >> 16 & 255;
                    }
                float person = _mask[(y * 2 + 1) * MaskW + x * 2 + 1];
                float weight = Math.Max(0.002f, 1 - Math.Min(1, person * 1.6f)); // a little everywhere, so a picture without background works too
                float each = weight / ((bottom - top) * (right - left));
                _soft[i] = b * each; _soft[i + 1] = g * each; _soft[i + 2] = r * each; _soft[i + 3] = weight;
            }
        }
        for (int pass = 0; pass < 3; pass++) // three simple averages look like a soft lens
        {
            Average(_soft, _soft2, SoftW, SoftH, 4, SoftW * 4);
            Average(_soft2, _soft, SoftH, SoftW, SoftW * 4, 4);
        }
        for (int i = 0; i < _soft.Length; i += 4)
        {
            float w = 1 / _soft[i + 3];
            _soft[i] *= w; _soft[i + 1] *= w; _soft[i + 2] *= w;
        }
    }

    /// <summary>Average over 2 x 5 + 1 neighbours along one direction.</summary>
    private static void Average(float[] from, float[] to, int length, int lines, int step, int nextLine)
    {
        const int reach = 5;
        for (int line = 0; line < lines; line++)
            for (int c = 0; c < 4; c++)
            {
                int start = line * nextLine + c;
                float At(int i) => from[start + Math.Clamp(i, 0, length - 1) * step];
                float sum = 0;
                for (int i = -reach; i <= reach; i++) sum += At(i);
                for (int i = 0; i < length; i++)
                {
                    to[start + i * step] = sum / (2 * reach + 1);
                    sum += At(i + reach + 1) - At(i - reach);
                }
            }
    }

    private void Mix(byte[] picture, byte[] result, Size size, CameraLook look)
    {
        bool blur = look.Background == CameraBackground.Blur;
        float b = look.Colour.B, g = look.Colour.G, r = look.Colour.R;
        for (int y = 0, i = 0; y < size.Height; y++)
        {
            var (y0, y1, fy) = PersonMask.Between(y, MaskH, size.Height);
            var (s0, s1, sy) = PersonMask.Between(y, SoftH, size.Height);
            for (int x = 0; x < size.Width; x++, i += 4)
            {
                var (x0, x1, fx) = PersonMask.Between(x, MaskW, size.Width);
                float upper = _mask[y0 * MaskW + x0] * (1 - fx) + _mask[y0 * MaskW + x1] * fx;
                float lower = _mask[y1 * MaskW + x0] * (1 - fx) + _mask[y1 * MaskW + x1] * fx;
                float person = Math.Clamp((upper + (lower - upper) * fy - 0.42f) / 0.4f, 0, 1);
                person = person * person * (3 - 2 * person); // clear inside, soft edge
                if (blur && person < 1)
                {
                    var (t0, t1, sx) = PersonMask.Between(x, SoftW, size.Width);
                    int p = (s0 * SoftW + t0) * 4, q = (s0 * SoftW + t1) * 4, u = (s1 * SoftW + t0) * 4, v = (s1 * SoftW + t1) * 4;
                    float wp = (1 - sx) * (1 - sy), wq = sx * (1 - sy), wu = (1 - sx) * sy, wv = sx * sy;
                    b = _soft[p] * wp + _soft[q] * wq + _soft[u] * wu + _soft[v] * wv;
                    g = _soft[p + 1] * wp + _soft[q + 1] * wq + _soft[u + 1] * wu + _soft[v + 1] * wv;
                    r = _soft[p + 2] * wp + _soft[q + 2] * wq + _soft[u + 2] * wu + _soft[v + 2] * wv;
                }
                result[i] = (byte)(b + (picture[i] - b) * person + 0.5f);
                result[i + 1] = (byte)(g + (picture[i + 1] - g) * person + 0.5f);
                result[i + 2] = (byte)(r + (picture[i + 2] - r) * person + 0.5f);
                result[i + 3] = 255;
            }
        }
    }
}

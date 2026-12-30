using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ApnaRecorder;

/// <summary>
/// Finds the person in a camera picture. Runs Google's "Selfie Segmentation" network
/// (Apache 2.0, 250 KB, built into the app) on the processor. Everything stays on this PC.
///
/// The network has only ten kinds of layers, so they are written out here instead of
/// shipping a general AI library of many megabytes. All numbers are stored row by row,
/// with the channels of one pixel next to each other.
/// </summary>
public sealed unsafe class PersonMask
{
    public const int Width = 256, Height = 144;

    private enum Kind : byte { Conv, Depthwise, Transpose, Relu, HardSwish, Sigmoid, Mean, Mul, Add, Resize }

    private sealed class Layer
    {
        public Kind Kind;
        public int Stride, KernelH, KernelW, A, B, Out;
        public float[] Weights = Array.Empty<float>(), Bias = Array.Empty<float>();
    }

    private readonly (int H, int W, int C)[] _shapes;
    private readonly float[][] _values;
    private readonly Layer[] _layers;

    /// <summary>Input: red, green, blue from 0 to 1 for each of the 256 x 144 pixels.</summary>
    public float[] Input => _values[0];

    public PersonMask()
    {
        using var stream = typeof(PersonMask).Assembly.GetManifestResourceStream("person.model")
            ?? throw new InvalidOperationException("The person model is missing in the program.");
        using var reader = new BinaryReader(stream);
        if (reader.ReadUInt32() != 0x314D5041) throw new InvalidDataException("Wrong person model."); // "APM1"
        int tensors = reader.ReadInt32(), layers = reader.ReadInt32(), weights = reader.ReadInt32();
        _shapes = new (int, int, int)[tensors];
        for (int i = 0; i < tensors; i++) _shapes[i] = (reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16());
        var raw = new (Kind, int, int, int, int, int, int, int, int)[layers];
        for (int i = 0; i < layers; i++)
            raw[i] = ((Kind)reader.ReadByte(), reader.ReadByte(), reader.ReadByte(), reader.ReadByte(),
                reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt16(), reader.ReadInt32(), reader.ReadInt32());
        var w = new float[weights];
        for (int i = 0; i < weights; i++) w[i] = (float)BitConverter.UInt16BitsToHalf(reader.ReadUInt16());

        // Room for whole groups of 8 numbers, so the fast code may read a little past the end.
        _values = _shapes.Select(s => new float[s.H * s.W * s.C + 8]).ToArray();
        _layers = raw.Select(r =>
        {
            var (kind, stride, kh, kw, a, b, o, weightStart, biasStart) = r;
            var layer = new Layer { Kind = kind, Stride = stride, KernelH = kh, KernelW = kw, A = a, B = b, Out = o };
            int cin = _shapes[a].C, cout = _shapes[o].C;
            if (kind == Kind.Conv)
            {
                layer.Weights = GroupBy8(w.AsSpan(weightStart, cout * kh * kw * cin), cout, kh * kw * cin);
                layer.Bias = w.AsSpan(biasStart, cout).ToArray();
            }
            else if (kind == Kind.Depthwise)
            {
                layer.Weights = w.AsSpan(weightStart, kh * kw * cout).ToArray();
                layer.Bias = w.AsSpan(biasStart, cout).ToArray();
            }
            else if (kind == Kind.Transpose)
            {
                layer.Weights = w.AsSpan(weightStart, kh * kw * cin).ToArray();
                layer.Bias = w.AsSpan(biasStart, 1).ToArray();
            }
            if (kind is Kind.Conv or Kind.Depthwise && cout % 8 != 0) throw new InvalidDataException("Unexpected layer size.");
            return layer;
        }).ToArray();
    }

    /// <summary>From [output][input] to [group of 8 outputs][input][8 outputs].</summary>
    private static float[] GroupBy8(ReadOnlySpan<float> w, int outputs, int inputs)
    {
        var result = new float[outputs * inputs];
        for (int o = 0; o < outputs; o++)
            for (int i = 0; i < inputs; i++)
                result[o / 8 * 8 * inputs + i * 8 + o % 8] = w[o * inputs + i];
        return result;
    }

    /// <summary>Works on <see cref="Input"/>. Result: 0 = background, 1 = person, for each pixel.</summary>
    public ReadOnlySpan<float> Run()
    {
        foreach (var layer in _layers) Run(layer);
        return _values[_layers[^1].Out].AsSpan(0, Width * Height);
    }

    private void Run(Layer l)
    {
        var (h, w, c) = _shapes[l.A];
        var (oh, ow, oc) = _shapes[l.Out];
        int count = h * w * c;
        fixed (float* a = _values[l.A], y = _values[l.Out], weights = l.Weights, bias = l.Bias)
        {
            switch (l.Kind)
            {
                case Kind.Conv when l.KernelH == 1:
                    Conv1x1(a, y, weights, bias, h * w, c, oc);
                    break;
                case Kind.Conv: Conv(l, a, y, weights, bias, h, w, c, oh, ow, oc); break;
                case Kind.Depthwise: Depthwise(l, a, y, weights, bias, h, w, oh, ow, oc); break;
                case Kind.Transpose: Transpose(a, y, weights, bias[0], h, w, c, ow); break;
                case Kind.Relu:
                    for (int i = 0; i < count; i += 8) Vector256.Max(Vector256.Load(a + i), Vector256<float>.Zero).Store(y + i);
                    break;
                case Kind.HardSwish: // x * clamp(x + 3, 0, 6) / 6
                    Vector256<float> three = Vector256.Create(3f), six = Vector256.Create(6f), sixth = Vector256.Create(1f / 6);
                    for (int i = 0; i < count; i += 8)
                    {
                        var x = Vector256.Load(a + i);
                        (x * Vector256.Min(Vector256.Max(x + three, Vector256<float>.Zero), six) * sixth).Store(y + i);
                    }
                    break;
                case Kind.Sigmoid:
                    for (int i = 0; i < count; i++) y[i] = 1 / (1 + MathF.Exp(-a[i]));
                    break;
                case Kind.Mean:
                    for (int k = 0; k < c; k += 8)
                    {
                        var sum = Vector256<float>.Zero;
                        for (int p = 0; p < h * w; p++) sum += Vector256.Load(a + p * c + k);
                        (sum / Vector256.Create((float)(h * w))).Store(y + k);
                    }
                    break;
                case Kind.Mul: // one factor per channel
                    fixed (float* b = _values[l.B])
                        for (int p = 0; p < h * w; p++)
                            for (int k = 0; k < c; k += 8)
                                (Vector256.Load(a + p * c + k) * Vector256.Load(b + k)).Store(y + p * c + k);
                    break;
                case Kind.Add:
                    fixed (float* b = _values[l.B])
                        for (int i = 0; i < count; i += 8) (Vector256.Load(a + i) + Vector256.Load(b + i)).Store(y + i);
                    break;
                case Kind.Resize: Resize(a, y, h, w, oh, ow, c); break;
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> MulAdd(Vector256<float> a, Vector256<float> b, Vector256<float> sum) =>
        Fma.IsSupported ? Fma.MultiplyAdd(a, b, sum) : a * b + sum;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Conv1x1(float* a, float* y, float* weights, float* bias, int pixels, int cin, int cout)
    {
        for (int o = 0; o < cout; o += 8)
        {
            float* w = weights + o * cin;
            var start = Vector256.Load(bias + o);
            int p = 0;
            for (; p + 4 <= pixels; p += 4) // four pixels at once share the loaded weights
            {
                float* x0 = a + p * cin, x1 = x0 + cin, x2 = x1 + cin, x3 = x2 + cin;
                Vector256<float> s0 = start, s1 = start, s2 = start, s3 = start;
                for (int i = 0; i < cin; i++)
                {
                    var v = Vector256.Load(w + i * 8);
                    s0 = MulAdd(v, Vector256.Create(x0[i]), s0);
                    s1 = MulAdd(v, Vector256.Create(x1[i]), s1);
                    s2 = MulAdd(v, Vector256.Create(x2[i]), s2);
                    s3 = MulAdd(v, Vector256.Create(x3[i]), s3);
                }
                float* t = y + p * cout + o;
                s0.Store(t); s1.Store(t + cout); s2.Store(t + 2 * cout); s3.Store(t + 3 * cout);
            }
            for (; p < pixels; p++)
            {
                var s = start;
                for (int i = 0; i < cin; i++) s = MulAdd(Vector256.Load(w + i * 8), Vector256.Create(a[p * cin + i]), s);
                s.Store(y + p * cout + o);
            }
        }
    }

    /// <summary>Pixels added in front when the picture edge is extended (the TensorFlow "SAME" rule).</summary>
    private static int PadBefore(int size, int result, int kernel, int stride) => Math.Max(0, (result - 1) * stride + kernel - size) / 2;

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Conv(Layer l, float* a, float* y, float* weights, float* bias, int h, int w, int cin, int oh, int ow, int cout)
    {
        int top = PadBefore(h, oh, l.KernelH, l.Stride), left = PadBefore(w, ow, l.KernelW, l.Stride);
        int inputs = l.KernelH * l.KernelW * cin;
        for (int oy = 0; oy < oh; oy++)
            for (int ox = 0; ox < ow; ox++)
                for (int o = 0; o < cout; o += 8)
                {
                    var s = Vector256.Load(bias + o);
                    float* wo = weights + o * inputs;
                    for (int ky = 0; ky < l.KernelH; ky++)
                    {
                        int iy = oy * l.Stride - top + ky;
                        if ((uint)iy >= (uint)h) continue;
                        for (int kx = 0; kx < l.KernelW; kx++)
                        {
                            int ix = ox * l.Stride - left + kx;
                            if ((uint)ix >= (uint)w) continue;
                            float* x = a + (iy * w + ix) * cin, wk = wo + (ky * l.KernelW + kx) * cin * 8;
                            for (int i = 0; i < cin; i++) s = MulAdd(Vector256.Load(wk + i * 8), Vector256.Create(x[i]), s);
                        }
                    }
                    s.Store(y + (oy * ow + ox) * cout + o);
                }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Depthwise(Layer l, float* a, float* y, float* weights, float* bias, int h, int w, int oh, int ow, int c)
    {
        int top = PadBefore(h, oh, l.KernelH, l.Stride), left = PadBefore(w, ow, l.KernelW, l.Stride);
        for (int oy = 0; oy < oh; oy++)
        {
            int y0 = Math.Max(0, top - oy * l.Stride), y1 = Math.Min(l.KernelH, h + top - oy * l.Stride);
            for (int ox = 0; ox < ow; ox++)
            {
                int x0 = Math.Max(0, left - ox * l.Stride), x1 = Math.Min(l.KernelW, w + left - ox * l.Stride);
                float* t = y + (oy * ow + ox) * c;
                for (int k = 0; k < c; k += 8)
                {
                    var s = Vector256.Load(bias + k);
                    for (int ky = y0; ky < y1; ky++)
                    {
                        float* x = a + ((oy * l.Stride - top + ky) * w + ox * l.Stride - left) * c + k, wk = weights + ky * l.KernelW * c + k;
                        for (int kx = x0; kx < x1; kx++) s = MulAdd(Vector256.Load(x + kx * c), Vector256.Load(wk + kx * c), s);
                    }
                    s.Store(t + k);
                }
            }
        }
    }

    /// <summary>Doubles the size: every pixel becomes 2 x 2 pixels with their own weights.</summary>
    private static void Transpose(float* a, float* y, float* weights, float bias, int h, int w, int c, int ow)
    {
        for (int iy = 0; iy < h; iy++)
            for (int ix = 0; ix < w; ix++)
                for (int k = 0; k < 4; k++)
                {
                    float* x = a + (iy * w + ix) * c, wk = weights + k * c;
                    var s = Vector256<float>.Zero;
                    for (int i = 0; i < c; i += 8) s = MulAdd(Vector256.Load(x + i), Vector256.Load(wk + i), s);
                    y[(iy * 2 + k / 2) * ow + ix * 2 + k % 2] = Vector256.Sum(s) + bias;
                }
    }

    private static void Resize(float* a, float* y, int h, int w, int oh, int ow, int c)
    {
        for (int oy = 0; oy < oh; oy++)
        {
            var (y0, y1, fy) = Between(oy, h, oh);
            for (int ox = 0; ox < ow; ox++)
            {
                var (x0, x1, fx) = Between(ox, w, ow);
                Vector256<float> vx = Vector256.Create(fx), vy = Vector256.Create(fy);
                float* t = y + (oy * ow + ox) * c;
                for (int k = 0; k < c; k += 8)
                {
                    Vector256<float> p = Vector256.Load(a + (y0 * w + x0) * c + k), q = Vector256.Load(a + (y0 * w + x1) * c + k),
                        r = Vector256.Load(a + (y1 * w + x0) * c + k), s = Vector256.Load(a + (y1 * w + x1) * c + k);
                    var upper = MulAdd(q - p, vx, p);
                    var lower = MulAdd(s - r, vx, r);
                    MulAdd(lower - upper, vy, upper).Store(t + k);
                }
            }
        }
    }

    /// <summary>The two source rows (or columns) around a target row, and how far it lies between them.</summary>
    internal static (int First, int Second, float Part) Between(int target, int size, int targetSize)
    {
        float at = (target + 0.5f) * size / targetSize - 0.5f;
        int first = (int)MathF.Floor(at);
        return (Math.Clamp(first, 0, size - 1), Math.Clamp(first + 1, 0, size - 1), at - first);
    }
}

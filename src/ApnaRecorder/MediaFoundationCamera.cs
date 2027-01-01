using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Reads a camera through Media Foundation, the newer Windows camera system.
/// FFmpeg has no camera input for it, so this talks to Windows directly. Windows
/// itself converts whatever the camera sends (MJPEG, NV12, YUY2, ...) to plain RGB.
///
/// The functions of the Windows objects are called by their position in the function
/// table. All positions were checked against the Windows headers.
/// </summary>
public static unsafe class MediaFoundationCamera
{
    private static readonly Guid SourceType = new("c60ac5fe-252a-478f-a0ef-bc8fa5f7cad3");
    private static readonly Guid SourceTypeCamera = new("8ac3587a-4ae7-42d8-99e0-0a6013eef90f");
    private static readonly Guid FriendlyName = new("60d0e559-52f8-4fa2-bbce-acdb34a8ec01");
    private static readonly Guid SymbolicLink = new("58f0aad8-22bf-4f8a-bb3d-d2c4978c6e2f");
    private static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    private static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    private static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    private static readonly Guid Video = new("73646976-0000-0010-8000-00aa00389b71");
    private static readonly Guid Rgb32 = new("00000016-0000-0010-8000-00aa00389b71");
    private static readonly Guid MediaSourceId = new("279a808d-aec7-40c8-9c6b-a6b492c78a66");

    private const uint FirstVideoStream = 0xFFFFFFFC;

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFCreateAttributes(out IntPtr attributes, uint size);
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mf.dll")] private static extern int MFEnumDeviceSources(IntPtr attributes, out IntPtr list, out uint count);
    [DllImport("mfreadwrite.dll")] private static extern int MFCreateSourceReaderFromMediaSource(IntPtr source, IntPtr attributes, out IntPtr reader);

    private static void* Function(IntPtr obj, int slot) => (*(void***)obj)[slot];
    private static void Check(int result, string what) { if (result < 0) throw new InvalidOperationException($"{what} (0x{result:X8})"); }
    private static void Release(IntPtr obj) { if (obj != IntPtr.Zero) Marshal.Release(obj); }

    private static int SetGuid(IntPtr o, Guid key, Guid value) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Function(o, 24))(o, &key, &value);
    private static int SetUInt32(IntPtr o, Guid key, uint value) => ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Function(o, 21))(o, &key, value);
    private static bool GetUInt32(IntPtr o, Guid key, out uint value)
    {
        uint v = 0;
        bool ok = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Function(o, 7))(o, &key, &v) >= 0;
        value = v;
        return ok;
    }
    private static (int High, int Low) GetPair(IntPtr o, Guid key)
    {
        ulong v = 0;
        return ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Function(o, 8))(o, &key, &v) >= 0 ? ((int)(v >> 32), (int)(uint)v) : (0, 0);
    }
    private static string GetString(IntPtr o, Guid key)
    {
        IntPtr text = IntPtr.Zero;
        uint length = 0;
        if (((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint*, int>)Function(o, 13))(o, &key, &text, &length) < 0) return "";
        var result = Marshal.PtrToStringUni(text) ?? "";
        Marshal.FreeCoTaskMem(text);
        return result;
    }

    /// <summary>Calls <paramref name="use"/> for every camera until it returns false.</summary>
    private static void ForEach(Func<IntPtr, bool> use)
    {
        Check(MFStartup(0x00020070, 0), "Media Foundation is missing");
        Check(MFCreateAttributes(out var wanted, 1), "MFCreateAttributes");
        try
        {
            Check(SetGuid(wanted, SourceType, SourceTypeCamera), "SetGUID");
            Check(MFEnumDeviceSources(wanted, out var list, out var count), "Cameras could not be listed");
            bool more = true;
            for (int i = 0; i < count; i++)
            {
                var camera = Marshal.ReadIntPtr(list, i * IntPtr.Size);
                try { if (more) more = use(camera); } finally { Release(camera); }
            }
            Marshal.FreeCoTaskMem(list);
        }
        finally { Release(wanted); }
    }

    public static List<CameraDevice> List()
    {
        var result = new List<CameraDevice>();
        try
        {
            ForEach(camera =>
            {
                string name = GetString(camera, FriendlyName), link = GetString(camera, SymbolicLink);
                if (link.Length > 0) result.Add(new CameraDevice(name.Length > 0 ? name : "Camera", null, link));
                return true;
            });
        }
        catch { /* Windows N without the Media Feature Pack: DirectShow is still there */ }
        return result;
    }

    /// <summary>Delivers pictures of <paramref name="size"/> until <paramref name="stop"/> says so or the camera ends.</summary>
    /// <param name="opened">Gets a function that turns the camera off from another thread, for a driver that hangs.</param>
    public static void Play(string link, Size size, Action<byte[]> picture, Func<bool> stop, Action<Action>? opened = null)
    {
        var gate = new object();
        bool closed = false;
        IntPtr source = IntPtr.Zero, reader = IntPtr.Zero, attributes = IntPtr.Zero;
        try
        {
            ForEach(camera =>
            {
                if (!string.Equals(GetString(camera, SymbolicLink), link, StringComparison.OrdinalIgnoreCase)) return true;
                var id = MediaSourceId;
                IntPtr opened;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Function(camera, 33))(camera, &id, &opened), "The camera could not be opened");
                source = opened;
                return false;
            });
            if (source == IntPtr.Zero) throw new InvalidOperationException("The camera is no longer connected");
            Check(MFCreateAttributes(out attributes, 1), "MFCreateAttributes");
            Check(SetUInt32(attributes, EnableVideoProcessing, 1), "SetUINT32");
            Check(MFCreateSourceReaderFromMediaSource(source, attributes, out reader), "The camera could not be read");
            var camera = source;
            opened?.Invoke(() =>
            {
                lock (gate) if (!closed) ((delegate* unmanaged[Stdcall]<IntPtr, int>)Function(camera, 12))(camera); // Shutdown
            });
            ChooseMode(reader);
            Check(MFCreateMediaType(out var rgb), "MFCreateMediaType");
            try
            {
                Check(SetGuid(rgb, MajorType, Video), "SetGUID");
                Check(SetGuid(rgb, SubType, Rgb32), "SetGUID");
                Check(SetType(reader, rgb), "The camera format is not supported");
            }
            finally { Release(rgb); }
            Read(reader, size, picture, stop);
        }
        finally
        {
            lock (gate) closed = true;
            Release(reader);
            Release(attributes);
            if (source != IntPtr.Zero)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int>)Function(source, 12))(source); // Shutdown: turns the camera off
                Release(source);
            }
        }
    }

    private static int SetType(IntPtr reader, IntPtr type) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Function(reader, 7))(reader, FirstVideoStream, IntPtr.Zero, type);

    /// <summary>Picks the camera's best own mode; if that is refused the camera keeps its default.</summary>
    private static void ChooseMode(IntPtr reader)
    {
        IntPtr best = IntPtr.Zero;
        double bestCost = double.MaxValue;
        for (uint i = 0; i < 500; i++)
        {
            IntPtr type;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int>)Function(reader, 5))(reader, FirstVideoStream, i, &type) < 0) break;
            var (w, h) = GetPair(type, FrameSize);
            var (rate, per) = GetPair(type, FrameRate);
            double fps = per > 0 ? rate / (double)per : 0;
            double cost = w > 0 && h > 0 ? Cameras.Cost(new CameraMode(null, null, w, h, fps, fps)) : double.MaxValue;
            if (cost < bestCost) { Release(best); best = type; bestCost = cost; }
            else Release(type);
        }
        if (best == IntPtr.Zero) return;
        SetType(reader, best);
        Release(best);
    }

    private static void Read(IntPtr reader, Size size, Action<byte[]> picture, Func<bool> stop)
    {
        int width = 0, height = 0, stride = 0;
        while (!stop())
        {
            uint stream, flags;
            long time;
            IntPtr sample = IntPtr.Zero;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Function(reader, 9))(
                reader, FirstVideoStream, 0, &stream, &flags, &time, &sample), "The camera stopped");
            try
            {
                if ((flags & 0x3) != 0) return; // error or end of stream
                if (width == 0 || (flags & 0x20) != 0)
                {
                    IntPtr type;
                    Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Function(reader, 6))(reader, FirstVideoStream, &type), "GetCurrentMediaType");
                    (width, height) = GetPair(type, FrameSize);
                    stride = GetUInt32(type, DefaultStride, out var s) && s != 0 ? (int)s : width * 4; // negative = picture stored upside down
                    Release(type);
                    if (width <= 0 || height <= 0) throw new InvalidOperationException("The camera reports no picture size");
                }
                if (sample == IntPtr.Zero) continue; // gap in the stream
                IntPtr buffer;
                if (((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Function(sample, 41))(sample, &buffer) < 0) continue;
                try
                {
                    byte* data;
                    uint capacity, length;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Function(buffer, 3))(buffer, &data, &capacity, &length) < 0) continue;
                    try { if (length >= (long)Math.Abs(stride) * height) picture(Fit(data, width, height, stride, size)); }
                    finally { ((delegate* unmanaged[Stdcall]<IntPtr, int>)Function(buffer, 4))(buffer); }
                }
                finally { Release(buffer); }
            }
            finally { Release(sample); }
        }
    }

    /// <summary>Scales the picture into the wanted size, with black bars if the shape differs.</summary>
    private static byte[] Fit(byte* data, int width, int height, int stride, Size size)
    {
        byte* firstRow = stride < 0 ? data + (long)-stride * (height - 1) : data;
        using var source = new Bitmap(width, height, stride, PixelFormat.Format32bppRgb, (IntPtr)firstRow);
        using var target = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppRgb);
        using (var g = Graphics.FromImage(target))
        {
            g.Clear(Color.Black);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.Bilinear;
            double scale = Math.Min(size.Width / (double)width, size.Height / (double)height);
            int w = (int)Math.Round(width * scale), h = (int)Math.Round(height * scale);
            g.DrawImage(source, new Rectangle((size.Width - w) / 2, (size.Height - h) / 2, w, h), 0, 0, width, height, GraphicsUnit.Pixel);
        }
        var result = new byte[size.Width * size.Height * 4];
        var locked = target.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
        Marshal.Copy(locked.Scan0, result, 0, result.Length);
        target.UnlockBits(locked);
        for (int i = 3; i < result.Length; i += 4) result[i] = 255; // fully visible
        return result;
    }
}

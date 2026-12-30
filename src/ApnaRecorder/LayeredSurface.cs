using System.ComponentModel;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// A borderless window with real per-pixel transparency. The picture lives in
/// one bitmap; after drawing, only the changed rectangle is handed to Windows.
/// (The older TransparencyKey trick has hard pink edges, and mouse clicks fall
/// through its transparent parts, so nothing could be drawn there.)
/// </summary>
public class LayeredSurface : Form
{
    private IntPtr _dc, _dib, _oldObject;
    private Size _surfaceSize;

    /// <summary>Draw here, then call <see cref="Present"/>.</summary>
    protected Bitmap Surface { get; private set; } = null!;

    public LayeredSurface()
    {
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // WS_EX_LAYERED | WS_EX_TOOLWINDOW (not in Alt+Tab) | WS_EX_TOPMOST. The TopMost property is not
            // used: Windows Forms moves the keyboard focus to a TopMost form whenever it is shown.
            cp.ExStyle |= 0x80000 | 0x80 | 0x8;
            return cp;
        }
    }

    protected void CreateSurface(Size size)
    {
        _surfaceSize = size;
        var info = new BitmapInfoHeader
        {
            Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32
        };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        _dib = CreateDIBSection(_dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the drawing surface.");
        _oldObject = SelectObject(_dc, _dib);
        Surface = new Bitmap(size.Width, size.Height, size.Width * 4, PixelFormat.Format32bppPArgb, bits);
    }

    /// <summary>Shows the changed part of <see cref="Surface"/> on screen.</summary>
    protected unsafe void Present(Rectangle changed)
    {
        if (!IsHandleCreated || Surface == null) return;
        changed.Intersect(new Rectangle(Point.Empty, _surfaceSize));
        if (changed.IsEmpty) return;
        GdiFlush();
        var position = new NativePoint { X = Left, Y = Top };
        var size = new NativePoint { X = _surfaceSize.Width, Y = _surfaceSize.Height };
        var origin = new NativePoint();
        var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
        var dirty = new NativeRect { Left = changed.Left, Top = changed.Top, Right = changed.Right, Bottom = changed.Bottom };
        var info = new UpdateInfo
        {
            Size = sizeof(UpdateInfo), Position = &position, WindowSize = &size, SourceDc = _dc,
            SourceOrigin = &origin, Blend = &blend, Flags = 2 /* ULW_ALPHA */, Dirty = &dirty
        };
        UpdateLayeredWindowIndirect(Handle, ref info);
    }

    protected void PresentAll() => Present(new Rectangle(Point.Empty, _surfaceSize));

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) Surface?.Dispose();
        if (_dc != IntPtr.Zero)
        {
            SelectObject(_dc, _oldObject);
            DeleteObject(_dib);
            DeleteDC(_dc);
            _dc = _dib = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction { public byte Operation, Flags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct UpdateInfo
    {
        public int Size;
        public IntPtr ScreenDc;
        public NativePoint* Position;
        public NativePoint* WindowSize;
        public IntPtr SourceDc;
        public NativePoint* SourceOrigin;
        public int ColorKey;
        public BlendFunction* Blend;
        public int Flags;
        public NativeRect* Dirty;
    }

    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool UpdateLayeredWindowIndirect(IntPtr window, ref UpdateInfo info);
}

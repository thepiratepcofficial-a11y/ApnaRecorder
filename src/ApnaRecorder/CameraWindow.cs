using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Live webcam picture on the screen while recording. Shows exactly the pictures that go into the video, in the same size and at the same place:
/// where this window is, the webcam is in the video, also above the taskbar. Dragging it moves both. Windows always leaves this window
/// out of the recording, because the webcam is already in the video; else it would be there twice.
/// The small x hides it. Never takes the keyboard focus.
///
/// The camera thread itself hands every picture to Windows (UpdateLayeredWindow). Painting in the usual way waits until the window has nothing
/// else to do, and on a busy PC the live picture stood still while the video was fine.
/// </summary>
public sealed class CameraWindow : FloatingPanel
{
    private readonly Bitmap _bitmap;
    private readonly Size _picture; // of the webcam in the video
    private volatile bool _closed;
    private bool _noted;
    private readonly SizeF _design;
    private readonly Rectangle _area;
    private readonly Size _size; // on the screen
    private readonly OverlayMask _shape;
    private long _paintedAt = Environment.TickCount64, _arrivedAt;
    private int _pushErrors;

    /// <summary>False only on a Windows that records a window of this kind. Then it is painted in the usual way.</summary>
    public static bool Direct { get; set; } = true;
    private readonly bool _direct = Direct;
    private IntPtr _window, _dc, _dib, _old;
    private Bitmap? _surface;

    /// <summary>New pictures come, but for two seconds none was shown.</summary>
    public bool IsStuck => Visible && _hasPicture && Environment.TickCount64 - Interlocked.Read(ref _arrivedAt) < 1000 && Environment.TickCount64 - Interlocked.Read(ref _paintedAt) > 2000;

    private int _arrived, _painted; // numbers of the newest picture and of the one on the screen
    private readonly System.Windows.Forms.Timer _look = new() { Interval = 15 };

    public event Action? HideClicked, FirstPicture;
    private bool _hasPicture;

    protected override SizeF DesignSize => _design;
    protected override bool MayBeSeen => false;

    /// <summary>This Windows would record the window, so it must not be shown.</summary>
    public bool WouldBeRecorded => !IsLeftOut;

    /// <summary>Where the webcam belongs in the video, see <see cref="RecordingSettings.WebcamPlace"/>.</summary>
    public PointF Place => new(Part(Left - _area.X, _area.Width - _size.Width), Part(Top - _area.Y, _area.Height - _size.Height));
    private static float Part(int at, int free) => free <= 0 ? 0 : Math.Clamp(at / (float)free, 0, 1);

    private Point _home;
    protected override Point Home(Rectangle area, Size size, int margin) => _home;

    /// <summary>Anywhere in the recorded area, also over the taskbar, and never outside: there it could not be in the video.</summary>
    protected override (Rectangle Bounds, float Scale) Lay(Screen screen, Point? wanted)
    {
        var p = wanted ?? _home;
        return (new Rectangle(Math.Clamp(p.X, _area.X, Math.Max(_area.X, _area.Right - _size.Width)), Math.Clamp(p.Y, _area.Y, Math.Max(_area.Y, _area.Bottom - _size.Height)),
            _size.Width, _size.Height), ScaleOf(screen));
    }

    /// <param name="box">The webcam in the video.</param>
    /// <param name="recorded">Recorded area on the screen.</param>
    /// <param name="video">Size of the video; smaller than the area when it is made smaller.</param>
    public CameraWindow(Rectangle box, Rectangle recorded, Size video, OverlayMask shape = OverlayMask.Rectangle)
    {
        double zoomX = recorded.Width / (double)Math.Max(1, video.Width), zoomY = recorded.Height / (double)Math.Max(1, video.Height);
        _shape = shape;
        _picture = box.Size;
        // The pictures have the outline in their alpha channel; without an outline that channel means nothing.
        _bitmap = new Bitmap(box.Width, box.Height, HasOutline ? PixelFormat.Format32bppArgb : PixelFormat.Format32bppRgb);
        _area = recorded;
        _size = new Size(Math.Max(8, (int)Math.Round(box.Width * zoomX)), Math.Max(8, (int)Math.Round(box.Height * zoomY)));
        _home = new Point(recorded.X + (int)Math.Round(box.X * zoomX), recorded.Y + (int)Math.Round(box.Y * zoomY));
        var screen = Screen.FromRectangle(new Rectangle(_home, _size));
        float scale = ScaleOf(screen);
        _design = new SizeF(_size.Width / scale, _size.Height / scale);
        Buttons.Add(new PanelButton
        {
            // The corner of a round picture is not there.
            Bounds = new RectangleF(shape is OverlayMask.Circle or OverlayMask.Oval ? _design.Width / 2 - 10 : _design.Width - 24, shape is OverlayMask.Rectangle or OverlayMask.Square ? 4 : 7, 20, 20), Click = () => HideClicked?.Invoke(),
            Shown = () => MouseInside,
            Draw = (g, r) =>
            {
                using var pen = new Pen(Color.White, 2.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, r.X + 6, r.Y + 6, r.Right - 6, r.Bottom - 6);
                g.DrawLine(pen, r.Right - 6, r.Y + 6, r.X + 6, r.Bottom - 6);
            }
        });
        PlaceOn(screen);
        if (_direct) CreateSurface();
        // The first picture opens the window, and that has to happen on the thread of the window. Later this is only a second way to show them.
        _look.Tick += (_, _) => { int newest = Volatile.Read(ref _arrived); if (newest == _painted) return; _painted = newest; NewPicture(); };
        _look.Start();
    }

    private bool HasOutline => _shape is OverlayMask.Rounded or OverlayMask.Circle or OverlayMask.Oval;

    protected override CreateParams CreateParams
    {
        get { var cp = base.CreateParams; if (_direct) cp.ExStyle |= 0x80000; return cp; } // WS_EX_LAYERED
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _window = Handle;
        int square = 1; // the corners are as in the video
        try { DwmSetWindowAttribute(Handle, 33, ref square, sizeof(int)); } catch { /* Windows 10 */ }
    }

    protected override void OnHandleDestroyed(EventArgs e) { _window = IntPtr.Zero; base.OnHandleDestroyed(e); }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); CutShape(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); CutShape(); }

    private void CutShape()
    {
        if (_direct || !HasOutline || Width < 8 || Height < 8) return;
        using var path = Outline();
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override GraphicsPath Outline()
    {
        var path = new GraphicsPath();
        if (!HasOutline) path.AddRectangle(new Rectangle(Point.Empty, Size));
        else if (_shape == OverlayMask.Rounded)
        {
            float d = Math.Min(Width, Height) * 0.28f;
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(Width - d, 0, d, d, 270, 90);
            path.AddArc(Width - d, Height - d, d, d, 0, 90);
            path.AddArc(0, Height - d, d, d, 90, 90);
            path.CloseFigure();
        }
        else path.AddEllipse(0, 0, Width, Height);
        return path;
    }

    // ------------------------------------------------------------- pictures

    /// <summary>Called on the camera thread with every new picture.</summary>
    public void ShowPicture(byte[] picture)
    {
        // The camera never waits long for a window; the next picture comes soon.
        if (!Monitor.TryEnter(_bitmap, 20)) return;
        try
        {
            if (_closed || picture.Length != _picture.Width * _picture.Height * 4) return;
            var data = _bitmap.LockBits(new Rectangle(Point.Empty, _picture), ImageLockMode.WriteOnly, _bitmap.PixelFormat);
            try { Marshal.Copy(picture, 0, data.Scan0, picture.Length); } finally { _bitmap.UnlockBits(data); }
            Interlocked.Increment(ref _arrived);
            Interlocked.Exchange(ref _arrivedAt, Environment.TickCount64);
            if (_direct) Push();
        }
        finally { Monitor.Exit(_bitmap); }
    }

    private bool _waiting;

    /// <summary>The camera pauses for some seconds and its last picture stays. A small sign tells the user; it is not in the video.</summary>
    public bool Waiting
    {
        get => _waiting;
        set { if (_waiting == value) return; _waiting = value; Invalidate(); }
    }

    private void NewPicture()
    {
        if (IsDisposed) return;
        if (Visible && !_direct) { Invalidate(); Update(); }
        if (_hasPicture) return;
        Interlocked.Exchange(ref _paintedAt, Environment.TickCount64);
        _hasPicture = true;
        FirstPicture?.Invoke();
    }

    /// <summary>Hands the window as it should look now to Windows. Works on every thread and needs no message.</summary>
    private void Push()
    {
        // Never without a limit: this and the camera thread must not wait for each other for ever.
        if (!Monitor.TryEnter(_bitmap, 40)) return;
        try
        {
            var window = _window;
            if (_closed || _surface == null || window == IntPtr.Zero) return;
            try
            {
                using (var g = Graphics.FromImage(_surface))
                {
                    g.Clear(Color.Transparent);
                    Draw(g, ScaleNow);
                }
                GdiFlush();
                var size = new NativePoint { X = _size.Width, Y = _size.Height };
                var origin = new NativePoint();
                var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
                if (UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, _dc, ref origin, 0, ref blend, 2)) Interlocked.Exchange(ref _paintedAt, Environment.TickCount64);
                else if (_pushErrors++ == 0) Diary.Add("Webcam window: Windows did not take the picture, error " + Marshal.GetLastWin32Error());
            }
            catch (Exception ex) { if (!_noted) { _noted = true; Diary.Add("Webcam window: " + ex.Message); } }
        }
        finally { Monitor.Exit(_bitmap); }
    }

    private void CreateSurface()
    {
        var info = new BitmapInfoHeader { Size = Marshal.SizeOf<BitmapInfoHeader>(), Width = _size.Width, Height = -_size.Height, Planes = 1, BitCount = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero);
        _dib = CreateDIBSection(_dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        if (_dib == IntPtr.Zero) return; // IsStuck finds out and the window is opened again
        _old = SelectObject(_dc, _dib);
        _surface = new Bitmap(_size.Width, _size.Height, _size.Width * 4, PixelFormat.Format32bppPArgb, bits);
    }

    // The mouse came over the window, or the sign changed.
    protected override void OnInvalidated(InvalidateEventArgs e) { base.OnInvalidated(e); if (_direct) Push(); }
    protected override void OnPaint(PaintEventArgs e) { if (!_direct) base.OnPaint(e); }
    protected override void OnPaintBackground(PaintEventArgs e) { if (!_direct) base.OnPaintBackground(e); }

    protected override void DrawBackground(Graphics g)
    {
        var state = g.Save();
        g.ResetTransform(); // real screen pixels, so at the same size nothing is scaled
        g.InterpolationMode = _size == _picture ? InterpolationMode.NearestNeighbor : InterpolationMode.Bilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // An error here would make Windows Forms paint a red cross from now on, whatever comes.
        try { lock (_bitmap) if (!_closed) { g.DrawImage(_bitmap, new Rectangle(Point.Empty, _size)); if (!_direct) Interlocked.Exchange(ref _paintedAt, Environment.TickCount64); } }
        catch (Exception ex) { if (!_noted) { _noted = true; Diary.Add("Webcam window: " + ex.Message); } }
        g.Restore(state);
        if (!_waiting) return;
        // In the middle of the lower edge: a round picture has no corners.
        var sign = new RectangleF(_design.Width / 2 - 46, _design.Height - 26, 92, 18);
        using (var path = Rounded(sign, 8))
        using (var back = new SolidBrush(Color.FromArgb(170, 20, 20, 24))) g.FillPath(back, path);
        using (var dot = new SolidBrush(Color.Orange)) g.FillEllipse(dot, sign.X + 8, sign.Y + 6, 6, 6);
        DrawText(g, "Camera...", new RectangleF(sign.X + 14, sign.Y, sign.Width - 18, sign.Height), 10.5f, Color.White);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _look.Dispose();
        _closed = true; // before the window goes: the camera thread may be at work
        base.Dispose(disposing);
        if (!disposing || !Monitor.TryEnter(_bitmap, 1000)) return;
        try
        {
            _surface?.Dispose();
            _surface = null;
            if (_dc != IntPtr.Zero) { if (_dib != IntPtr.Zero) { SelectObject(_dc, _old); DeleteObject(_dib); } DeleteDC(_dc); }
            _dc = _dib = IntPtr.Zero;
            _bitmap.Dispose();
        }
        finally { Monitor.Exit(_bitmap); }
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BlendFunction { public byte Operation, Flags, SourceConstantAlpha, AlphaFormat; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPelsPerMeter, YPelsPerMeter, ColorsUsed, ColorsImportant;
    }
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfoHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr place, ref NativePoint size, IntPtr source, ref NativePoint origin, uint key, ref BlendFunction blend, uint flags);
}

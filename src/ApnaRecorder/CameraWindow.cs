using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Live webcam picture on the screen while recording. Shows exactly the pictures that go into
/// the video: same background, same size, not mirrored. Windows always leaves this window
/// out of the recording, because the webcam is already in the video; else it would be there twice.
/// Can be dragged; the small x hides it. Never takes the keyboard focus.
/// </summary>
public sealed class CameraWindow : FloatingPanel
{
    private readonly Bitmap _bitmap;
    private readonly Size _design100; // of the webcam picture
    private bool _closed, _noted;
    private readonly SizeF _design;
    private readonly Rectangle _area;
    private readonly OverlayMask _shape;
    private long _paintedAt = Environment.TickCount64, _arrivedAt;

    /// <summary>New pictures come, but none was painted for 3 seconds.</summary>
    public bool IsStuck => Visible && _hasPicture && Environment.TickCount64 - Interlocked.Read(ref _arrivedAt) < 1000 && Environment.TickCount64 - _paintedAt > 3000;

    private int _arrived, _painted; // numbers of the newest picture and of the one on the screen
    private readonly System.Windows.Forms.Timer _look = new() { Interval = 15 };

    public event Action? HideClicked, FirstPicture;
    private bool _hasPicture;

    protected override SizeF DesignSize => _design;
    protected override bool MayBeSeen => false;

    /// <summary>This Windows would record the window, so it must not be shown.</summary>
    public bool WouldBeRecorded => !IsLeftOut;

    /// <summary>Bottom right corner of the recorded area, where the picture is in the video too.</summary>
    protected override Point Home(Rectangle area, Size size, int margin) =>
        new(_area.Right - size.Width - margin, _area.Bottom - size.Height - margin);

    /// <param name="picture">Size of the webcam picture in the video.</param>
    /// <param name="recorded">Recorded area on the screen.</param>
    /// <param name="zoom">Screen pixels per video pixel, above 1 when the video is made smaller than the screen.</param>
    public CameraWindow(Size picture, Rectangle recorded, double zoom, OverlayMask shape = OverlayMask.Rectangle)
    {
        _shape = shape;
        _design100 = picture;
        _bitmap = new Bitmap(picture.Width, picture.Height, PixelFormat.Format32bppRgb);
        _area = recorded;
        var screen = Screen.FromRectangle(recorded);
        float scale = ScaleOf(screen);
        // The half pixel keeps rounding from making the window one pixel too small.
        _design = new SizeF((float)(picture.Width * zoom + 0.5) / scale, (float)(picture.Height * zoom + 0.5) / scale);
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
        // The window looks for a new picture itself. A message per picture can get lost when Windows makes the window new, and then the
        // picture stood still for the rest of the recording; and on a slow PC the messages take the time of the clicks.
        _look.Tick += (_, _) => { int newest = Volatile.Read(ref _arrived); if (newest == _painted) return; _painted = newest; NewPicture(); };
        _look.Start();
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); CutShape(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); CutShape(); }

    private void CutShape()
    {
        if (_shape is OverlayMask.Rectangle or OverlayMask.Square || Width < 8 || Height < 8) return;
        using var path = Outline();
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    protected override GraphicsPath Outline()
    {
        if (_shape is OverlayMask.Rectangle or OverlayMask.Square) return base.Outline();
        var path = new GraphicsPath();
        if (_shape == OverlayMask.Rounded)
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

    /// <summary>Called on the camera thread with every new picture.</summary>
    public void ShowPicture(byte[] picture)
    {
        // The camera never waits for a window that is busy painting; the next picture comes soon.
        if (!Monitor.TryEnter(_bitmap, 5)) return;
        try
        {
            if (_closed || picture.Length != _design100.Width * _design100.Height * 4) return;
            var data = _bitmap.LockBits(new Rectangle(Point.Empty, _design100), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(picture, 0, data.Scan0, picture.Length); } finally { _bitmap.UnlockBits(data); }
            Interlocked.Increment(ref _arrived);
            Interlocked.Exchange(ref _arrivedAt, Environment.TickCount64);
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
        if (Visible) { Invalidate(); Update(); }
        if (_hasPicture) return;
        _paintedAt = Environment.TickCount64;
        _hasPicture = true;
        FirstPicture?.Invoke();
    }

    protected override void DrawBackground(Graphics g)
    {
        var state = g.Save();
        g.ResetTransform(); // real screen pixels, so at the same size nothing is scaled
        g.InterpolationMode = ClientSize == _design100 ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        // An error here would make Windows Forms paint a red cross from now on, whatever comes.
        try { lock (_bitmap) if (!_closed) { g.DrawImage(_bitmap, new Rectangle(Point.Empty, ClientSize)); _paintedAt = Environment.TickCount64; } }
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
        base.Dispose(disposing);
        if (disposing) lock (_bitmap) { _closed = true; _bitmap.Dispose(); }
    }
}

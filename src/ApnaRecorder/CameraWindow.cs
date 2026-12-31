using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// Live webcam picture on the screen while recording. Shows exactly the pictures that go into
/// the video: same background, same size, not mirrored. Windows leaves this window
/// out of the recording, so the webcam is never in the video twice.
/// Can be dragged; the small x hides it. Never takes the keyboard focus.
/// </summary>
public sealed class CameraWindow : FloatingPanel
{
    private readonly Bitmap _bitmap;
    private readonly SizeF _design;
    private readonly Rectangle _area;
    private readonly OverlayMask _shape;
    private int _painting; // 1 = a picture is on its way to the screen

    public event Action? HideClicked, FirstPicture;
    private bool _hasPicture;

    protected override SizeF DesignSize => _design;

    /// <summary>Bottom right corner of the recorded area, where the picture is in the video too.</summary>
    protected override Point Home(Rectangle area, Size size, int margin) =>
        new(_area.Right - size.Width - margin, _area.Bottom - size.Height - margin);

    /// <param name="picture">Size of the webcam picture in the video.</param>
    /// <param name="recorded">Recorded area on the screen.</param>
    /// <param name="zoom">Screen pixels per video pixel, above 1 when the video is made smaller than the screen.</param>
    public CameraWindow(Size picture, Rectangle recorded, double zoom, OverlayMask shape = OverlayMask.Rectangle)
    {
        _shape = shape;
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
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); CutShape(); }
    protected override void OnShown(EventArgs e) { base.OnShown(e); CutShape(); }

    private void CutShape()
    {
        if (_shape is OverlayMask.Rectangle or OverlayMask.Square || Width < 8 || Height < 8) return;
        using var path = new GraphicsPath();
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
        var old = Region;
        Region = new Region(path);
        old?.Dispose();
    }

    /// <summary>Called on the camera thread with every new picture.</summary>
    public void ShowPicture(byte[] picture)
    {
        lock (_bitmap)
        {
            if (IsDisposed || picture.Length != _bitmap.Width * _bitmap.Height * 4) return;
            var data = _bitmap.LockBits(new Rectangle(Point.Empty, _bitmap.Size), ImageLockMode.WriteOnly, _bitmap.PixelFormat);
            Marshal.Copy(picture, 0, data.Scan0, picture.Length);
            _bitmap.UnlockBits(data);
        }
        // If the window is busy only the newest picture is painted.
        if (Interlocked.Exchange(ref _painting, 1) == 1) return;
        try
        {
            if (IsHandleCreated) BeginInvoke(() => { _painting = 0; NewPicture(); });
            else _painting = 0;
        }
        catch (InvalidOperationException) { _painting = 0; /* closing */ }
    }

    private void NewPicture()
    {
        if (IsDisposed) return;
        if (Visible) { Invalidate(); Update(); }
        if (_hasPicture) return;
        _hasPicture = true;
        FirstPicture?.Invoke();
    }

    protected override void DrawBackground(Graphics g)
    {
        var state = g.Save();
        g.ResetTransform(); // real screen pixels, so at the same size nothing is scaled
        g.InterpolationMode = ClientSize == _bitmap.Size ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        lock (_bitmap) g.DrawImage(_bitmap, ClientRectangle);
        g.Restore(state);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) lock (_bitmap) _bitmap.Dispose();
    }
}

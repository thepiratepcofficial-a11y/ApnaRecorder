using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>"Test webcam": shows the live camera picture with the chosen background, as it will be in the video. Not visible in recordings.</summary>
public sealed class CameraPreviewForm : Form
{
    private readonly Size Picture;
    private readonly CameraFeed _feed;
    private readonly PictureBox _view = new() { Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Label _text = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 33 };
    private readonly Bitmap _bitmap;
    private byte[]? _shown;

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    public CameraPreviewForm(string ffmpeg, CameraDevice device, CameraLook look)
    {
        Picture = look.IsEqualSided ? new Size(480, 480) : new Size(640, 360);
        _bitmap = new Bitmap(Picture.Width, Picture.Height, PixelFormat.Format32bppArgb);
        _view.BackColor = look.HasOutline ? Color.FromArgb(205, 212, 222) : Color.Black;
        Text = "Webcam preview - " + device.Name;
        Font = new Font("Segoe UI", 10);
        ClientSize = new Size(Picture.Width, Picture.Height + 52);
        MinimumSize = new Size(420, 320);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;
        var bottom = new TableLayoutPanel { Dock = DockStyle.Bottom, Height = 52, ColumnCount = 2, Padding = new Padding(10, 6, 10, 6), BackColor = Color.White };
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottom.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 100));
        var close = new Button { Text = "Close", Dock = DockStyle.Fill };
        close.Click += (_, _) => Close();
        CancelButton = close;
        bottom.Controls.Add(_text, 0, 0);
        bottom.Controls.Add(close, 1, 0);
        Controls.Add(_view);
        Controls.Add(bottom);
        _view.Image = _bitmap;
        _text.Text = "Starting the camera...";
        _feed = new CameraFeed(ffmpeg, device, Picture, look);
        _timer.Tick += (_, _) => RefreshPicture();
        _timer.Start();
    }

    public void SetLook(CameraLook look) => _feed.Look = look;

    private void RefreshPicture()
    {
        _text.Text = _feed.State switch
        {
            CameraState.Running when _feed.EffectProblem is { } problem && _feed.Look.Background != CameraBackground.Original =>
                "The background cannot be changed on this PC: " + problem,
            CameraState.Running => "Camera works. (" + _feed.Description + ")",
            CameraState.Failed => Cameras.ProblemText(_feed.Error) + " Trying again...",
            _ => "Starting the camera..."
        };
        var picture = _feed.Latest;
        if (picture == null || picture == _shown) return;
        _shown = picture;
        var data = _bitmap.LockBits(new Rectangle(Point.Empty, Picture), ImageLockMode.WriteOnly, _bitmap.PixelFormat);
        Marshal.Copy(picture, 0, data.Scan0, picture.Length);
        _bitmap.UnlockBits(data);
        _view.Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, 0x11); // not in the recording
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _timer.Dispose();
        _feed.DisposeLater();
        _view.Image = null;
        _bitmap.Dispose();
    }
}

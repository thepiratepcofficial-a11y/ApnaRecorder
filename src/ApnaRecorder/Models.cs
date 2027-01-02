using System.Drawing;

namespace ApnaRecorder;

public enum CaptureKind
{
    Monitor,
    AllMonitors,
    Region,
    Window
}

public enum QualityPreset
{
    High,      // sharpest picture, bigger file
    Balanced,  // recommended default
    SmallFile  // smallest file, softer picture
}

/// <summary>Everything the user picked in the main window for one recording.</summary>
public sealed class RecordingSettings
{
    public CaptureKind Kind { get; set; } = CaptureKind.Monitor;

    /// <summary>Screen area for Monitor / AllMonitors / Region, in physical pixels.</summary>
    public Rectangle Area { get; set; }

    /// <summary>Monitor number for Desktop Duplication, -1 when it cannot capture this monitor.</summary>
    public int MonitorIndex { get; set; }

    /// <summary>Graphics card the monitor is connected to, when the PC has more than one. -1 = there is only one.</summary>
    public int MonitorAdapter { get; set; } = -1;

    /// <summary>Position of that monitor on the desktop, and its Windows handle.</summary>
    public Rectangle MonitorBounds { get; set; }
    public IntPtr MonitorHandle { get; set; }

    /// <summary>Capture method that won the smoothness test on this PC (Auto = not tested yet).</summary>
    public CaptureMethod PreferredMethod { get; set; } = CaptureMethod.Auto;

    /// <summary>Window handle for CaptureKind.Window.</summary>
    public IntPtr WindowHandle { get; set; }

    /// <summary>Known source size (window size when Kind == Window, else Area size).</summary>
    public Size SourceSize { get; set; }

    public int Fps { get; set; } = 30;
    /// <summary>Set while recording when this PC is too slow: convert the colours in the cheapest way.</summary>
    public bool SaveWork { get; set; }
    /// <summary>With a webcam: the plain FFmpeg inputs of v0.7.6, for a PC on which the better ones do not start. Found out by a test.</summary>
    public bool PlainInputs { get; set; }

    /// <summary>0 = native resolution, otherwise scale down to at most this height (1080 / 720 / 480).</summary>
    public int MaxHeight { get; set; }

    public QualityPreset Quality { get; set; } = QualityPreset.Balanced;

    public bool RecordCursor { get; set; } = true;

    public PointerLook Pointer { get; set; } = PointerLook.Windows;

    /// <summary>The pointer is painted by our FFmpeg filter (see <see cref="Pointers"/>), not by the capture. False only when
    /// that does not work on this PC.</summary>
    public bool EvenPointer { get; set; } = true;

    /// <summary>Draw a small ring where clicks happen (red = left, blue = right).</summary>
    public bool HighlightClicks { get; set; } = true;

    /// <summary>Zoom-in factor for Ctrl+Shift+Z during recording (1.5 / 2 / 3).</summary>
    public double ZoomFactor { get; set; } = 2.0;

    /// <summary>While zoomed in, re-center the zoom area when the mouse leaves it.</summary>
    public bool ZoomFollowMouse { get; set; } = true;

    public RecordingSettings Clone() => (RecordingSettings)MemberwiseClone();

    public bool RecordMicrophone { get; set; } = true;

    /// <summary>Remove noise and make the voice full and even, see <see cref="VoiceCleaner"/>. Done when saving.</summary>
    public bool ClearVoice { get; set; } = true;
    public string? MicrophoneDeviceId { get; set; }
    public double MicrophoneVolume { get; set; } = 1.0; // 0.0 - 1.5

    public bool RecordSystemAudio { get; set; } = true;
    public string? SystemDeviceId { get; set; }
    public double SystemVolume { get; set; } = 1.0; // 0.0 - 1.5

    /// <summary>Show the webcam in a small picture-in-picture box.</summary>
    public bool WebcamEnabled { get; set; }

    /// <summary>Where the webcam is in the video, the same as its live window on the screen: 0,0 = upper left corner, 1,1 = lower right corner.
    /// Without pixels, so it stays right for every size. Null = lower right corner with a small distance.</summary>
    public PointF? WebcamPlace { get; set; }

    public CameraDevice? Webcam { get; set; }

    /// <summary>Webcam picture a seventh of the video width instead of a tenth.</summary>
    public bool WebcamMedium { get; set; }

    /// <summary>Background of the webcam picture: as it is, blurred, or one colour.</summary>
    public CameraLook WebcamLook { get; set; } = CameraLook.Original;

    /// <summary>Named pipe that delivers the camera pictures, see <see cref="CameraPipe"/>.</summary>
    public string? WebcamPipeName { get; set; }

    public string OutputFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ApnaRecorder");

    /// <summary>Encoder chosen by the hardware probe, e.g. h264_qsv. Null = probe on start.</summary>
    public string? Encoder { get; set; }
}

public sealed record AudioDeviceInfo(string Id, string Name);

public sealed record WindowInfo(IntPtr Handle, string Title)
{
    public override string ToString() => Title;
}

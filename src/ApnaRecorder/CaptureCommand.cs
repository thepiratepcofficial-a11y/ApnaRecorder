using System.Globalization;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// The ways a picture can travel from the screen to the H.264 encoder,
/// lightest first. <see cref="Auto"/> means "use the first one that works".
/// </summary>
public enum CaptureMethod
{
    Auto,
    GpuDirect,   // Desktop Duplication -> GPU scale/convert -> encoder, nothing touches the CPU
    GpuCopy,     // same, but the small NV12 picture is copied once (Quick Sync needs this)
    WgcCopy,     // Windows.Graphics.Capture instead of Desktop Duplication (Windows 11, single windows)
    WgcConvert,  // the same capture, but converted on the CPU: for graphics chips that cannot convert (Intel HD 520)
    CpuConvert,  // full BGRA picture is copied and converted on the CPU
    Gdi          // old GDI capture, works everywhere, heaviest
}

/// <summary>Builds the FFmpeg command line for one capture segment.</summary>
public static class CaptureCommand
{
    // Prints the clock time of the first captured frame to the log, so audio can be
    // lined up exactly. Print level 16 = "error", because the log level is "error".
    // Then again for every 15th, so the app knows how many pictures really come from the screen.
    private const string FirstFrameClock = "setpts='if(mod(N,15),PTS,PTS+0*print(time(0),16))'";
    public const int CountEvery = 15;

    // The GPU video processor writes BT.601 limited range; swscale is told to write BT.709.
    private const string GpuColour = "setparams=range=tv:colorspace=smpte170m:color_primaries=bt709:color_trc=bt709,setsar=1";
    private const string CpuColour = "setparams=range=tv:colorspace=bt709:color_primaries=bt709:color_trc=bt709,setsar=1";

    public static string FriendlyName(CaptureMethod method) => method switch
    {
        CaptureMethod.GpuDirect => "GPU only (fastest)",
        CaptureMethod.GpuCopy => "GPU capture and colour conversion",
        CaptureMethod.WgcCopy => "Windows Graphics Capture (GPU)",
        CaptureMethod.WgcConvert => "Windows Graphics Capture, CPU conversion",
        CaptureMethod.CpuConvert => "GPU capture, CPU conversion (heavier)",
        CaptureMethod.Gdi => "GDI capture (slowest)",
        _ => "automatic"
    };

    /// <summary>
    /// Seen on this PC: Windows paints its own mouse pointer into the pictures of Desktop Duplication.
    /// Then that way is not used any more when ApnaRecorder paints the pointer.
    /// </summary>
    public static bool PointerInPicture { get; set; }

    /// <summary>Methods worth trying for these settings, best first. Never empty.</summary>
    public static List<CaptureMethod> Candidates(RecordingSettings s)
    {
        var list = new List<CaptureMethod>();
        int build = Environment.OSVersion.Version.Build;
        bool oneMonitor = s.Kind is CaptureKind.Monitor or CaptureKind.Region;
        bool ownPointer = s.RecordCursor && s.EvenPointer;
        bool avoidDuplication = PointerInPicture && (ownPointer || !s.RecordCursor);
        // Older Windows draws a yellow border around the screen (not in the video), so there only when it is really needed.
        bool windowsCapture = s.Kind != CaptureKind.AllMonitors && (build >= 22000 || build >= 19041 && avoidDuplication);
        // ApnaRecorder paints the pointer itself, so the capture must deliver the screen without one. Only Windows
        // Graphics Capture promises that. With Desktop Duplication Windows may paint its own pointer into the picture.
        if (windowsCapture && (ownPointer || avoidDuplication)) list.Add(CaptureMethod.WgcCopy);
        if (oneMonitor && s.MonitorIndex >= 0 && !avoidDuplication)
        {
            // The pointer can only be painted in normal memory.
            if (Ffmpeg.AcceptsGpuFrames(s.Encoder!) && !s.WebcamEnabled && !ownPointer) list.Add(CaptureMethod.GpuDirect);
            list.Add(CaptureMethod.GpuCopy);
        }
        if (windowsCapture && !list.Contains(CaptureMethod.WgcCopy)) list.Add(CaptureMethod.WgcCopy);
        // Only the copy and the colours are left to the processor. Still much lighter than GDI, which has to ask Windows for every picture.
        if (windowsCapture) list.Add(CaptureMethod.WgcConvert);
        if (oneMonitor && s.MonitorIndex >= 0 && !avoidDuplication) list.Add(CaptureMethod.CpuConvert);
        list.Add(CaptureMethod.Gdi);
        return list;
    }

    /// <param name="seconds">Stop by itself after this long (used by probes and the smoothness test).</param>
    public static string Build(RecordingSettings s, CaptureMethod method, string outputPath, double? seconds = null)
    {
        var (w, h) = TargetSize(s);
        string pix = Ffmpeg.InputPixelFormat(s.Encoder!);
        var sb = new StringBuilder("-hide_banner -loglevel error -nostats -progress pipe:1 -stats_period 0.2 -y "); // also how often it looks for commands
        bool webcam = s.WebcamEnabled && s.WebcamPipeName != null;
        string gpuConvert = $"scale_d3d11=width={w}:height={h}:format=nv12";
        // Same size and the PC is too slow: taking one colour for each 2x2 pixels instead of their mean saves a third of this work.
        // Coloured thin lines get a little less exact, text stays as sharp.
        string how = s.SaveWork && s.SourceSize.Width == w && s.SourceSize.Height == h ? "neighbor" : "bilinear";
        string cpuConvert = $"scale={w}:{h}:flags={how}:out_color_matrix=bt709:out_range=tv,format={pix},{CpuColour}";
        // Steps that hold pictures of the graphics card, and the steps after them.
        var (onGpu, after) = method switch
        {
            CaptureMethod.GpuDirect => ("", $"{gpuConvert},{GpuColour}"),
            CaptureMethod.GpuCopy => ($"{gpuConvert},hwdownload,format=nv12,", $"{GpuColour},format={pix}"),
            // Windows delivers frames at the monitor rate; keep only the ones we need before converting.
            CaptureMethod.WgcCopy => ($"fps={s.Fps},{gpuConvert},hwdownload,format=nv12,", $"{GpuColour},format={pix}"),
            CaptureMethod.WgcConvert => ($"fps={s.Fps},hwdownload,format=bgra,", cpuConvert),
            CaptureMethod.CpuConvert => ("hwdownload,format=bgra,", cpuConvert),
            _ => ("", cpuConvert)
        };
        // With a webcam the screen pictures wait a moment for the camera. The capture owns only 8 pictures
        // on the graphics card and stops when all are waiting, so there they are copied to normal memory
        // at once, inside the capture source. The clock is read there too: FFmpeg opens the camera pipe
        // after the screen, so further down the first picture would already be old. GDI is normal memory anyway.
        // Also without a pipe name: the tests that choose the capture method must run the same command.
        bool inSource = s.WebcamEnabled && method != CaptureMethod.Gdi;
        // FFmpeg pauses an input while it waits for another one. The screen waits about 0.1 s for each webcam picture, and a capture that
        // is paused loses pictures: with a webcam only a quarter of them came at 60 per second, on every PC. This option (our patch 0007)
        // says that the inputs are live, and lets 16 pictures wait. Not without a webcam: pictures on the graphics card are only 8.
        if (webcam && !s.PlainInputs) sb.Append("-thread_queue_size 16 ");
        AppendScreenInput(sb, s, method, w, h, inSource ? $",{FirstFrameClock},{onGpu}".TrimEnd(',') : "");
        string chain = inSource ? after : $"{FirstFrameClock},{onGpu}{after}";

        // Last step, above the webcam, so the pointer is never hidden. It also makes the frame rate constant.
        string pointer = s.RecordCursor && s.EvenPointer ? "," + Pointers.Filter(s, method) : "";

        if (webcam)
        {
            var cam = WebcamBox(s);
            sb.Append($"-probesize 32 -analyzeduration 0 -f matroska " + // raw pictures, each with its own time
                      $"-i \\\\.\\pipe\\{s.WebcamPipeName} ");
            sb.Append($"-filter_complex \"[0:v]{chain}[bg];" +
                      $"[1:v]setsar=1,format=yuva420p[cam];" +
                      $"[bg][cam]overlay={cam.X}:{cam.Y}:format=yuv420:eof_action=repeat,format={pix}{pointer}[v]\" -map \"[v]\" ");
        }
        else
        {
            sb.Append($"-vf \"{chain}{pointer}\" ");
        }

        // Constant frame rate: small timing jitter of single frames is evened out.
        sb.Append(CultureInfo.InvariantCulture, $"-fps_mode cfr -r {s.Fps} ");
        sb.Append(EncoderArgs(s, w, h));
        if (seconds is { } limit) sb.Append(CultureInfo.InvariantCulture, $"-t {limit:0.###} ");
        // If the PC loses power, everything up to the last few seconds stays playable.
        sb.Append($"-an -video_track_timescale {TimeScale} -flush_packets 1 -movflags +hybrid_fragmented ");
        sb.Append(Ffmpeg.Quote(outputPath));
        return sb.ToString();
    }

    /// <summary>
    /// Units per second in every video file. Parts with different pictures per second can only be joined when they count time the same way:
    /// FFmpeg would choose 15360 for 60 and 30 pictures, but 10240 for 20, and a part would run at the wrong speed.
    /// </summary>
    public const int TimeScale = 15360;

    /// <summary>Same encoder settings for capture and for zoom rendering, so the parts can be joined without re-encoding.</summary>
    public static string EncoderArgs(RecordingSettings s, int w, int h)
    {
        int kbps = Ffmpeg.BitrateKbps(w, h, s.Fps, s.Quality);
        return string.Create(CultureInfo.InvariantCulture,
            $"{Ffmpeg.CodecArgs(s.Encoder!)} -b:v {kbps}k -maxrate {kbps * 3 / 2}k -bufsize {kbps * 2}k -g {s.Fps * 2} ");
    }

    /// <summary>Colour tags of the finished recording, repeated when zoomed parts are rendered.</summary>
    public static string ColourTags(CaptureMethod method) =>
        method is CaptureMethod.GpuDirect or CaptureMethod.GpuCopy or CaptureMethod.WgcCopy ? GpuColour : CpuColour;

    private static void AppendScreenInput(StringBuilder sb, RecordingSettings s, CaptureMethod method, int w, int h, string sourceFilter)
    {
        var inv = CultureInfo.InvariantCulture;
        int cursor = s.RecordCursor && !s.EvenPointer ? 1 : 0; // otherwise there would be two
        string adapter = s.MonitorAdapter >= 0 ? $"adapter={s.MonitorAdapter}:" : "";
        int areaW = Even(s.Area.Width), areaH = Even(s.Area.Height);
        switch (method)
        {
            case CaptureMethod.GpuDirect:
            case CaptureMethod.GpuCopy:
            case CaptureMethod.CpuConvert:
                sb.Append(inv, $"-f lavfi -i \"ddagrab={adapter}output_idx={s.MonitorIndex}:framerate={s.Fps}:draw_mouse={cursor}");
                if (s.Kind == CaptureKind.Region)
                {
                    // Cut the area out on the GPU, before anything is copied.
                    int x = Math.Max(0, s.Area.X - s.MonitorBounds.X), y = Math.Max(0, s.Area.Y - s.MonitorBounds.Y);
                    sb.Append(inv, $":video_size={areaW}x{areaH}:offset_x={x}:offset_y={y}");
                }
                sb.Append(sourceFilter).Append("\" ");
                break;

            case CaptureMethod.WgcCopy:
            case CaptureMethod.WgcConvert:
                if (s.Kind == CaptureKind.Window)
                {
                    // Keeps working when the window is resized: it is fitted into the first size.
                    sb.Append(inv, $"-f lavfi -i \"gfxcapture={adapter}hwnd={s.WindowHandle.ToInt64()}:capture_cursor={cursor}:" +
                                   $"max_framerate=120:width={w}:height={h}:resize_mode=scale_aspect{sourceFilter}\" ");
                    break;
                }
                sb.Append(inv, $"-f lavfi -i \"gfxcapture={adapter}hmonitor={s.MonitorHandle.ToInt64()}:capture_cursor={cursor}:max_framerate=120");
                if (s.Kind == CaptureKind.Region)
                {
                    int left = Math.Max(0, s.Area.X - s.MonitorBounds.X), top = Math.Max(0, s.Area.Y - s.MonitorBounds.Y);
                    int right = Math.Max(0, s.MonitorBounds.Width - left - areaW), bottom = Math.Max(0, s.MonitorBounds.Height - top - areaH);
                    sb.Append(inv, $":crop_left={left}:crop_top={top}:crop_right={right}:crop_bottom={bottom}:width={areaW}:height={areaH}");
                }
                else if (method == CaptureMethod.WgcConvert && w < s.SourceSize.Width)
                    sb.Append(inv, $":width={w}:height={h}:resize_mode=scale"); // made smaller by the graphics chip, so less has to be copied
                sb.Append(sourceFilter).Append("\" ");
                break;

            default:
                sb.Append(inv, $"-f gdigrab -framerate {s.Fps} -draw_mouse {cursor} ");
                if (s.Kind == CaptureKind.Window)
                    sb.Append(inv, $"-i hwnd={s.WindowHandle.ToInt64()} ");
                else
                    sb.Append(inv, $"-offset_x {s.Area.X} -offset_y {s.Area.Y} -video_size {areaW}x{areaH} -i desktop ");
                break;
        }
    }

    /// <summary>Size of the finished video.</summary>
    public static (int W, int H) TargetSize(RecordingSettings s)
    {
        int w = s.SourceSize.Width, h = s.SourceSize.Height;
        if (w <= 0 || h <= 0) { w = 1920; h = 1080; }
        if (s.MaxHeight > 0 && h > s.MaxHeight)
        {
            w = (int)Math.Round(w * (double)s.MaxHeight / h);
            h = s.MaxHeight;
        }
        return (Even(w), Even(h));
    }

    /// <summary>Webcam picture inside the video, always completely visible. Small = a tenth of the width, medium = a seventh.</summary>
    public static Rectangle WebcamBox(RecordingSettings s)
    {
        var (w, h) = TargetSize(s);
        int camW = Math.Min(Even(s.WebcamMedium ? Math.Clamp(w / 7, 200, 540) : Math.Clamp(w / 10, 144, 384)), Even(w));
        int camH = Math.Min(Even(camW * 9 / 16), Even(h));
        if (s.WebcamLook.IsEqualSided) camW = camH = Math.Min(Even(camW * 3 / 4), Even(h)); // about as much area as the wide picture
        int freeW = Math.Max(0, w - camW), freeH = Math.Max(0, h - camH);
        static int At(float part, int free) => (int)Math.Round(Math.Clamp(part, 0, 1) * free / 2) * 2;
        return s.WebcamPlace is { } p ? new Rectangle(At(p.X, freeW), At(p.Y, freeH), camW, camH)
            : new Rectangle(Even(Math.Max(0, freeW - 16)), Even(Math.Max(0, freeH - 16)), camW, camH);
    }

    public static int Even(int v) => v <= 0 ? 0 : Math.Max(2, v - v % 2);
}

using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ApnaRecorder;

public sealed partial class MainForm : Form
{
    // ------------------------------------------------------------ controls
    private readonly FlatCombo _sourceKind = new(); // shown as four large cards
    private readonly FlatCombo _monitor = new(), _window = new();
    private readonly FlatButton _refreshWindows = new() { Text = "Refresh", Icon = "refresh" };
    private readonly FlatButton _selectRegion = new() { Text = "Select area...", Icon = "area" };
    private readonly Label _regionLabel = Plain("No area selected");

    private readonly FlatCombo _quality = new(), _fps = new(), _resolution = new(), _zoomFactor = new();
    private readonly Label _slowPc = Plain(), _blurHint = Plain();
    private readonly Toggle _cursor = new() { Text = "Record mouse pointer", Checked = true };
    private readonly Toggle _highlight = new() { Text = "Show clicks", Hint = "Left click red, right click blue", Checked = true };
    private readonly Toggle _zoomFollow = new() { Text = "Zoom follows the mouse" };
    private readonly FlatButton _zoomPreview = new() { Text = "Zoom preview", Icon = "mon" };
    private readonly FlatButton _zoom = new() { Text = "Zoom in", Icon = "zoomin", Enabled = false };

    private readonly Toggle _micOn = new() { Text = "Record microphone", Checked = true };
    private readonly FlatCombo _micDevice = new(), _systemDevice = new();
    private readonly FlatSlider _micVolume = new(), _systemVolume = new();
    private readonly Toggle _systemOn = new() { Text = "Record PC sound", Hint = "Videos, music, games, calls", Checked = true };
    private readonly Toggle _clearVoice = new() { Text = "Clear voice", Hint = "Takes out fan and room noise", Checked = true };
    private readonly FlatButton _testMic = new() { Text = "Test microphone", Icon = "mic" };
    private readonly FlatButton _testSpeaker = new() { Text = "Test speaker", Icon = "speaker" };
    private readonly FlatButton _detect = new() { Text = "Detect devices", Icon = "refresh" };

    private readonly Toggle _webcamOn = new() { Text = "Record webcam", Hint = "Small picture in the corner of the video" };
    private readonly FlatCombo _webcamDevice = new(), _webcamSize = new(), _webcamBackground = new(), _webcamShape = new(), _webcamBorder = new();
    private readonly WebcamSketch _sketch = new();
    private readonly FlatButton _webcamBorderColour = new() { Text = "Border colour" };
    private Color _borderColour = Color.White;
    private readonly FlatButton _webcamColour = new() { Text = "Background colour" };
    private readonly FlatButton _testWebcam = new() { Text = "Test webcam (live picture)", Icon = "cam" };

    private readonly FlatButton _checkPc = new() { Text = "Check my PC", Icon = "check" };
    private readonly FlatButton _checkPcToo = new() { Text = "Check my PC", Icon = "check", Look = ButtonLook.Main };
    private readonly Toggle _minimizeOnStart = new() { Text = "Minimize this window", Checked = true };
    private readonly FlatCombo _countdown = new();
    private static readonly int[] CountdownSeconds = { 0, 3, 5, 10 };
    private Countdown? _counting;
    private bool _starting, _cancelStart;

    private readonly FlatButton _shot = new() { Text = "Take screenshot", Icon = "shot", Look = ButtonLook.Main };
    private readonly FlatCombo _shotKind = new(), _shotDelay = new();
    private static readonly int[] ShotSeconds = { 0, 3, 5, 10 };
    private readonly Toggle _shotCopy = new() { Text = "Also copy it", Hint = "Ready to paste with Ctrl+V", Checked = true };
    private readonly FlatButton _shotOpen = new() { Text = "Screenshot folder", Icon = "folder" };
    private string _shotFolder = Screenshot.DefaultFolder;
    private readonly Toggle _panelsInShot = new() { Text = "Show them in screenshots", Hint = "On: also in the picture.  Off: only your screen", Checked = true };
    private readonly Toggle _panelsInVideo = new() { Text = "Show them in the video", Hint = "On: also in the video.  Off: only you see them" };
    private readonly Label _panelsText = Plain();
    private bool _shooting;

    private readonly TextBox _outputFolder = new() { BorderStyle = BorderStyle.FixedSingle };
    private readonly FlatButton _browse = new() { Text = "Change...", Icon = "folder" };
    private readonly Toggle _dark = new() { Text = "Dark colours" };

    private readonly FlatButton _start = new() { Text = "Start recording", Icon = "rec", Look = ButtonLook.Record };
    private readonly FlatButton _pause = new() { Text = "Pause", Icon = "pause", Enabled = false };
    private readonly FlatButton _stop = new() { Text = "Stop", Icon = "stop", Look = ButtonLook.Record, Enabled = false };
    private readonly Label _timer = new() { Text = "00:00:00", AutoSize = true };
    private readonly Label _status = new() { Text = "Ready.", AutoSize = false, UseMnemonic = false };
    private readonly Label _summary = new() { AutoSize = false, UseMnemonic = false, AutoEllipsis = true };
    private readonly Label _encoderLabel = Plain("Video encoder: looking...");

    private readonly VideoList _history = new();
    private readonly Label _noVideos = Plain("Nothing recorded yet. Your videos appear here after the first recording.");
    private readonly FlatButton _openFolder = new() { Text = "Open folder", Icon = "folder" };
    private readonly FlatButton _editOther = new() { Text = "Edit another video...", Icon = "edit" };
    private readonly FlatButton _report = new() { Text = "Last recording report", Icon = "report" };
    private readonly FlatButton _pointer = new() { Text = "Pointer look...", Icon = "mouse" };
    private PointerLook _pointerLook = PointerLook.Windows;
    private readonly FlatButton _editVideo = new() { Text = "Video editor", Icon = "edit", Look = ButtonLook.Editor };

    private static Label Plain(string text = "") => new() { Text = text, AutoSize = false, UseMnemonic = false };

    // --------------------------------------------------------------- state
    private readonly List<Screen> _screens = new();
    private List<WindowInfo> _windows = new();
    private List<AudioDeviceInfo> _mics = new();
    private List<AudioDeviceInfo> _speakers = new();
    private Rectangle? _region;
    private string? _ffmpegPath;
    private string? _encoder;
    private RecorderEngine? _engine;
    private ClickHighlighter? _clicks;
    private DrawOverlay? _drawing;
    private AudioDeviceWatcher? _audioWatcher;
    private CaptureMethod _preferredMethod = CaptureMethod.Auto;
    private bool _busy; // starting or stopping: ignore further hotkeys
    private OverlayBar? _bar;
    private NotifyIcon? _tray;
    private List<CameraDevice> _webcams = new();
    private bool _wantWebcam; // the user's last choice, kept while no camera is connected
    private bool _pauseBusy, _cameraProblemShown, _effectProblemShown;
    private CameraPreviewForm? _cameraPreview;
    private CameraWindow? _cameraWindow;
    private PointF? _cameraPlace; // where the user dragged it to, also for the next recordings
    private AreaFrame? _frame;
    private RecordingSettings? _recorded;
    private NotePanel? _note;
    private bool _showCamera = true; // live webcam picture on the screen while recording

    /// <summary>Version from ApnaRecorder.csproj, e.g. 0.8.3.</summary>
    public static readonly string Version = Application.ProductVersion.Split('+')[0];
    private DateTime _lastZoomRecenterUtc = DateTime.MinValue;
    private readonly System.Windows.Forms.Timer _deviceTimer = new() { Interval = 1200 }; // waits until Windows has finished connecting a device
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 200 }; // smooth level animation

    private static string SettingsPath => Path.Combine(StorePackage.DataFolder, "settings.json");

    public MainForm()
    {
        Text = _caption = $"ApnaRecorder {Version} - free HD screen recorder";
        ClientSize = new Size(this.Dpi(1180), this.Dpi(830));
        MinimumSize = new Size(this.Dpi(620), this.Dpi(480));
        // Small laptop screens: use the height that is there, the pages scroll.
        var desk = Screen.PrimaryScreen!.WorkingArea;
        Size = new Size(Math.Min(Width, desk.Width), Math.Min(Height, desk.Height));
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10);
        Icon = MakeAppIcon();
        SetupTrayIcon();

        BuildLayout();
        LoadChoices();
        LoadSettings();
        UseColours();
        WebcamLookChanged();
        WebcamOutlineChanged();
        RefreshHistory();

        _uiTimer.Tick += (_, _) => UpdateTimer();
        _sourceKind.SelectedIndexChanged += (_, _) => UpdateSourceControls();
        _selectRegion.Click += (_, _) => PickRegion();
        _refreshWindows.Click += (_, _) => LoadWindows();
        _browse.Click += (_, _) => BrowseFolder();
        _start.Click += async (_, _) => await StartRecordingAsync();
        _pause.Click += async (_, _) => await PauseOrResumeAsync();
        _zoom.Click += (_, _) => ToggleZoom();
        _stop.Click += async (_, _) => await StopRecordingAsync();
        _openFolder.Click += (_, _) => OpenFolder();
        _report.Click += (_, _) =>
        {
            if (File.Exists(RecorderEngine.ReportPath)) Process.Start(new ProcessStartInfo(RecorderEngine.ReportPath) { UseShellExecute = true });
            else _status.Text = "No recording was made yet.";
        };
        _editVideo.Click += (_, _) => OpenEditor(Array.Empty<string>());
        _editOther.Click += (_, _) => EditOtherVideo();
        _history.PlayClicked += OpenSelectedRecording;
        _history.EditClicked += () => { if (SelectedRecording is { } file) OpenEditor(new[] { file }); };
        _dark.CheckedChanged += (_, _) => { Ui.UseDark(_dark.Checked); UseColours(); };
        _checkPcToo.Click += async (_, _) => await CheckMyPcAsync();
        _shot.Click += async (_, _) => await TakeScreenshotAsync();
        _shotOpen.Click += (_, _) =>
        {
            var menu = new ContextMenuStrip();
            menu.Items.Add("Open the folder with the screenshots", null, (_, _) => { Directory.CreateDirectory(_shotFolder); Process.Start(new ProcessStartInfo(_shotFolder) { UseShellExecute = true }); });
            menu.Items.Add("Save screenshots in another folder...", null, (_, _) =>
            {
                using var dialog = new FolderBrowserDialog { SelectedPath = _shotFolder };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                _shotFolder = dialog.SelectedPath;
                _status.Text = "Screenshots are saved in " + _shotFolder;
            });
            menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
            menu.Show(_shotOpen, 0, _shotOpen.Height);
        };
        _panelsInShot.CheckedChanged += (_, _) => ShowPanelsText();
        FloatingPanel.ShowInVideo(_panelsInVideo.Checked); // the saved choice was loaded above
        _panelsInVideo.CheckedChanged += (_, _) => { FloatingPanel.ShowInVideo(_panelsInVideo.Checked); ShowPanelsText(); };
        ShowPanelsText();
        _detect.Click += async (_, _) => await DetectDevicesAsync();
        _deviceTimer.Tick += async (_, _) =>
        {
            _deviceTimer.Stop();
            if (_engine == null) await RefreshDevicesAsync();
        };
        _history.DoubleClick += (_, _) => OpenSelectedRecording();
        _testMic.Click += async (_, _) => await TestMicrophoneAsync();
        _testSpeaker.Click += (_, _) => TestSpeaker();
        _testWebcam.Click += (_, _) => TestWebcam();
        _webcamBackground.SelectedIndexChanged += (_, _) =>
        {
            if (PcFit.Small && _webcamBackground.SelectedIndex == (int)CameraBackground.Blur && !_blurAnyway)
            {
                if (!_blurTakenOut) { _blurTakenOut = true; _webcamBackground.SelectedIndex = 0; return; }
                _blurAnyway = true; // chosen once more, although it was explained
            }
            WebcamLookChanged();
            ShowBlurHint();
        };
        ShowBlurHint();
        _webcamColour.Click += (_, _) => ChooseWebcamColour();
        _webcamShape.SelectedIndexChanged += (_, _) => WebcamOutlineChanged();
        _webcamBorder.SelectedIndexChanged += (_, _) => WebcamOutlineChanged();
        _webcamBorderColour.Click += (_, _) =>
        {
            using var dialog = new ColorDialog { Color = _borderColour, FullOpen = true };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            _borderColour = dialog.Color;
            WebcamOutlineChanged();
        };
        _checkPc.Click += async (_, _) => await CheckMyPcAsync();
        _zoomPreview.Click += (_, _) =>
        {
            double factor = _zoomFactor.SelectedIndex switch { 0 => 1.5, 2 => 3.0, _ => 2.0 };
            new ZoomPreviewForm(factor).Show(this);
        };
        _pointer.Click += (_, _) =>
        {
            using var form = new PointerForm(_pointerLook);
            if (form.ShowDialog(this) != DialogResult.OK) return;
            _pointerLook = form.Look;
            _cursor.Checked = true;
            _status.Text = $"Mouse pointer in the next recordings: {_pointerLook.Shape}, {_pointerLook.Percent} %.";
        };
        FormClosing += OnFormClosing;

        Shown += async (_, _) =>
        {
            StorePackage.AskForCaptureWithoutBorder();
            SystemInterop.DisablePowerThrottling(Process.GetCurrentProcess());
            await DetectEncoderAsync();
            // Called on another thread by Windows, so go through the message queue.
            _audioWatcher = new AudioDeviceWatcher(DevicesChanged);
            _prepareTimer.Tick += async (_, _) => await PrepareAsync();
            _prepareTimer.Start();
            await PrepareAsync();
        };
    }

    private void LoadChoices()
    {
        LoadMonitors();
        LoadWindows();

        LoadAudioDevices();

        _outputFolder.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ApnaRecorder");
        UpdateSourceControls();
    }

    private void LoadMonitors()
    {
        _screens.Clear();
        _monitor.Items.Clear();
        _screens.AddRange(Screen.AllScreens);
        for (int i = 0; i < _screens.Count; i++)
        {
            var b = _screens[i].Bounds;
            _monitor.Items.Add($"Monitor {i + 1}: {b.Width} x {b.Height}" +
                               (_screens[i].Primary ? " (main)" : "") + $"  at {b.X},{b.Y}");
        }
        if (_monitor.Items.Count > 0) _monitor.SelectedIndex = 0;
    }

    /// <summary>Fills the microphone and speaker lists again and keeps the user's choice where possible.</summary>
    private void LoadAudioDevices()
    {
        string? mic = _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null;
        string? speaker = _systemDevice.SelectedIndex > 0 ? _speakers[_systemDevice.SelectedIndex - 1].Id : null;
        _mics = AudioDevices.Microphones();
        _speakers = AudioDevices.Speakers();
        Fill(_micDevice, _mics, mic, "(Default microphone)", "(No microphone found - press Detect devices)", _micOn);
        Fill(_systemDevice, _speakers, speaker, "(Default speakers)", "(No speakers detected)", _systemOn);

        static void Fill(ComboBox box, List<AudioDeviceInfo> devices, string? chosen, string standard, string none, CheckBox on)
        {
            box.Items.Clear();
            box.Items.Add(devices.Count > 0 ? standard : none);
            foreach (var d in devices) box.Items.Add(d.Name);
            box.SelectedIndex = devices.FindIndex(d => d.Id == chosen) + 1;
            bool wasMissing = !on.Enabled;
            on.Enabled = devices.Count > 0;
            if (devices.Count == 0) on.Checked = false;
            else if (wasMissing) on.Checked = true; // just connected: the user surely wants to use it
        }
    }

    // ------------------------------------------------------- device changes

    private void DevicesChanged()
    {
        try { BeginInvoke(() => { _deviceTimer.Stop(); _deviceTimer.Start(); }); }
        catch (InvalidOperationException) { /* window is closing */ }
    }

    private async Task RefreshDevicesAsync()
    {
        int mics = _mics.Count, cams = _webcams.Count;
        LoadAudioDevices();
        await DetectWebcamsAsync();
        if (_mics.Count > mics) _status.Text = "Microphone connected and ready.";
        else if (_webcams.Count > cams) _status.Text = "Webcam connected and ready.";
    }

    private async Task DetectDevicesAsync()
    {
        _detect.Enabled = false;
        _status.Text = "Looking for microphone and webcam...";
        try
        {
            await RefreshDevicesAsync();
            var mic = _mics.Count > 0 ? null : DeviceHelp.Microphone();
            var cam = _webcams.Count > 0 ? null : DeviceHelp.Webcam();
            var text = "Microphone: " + (mic?.Text ?? string.Join(", ", _mics.Select(m => m.Name))) +
                       "\n\nWebcam: " + (cam?.Text ?? string.Join(", ", _webcams.Select(c => c.Name)));
            var page = mic?.SettingsPage ?? cam?.SettingsPage;
            _status.Text = "Device check done.";
            if (page == null)
                MessageBox.Show(this, text, "ApnaRecorder - devices", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (MessageBox.Show(this, text + "\n\nOpen the right Windows settings page now?", "ApnaRecorder - devices",
                         MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                Process.Start(page.StartsWith("ms-settings:", StringComparison.Ordinal)
                    ? new ProcessStartInfo(page) { UseShellExecute = true }
                    : new ProcessStartInfo("control.exe", page + ",,1") { UseShellExecute = true }); // 1 = Recording tab
        }
        catch (Exception ex) { _status.Text = "Device check failed: " + ex.Message; }
        finally { _detect.Enabled = true; }
    }

    private void LoadWindows()
    {
        _windows = WindowEnumerator.ListVisibleWindows();
        _window.Items.Clear();
        foreach (var w in _windows) _window.Items.Add(w.Title);
        if (_window.Items.Count > 0) _window.SelectedIndex = 0;
    }

    private void UpdateSourceControls()
    {
        int kind = _sourceKind.SelectedIndex;
        _sourceCard.Show(_monitor, kind == 0);
        _sourceCard.Show(_window, kind == 3);
        _sourceCard.Show(_refreshWindows, kind == 3);
        _sourceCard.Show(_selectRegion, kind == 2);
        _sourceCard.Show(_regionLabel, kind is 1 or 2);
        _regionLabel.Text = kind == 1 ? "All monitors side by side in one video." : _region is { } area ? $"Area: {area.Width} x {area.Height} at {area.X},{area.Y}" : "No area selected";
        _pages[0].Arrange();
    }

    private void PickRegion()
    {
        Hide();
        Application.DoEvents();
        Thread.Sleep(300); // let the window disappear before the desktop picture is taken
        try
        {
            using var form = new RegionSelectForm();
            if (form.ShowDialog() == DialogResult.OK && form.SelectedArea is { } area)
            {
                _region = area;
                UpdateSourceControls();
            }
        }
        finally { Show(); Activate(); }
    }

    private void BrowseFolder()
    {
        using var dialog = new FolderBrowserDialog { SelectedPath = _outputFolder.Text };
        if (dialog.ShowDialog(this) == DialogResult.OK)
            _outputFolder.Text = dialog.SelectedPath;
    }

    // ------------------------------------------------------------- recording

    private async Task DetectEncoderAsync()
    {
        _ffmpegPath = Ffmpeg.Locate();
        if (_ffmpegPath == null)
        {
            _encoderLabel.Text = "Video encoder: FFmpeg not found!";
            _status.Text = "FFmpeg is missing. Run scripts\\fetch-ffmpeg.ps1 once, " +
                           "or put the ffmpeg folder next to ApnaRecorder.exe.";
            _start.Enabled = false;
            return;
        }
        StartCache.Load(_ffmpegPath);
        // Known from last time: usable at once. The list of cameras is read again below.
        _encoder ??= StartCache.Get("encoder", "best");
        if (_webcams.Count == 0 && StartCache.Get("cameras", "all") is { Length: > 0 } cameras) ShowWebcams(cameras.Split('|').Select(c => c.Split('*')).Where(c => c.Length == 3)
            .Select(c => new CameraDevice(c[0], c[1].Length > 0 ? c[1] : null, c[2].Length > 0 ? c[2] : null)).ToList());
        try
        {
            if (_encoder != null && Ffmpeg.IsHardwareEncoder(_encoder))
                _ = Ffmpeg.RunAsync(_ffmpegPath, "-hide_banner -version", TimeSpan.FromSeconds(20)); // Windows has the program in memory then
            else if (await Ffmpeg.ProbeEncoderAsync(_ffmpegPath) is { } found)
                StartCache.Set("encoder", "best", _encoder = found);
        }
        catch (Exception ex)
        {
            _encoderLabel.Text = IsBlockedByWindows(ex) ? "Video encoder: blocked by Windows" : "Video encoder: not found";
            _status.Text = IsBlockedByWindows(ex) ? "Windows (Smart App Control) does not allow ffmpeg.exe here. Press Start to read more." : ex.Message;
            return;
        }
        _encoderLabel.Text = _encoder == null
            ? "Video encoder: none worked on this PC"
            : $"Video encoder: {Ffmpeg.FriendlyEncoderName(_encoder)} (auto-detected)";
        await DetectWebcamsAsync();
    }

    private async Task DetectWebcamsAsync()
    {
        if (_ffmpegPath == null) return;
        var found = await Cameras.ListAsync(_ffmpegPath);
        StartCache.Set("cameras", "all", string.Join("|", found.Where(c => !$"{c}{c.DirectShowId}{c.MediaFoundationId}".Contains('|') && !$"{c}{c.DirectShowId}{c.MediaFoundationId}".Contains('*'))
            .Select(c => $"{c.Name}*{c.DirectShowId}*{c.MediaFoundationId}")));
        if (_webcams.SequenceEqual(found) && found.Count > 0) return;
        ShowWebcams(found);
    }

    private void ShowWebcams(List<CameraDevice> cameras)
    {
        var chosen = _webcamDevice.SelectedItem as string;
        _webcams = cameras;
        _webcamDevice.Items.Clear();
        if (_webcams.Count == 0)
        {
            _webcamDevice.Items.Add("(No webcam found - press Detect devices)");
            if (_webcamOn.Enabled) _wantWebcam = _webcamOn.Checked;
            _webcamOn.Checked = false;
            _webcamOn.Enabled = false;
            _testWebcam.Enabled = false;
        }
        else
        {
            foreach (var cam in _webcams) _webcamDevice.Items.Add(cam.Name);
            if (!_webcamOn.Enabled) _webcamOn.Checked = _wantWebcam;
            _webcamOn.Enabled = true;
            _testWebcam.Enabled = true;
        }
        _webcamDevice.SelectedIndex = Math.Max(0, _webcams.FindIndex(c => c.Name == chosen));
    }

    /// <param name="anyMonitor">For the PC check: use the chosen monitor even if "area" or "window" is selected.</param>
    private RecordingSettings BuildSettings(bool anyMonitor = false)
    {
        var settings = new RecordingSettings
        {
            Fps = int.Parse((string)_fps.SelectedItem!),
            Quality = _quality.SelectedIndex switch
            {
                0 => QualityPreset.High,
                2 => QualityPreset.SmallFile,
                _ => QualityPreset.Balanced
            },
            MaxHeight = _resolution.SelectedIndex switch { 1 => 1080, 2 => 720, 3 => 480, _ => 0 },
            RecordCursor = _cursor.Checked,
            Pointer = _pointerLook,
            HighlightClicks = _highlight.Checked,
            ZoomFactor = _zoomFactor.SelectedIndex switch { 0 => 1.5, 2 => 3.0, _ => 2.0 },
            ZoomFollowMouse = _zoomFollow.Checked,
            RecordMicrophone = _micOn.Checked,
            MicrophoneDeviceId = _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null,
            MicrophoneVolume = _micVolume.Value / 100.0,
            ClearVoice = _clearVoice.Checked,
            RecordSystemAudio = _systemOn.Checked,
            SystemDeviceId = _systemDevice.SelectedIndex > 0 ? _speakers[_systemDevice.SelectedIndex - 1].Id : null,
            SystemVolume = _systemVolume.Value / 100.0,
            WebcamEnabled = _webcamOn.Checked && _webcams.Count > 0,
            Webcam = _webcams.Count > 0 && _webcamDevice.SelectedIndex >= 0
                ? _webcams[_webcamDevice.SelectedIndex] : null,
            WebcamMedium = _webcamSize.SelectedIndex == 1,
            WebcamLook = WebcamLook,
            OutputFolder = _outputFolder.Text.Trim(),
            Encoder = _encoder,
            PreferredMethod = _preferredMethod
        };

        switch (anyMonitor ? 0 : _sourceKind.SelectedIndex)
        {
            case 0:
                settings.Kind = CaptureKind.Monitor;
                settings.MonitorIndex = Math.Max(0, _monitor.SelectedIndex);
                settings.Area = _screens[settings.MonitorIndex].Bounds;
                UseMonitor(settings, _screens[settings.MonitorIndex]);
                break;
            case 1:
                settings.Kind = CaptureKind.AllMonitors;
                settings.Area = SystemInformation.VirtualScreen;
                UseMonitor(settings, _screens[0]);
                break;
            case 2:
                settings.Kind = CaptureKind.Region;
                settings.Area = _region ?? throw new InvalidOperationException(
                    "Please click \"Select area...\" and drag over the part of the screen to record.");
                var home = Screen.FromRectangle(settings.Area);
                UseMonitor(settings, home);
                if (!home.Bounds.Contains(settings.Area)) settings.MonitorIndex = -1; // area over two monitors
                break;
            default:
                settings.Kind = CaptureKind.Window;
                if (_window.SelectedIndex < 0)
                    throw new InvalidOperationException("Please choose a window to record.");
                settings.WindowHandle = _windows[_window.SelectedIndex].Handle;
                settings.SourceSize = WindowEnumerator.WindowSize(settings.WindowHandle);
                settings.MonitorHandle = SystemInterop.MonitorHandle(Screen.FromHandle(settings.WindowHandle).Bounds); // for the pointer size
                break;
        }
        if (settings.Kind != CaptureKind.Window)
            settings.SourceSize = settings.Area.Size;
        settings.WebcamPlace = _cameraPlace ?? AboveTaskbar(settings);
        return settings;

        // Lower right corner, but not over the clock. With all monitors: on the main one.
        static PointF? AboveTaskbar(RecordingSettings s)
        {
            if (s.Kind == CaptureKind.Window || s.Area.Width < 1 || s.Area.Height < 1) return null;
            var screen = s.Kind == CaptureKind.AllMonitors ? Screen.PrimaryScreen! : Screen.FromRectangle(s.Area);
            var room = Rectangle.Intersect(s.Area, screen.WorkingArea);
            var (w, h) = CaptureCommand.TargetSize(s);
            double zoom = s.Area.Width / (double)w, camW, camH;
            var box = CaptureCommand.WebcamBox(s);
            (camW, camH) = (box.Width * zoom, box.Height * zoom);
            if (room.Width < camW * 1.2 || room.Height < camH * 1.2) return null;
            double freeW = Math.Max(1, s.Area.Width - camW), freeH = Math.Max(1, s.Area.Height - camH);
            return new PointF((float)((room.Right - s.Area.X - camW - 16 * zoom) / freeW), (float)((room.Bottom - s.Area.Y - camH - 16 * zoom) / freeH));
        }

        void UseMonitor(RecordingSettings target, Screen screen)
        {
            target.MonitorBounds = screen.Bounds;
            target.MonitorHandle = SystemInterop.MonitorHandle(screen.Bounds);
            (target.MonitorAdapter, target.MonitorIndex) = SystemInterop.FindOutput(screen, _screens.FindIndex(x => x.DeviceName == screen.DeviceName));
        }
    }

    private async Task StartRecordingAsync()
    {
        _saving.Visible = false;
        if (_engine is { IsRecording: true } || _busy) return;
        _busy = true;
        var clicked = DateTime.UtcNow;
        try
        {
            if (_ffmpegPath == null) await DetectEncoderAsync();
            if (_ffmpegPath == null) return;

            var settings = BuildSettings();
            _chosenFps = settings.Fps;
            SaveSettings();
            _start.Enabled = false;
            if (_minimizeOnStart.Checked) WindowState = FormWindowState.Minimized; // at once, so it is clear that something happens
            if (Ffmpeg.IsPrepared(settings)) _preparing?.Cancel(); // only a second look at something known
            else _preparing?.CancelAfter(3800); // nobody waits longer; the recording looks for the best way while it runs
            _cameraProblemShown = _effectProblemShown = false;
            // An editor that plays or saves a video takes the graphics chip away from the recording.
            foreach (var editor in Application.OpenForms.OfType<EditorForm>()) editor.StopPlaying();
            _cameraPreview?.Close(); // the camera can only be used once at a time
            _engine = new RecorderEngine(_ffmpegPath) { ClickedUtc = clicked };
            var engine = _engine;
            engine.PartStarted += () =>
            {
                if (!engine.MayHoldOldPointer) return;
                try { BeginInvoke(() => { _ = ScreenRefresh.RunAsync(settings.Area); }); } catch (InvalidOperationException) { /* closing */ }
            };
            engine.Notice += (text, important) =>
            {
                try { BeginInvoke(() => { if (_engine == engine) ShowNote(text, important ? 15000 : 10000); }); } catch (InvalidOperationException) { /* closing */ }
            };
            engine.GaveUp += text =>
            {
                try { BeginInvoke(async () => { if (_engine == engine) await StopAfterFailureAsync(engine, text); }); } catch (InvalidOperationException) { /* closing */ }
            };
            _starting = _stop.Enabled = true; // Stop cancels
            if (settings.Kind == CaptureKind.Region)
                try { _frame = new AreaFrame(settings.Area); _frame.Show(); } catch (Exception ex) { Diary.Add("The frame cannot be shown: " + ex.Message); }
            await engine.StartAsync(settings, (tests, camera) => CountDownAsync(settings, engine, tests, camera));
            if (_cancelStart) throw new OperationCanceledException(); // Stop was pressed while the first picture was awaited
            _starting = false;
            if (_encoder != settings.Encoder && settings.Encoder is { } other) StartCache.Set("encoder", "best", other);
            _encoder = settings.Encoder;

            if (settings.HighlightClicks)
            {
                // Only an extra: the panel with Stop has to come in any case.
                try { _clicks = new ClickHighlighter(); _clicks.Start(); } catch (Exception ex) { Diary.Add("The clicks cannot be shown: " + ex.Message); }
            }

            _pause.Enabled = true;
            ShowPaused(false);
            _zoom.Enabled = true;
            ShowZoomed(false);
            _stop.Enabled = true;
            var (videoW, videoH) = CaptureCommand.TargetSize(settings);
            int kbps = Ffmpeg.BitrateKbps(videoW, videoH, settings.Fps, settings.Quality);
            _status.Text = $"Recording {videoW}x{videoH}, {settings.Fps} fps, ~{kbps / 1000.0:0.0} Mbps - {_engine.CaptureMethodName}. " +
                           (_engine.Warning ?? "Ctrl+Shift+P pause, Ctrl+Shift+Z zoom, Ctrl+Shift+S stop.");
            ShowOverlayBar(settings);
            _uiTimer.Start();
            if (_tellBlur && settings.WebcamEnabled)
            {
                // The room can be seen now, and the user has to know that.
                _tellBlur = false;
                ShowNote("Background blur is off, so this PC stays fast. Your room can be seen in the webcam picture. To get blur back: Webcam > Background > Blurred.", 9000);
            }
            if (_tray != null)
            {
                _tray.Text = "ApnaRecorder - recording";
                if (_engine.Warning is { } warning) Notify(warning);
            }
        }
        catch (OperationCanceledException)
        {
            CloseRecordingWindows();
            _stop.Enabled = _pause.Enabled = _zoom.Enabled = false;
            _engine?.Discard();
            _engine?.Dispose();
            _engine = null;
            _start.Enabled = _ffmpegPath != null;
            WindowState = FormWindowState.Normal;
            Activate();
            _status.Text = "Cancelled. Nothing was recorded.";
        }
        catch (Exception ex)
        {
            CloseRecordingWindows();
            _uiTimer.Stop();
            _stop.Enabled = _pause.Enabled = _zoom.Enabled = false;
            _engine?.Dispose();
            _engine = null;
            _start.Enabled = _ffmpegPath != null;
            _status.Text = "Could not start.";
            WindowState = FormWindowState.Normal; // or nobody would see why
            Activate();
            MessageBox.Show(this, FriendlyError(ex), "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { _busy = _starting = _cancelStart = false; }
    }

    private int _chosenFps; // the recording may use fewer when the PC is too slow

    /// <summary>Counts down while the webcam wakes up. Normally the tests were done before; if not, "Preparing..." is shown first.</summary>
    private async Task CountDownAsync(RecordingSettings settings, RecorderEngine engine, Task tests, Task camera)
    {
        int seconds = CountdownSeconds[Math.Max(0, _countdown.SelectedIndex)];
        if (_cancelStart) throw new OperationCanceledException();
        _status.Text = "Get ready. Esc, Stop or Ctrl+Shift+S = cancel.";
        RegisterHotKey(Handle, HotkeyCancel, 0, (uint)Keys.Escape); // only until the recording begins
        var area = settings.Kind == CaptureKind.Window ? Screen.FromHandle(settings.WindowHandle).Bounds
            : settings.Kind == CaptureKind.AllMonitors ? Screen.PrimaryScreen!.Bounds : settings.Area;
        using var window = _counting = new Countdown(area);
        try
        {
            await window.WaitAsync(tests, "Preparing...");
            await tests; // tells what went wrong
            engine.CountdownUtc = DateTime.UtcNow;
            if (seconds > 0) await window.CountAsync(seconds);
            else if (_minimizeOnStart.Checked) // the window flies away, that should not be in the video
                await Task.Delay(TimeSpan.FromMilliseconds(Math.Clamp(350 - (DateTime.UtcNow - engine.ClickedUtc!.Value).TotalMilliseconds, 0, 350)));
            engine.CountdownEndUtc = DateTime.UtcNow;
            await window.WaitAsync(camera, "Webcam...");
            if (_cancelStart) throw new OperationCanceledException();
        }
        finally
        {
            _counting = null;
            window.Remove();
            UnregisterHotKey(Handle, HotkeyCancel);
        }
        if (seconds > 0) await Task.Delay(60); // the number has to be off the screen
        _status.Text = "Starting...";
    }

    // ---------------------------------------------------- tests in the background

    private readonly System.Windows.Forms.Timer _prepareTimer = new() { Interval = 1500 };
    private CancellationTokenSource? _preparing;

    /// <summary>
    /// Looks every moment if a recording with the chosen settings could start at once. What is not known yet is tested now,
    /// while the user does nothing, and not after the click on Start.
    /// </summary>
    private async Task PrepareAsync()
    {
        if (_preparing != null || _busy || _engine != null || _ffmpegPath == null || _encoder == null || !_checkPc.Enabled) return;
        RecordingSettings settings;
        try { settings = BuildSettings(); } catch { return; } // no area or window chosen yet
        ShowFit(settings);
        var cancel = _preparing = new CancellationTokenSource();
        try { await Ffmpeg.PrepareAsync(_ffmpegPath, settings, cancel.Token); }
        catch { /* cancelled by a start, or it is tested at the start */ }
        finally { _preparing = null; cancel.Dispose(); }
    }

    /// <summary>Says before the recording that this PC cannot hold the chosen pictures per second.</summary>
    private void ShowFit(RecordingSettings settings)
    {
        var s = settings.Clone();
        s.MaxHeight = PcFit.Height(s);
        int fits = Ffmpeg.KnownMethod(settings.Clone()) is { } method ? PcFit.Fps(s, method) : settings.Fps;
        var (w, h) = CaptureCommand.TargetSize(s);
        string text = fits < settings.Fps || s.MaxHeight != settings.MaxHeight
            ? $"Set for this PC: records {w} x {h}, {fits} fps, so the picture does not stop. \"Check my PC\" measures again." : "";
        if (_slowPc.Text == text) return;
        _slowPc.Text = text;
        _sourceCard.Show(_slowPc, text.Length > 0);
        _pages[0].Arrange();
    }

    private void ScreensChanged()
    {
        try
        {
            BeginInvoke(() =>
            {
                if (_engine != null || _busy) { _screensChanged = true; return; }
                _screensChanged = false;
                SystemInterop.ForgetOutputs();
                int chosen = _monitor.SelectedIndex;
                LoadMonitors();
                if (chosen >= 0 && chosen < _monitor.Items.Count) _monitor.SelectedIndex = chosen;
                if (_ffmpegPath != null) StartCache.Load(_ffmpegPath);
            });
        }
        catch (InvalidOperationException) { /* window is closing */ }
    }
    private bool _screensChanged;

    /// <summary>Stops a recording that has not begun yet.</summary>
    private void CancelStart()
    {
        _cancelStart = true;
        _stop.Enabled = false;
        _status.Text = "Cancelling...";
        _counting?.Cancel();
    }

    private async Task PauseOrResumeAsync()
    {
        if (_engine is not { IsRecording: true } || _pauseBusy || _busy) return;
        _pauseBusy = true;
        _bar?.SetTimer(_engine.Elapsed, !_engine.IsPaused); // show it at once, saving the part takes a moment
        try
        {
            if (_engine.IsPaused)
            {
                _engine.Resume();
                ShowPaused(false);
                _status.Text = "Recording...";
            }
            else
            {
                _pause.Enabled = false;
                await _engine.PauseAsync();
                ShowPaused(true);
                _pause.Enabled = true;
                _status.Text = "Paused. The paused time will not be in the video.";
            }
        }
        catch (Exception ex) { Notify(ex.Message); }
        finally { _pauseBusy = false; }
    }

    /// <summary>The picture could not be started again: save what is there and say it. Never a timer that runs without a picture.</summary>
    private async Task StopAfterFailureAsync(RecorderEngine engine, string text)
    {
        while (_busy && _engine == engine) await Task.Delay(100);
        if (_engine != engine || !engine.IsRecording) return;
        await StopRecordingAsync();
        string saved = _status.Text;
        ShowNote(text, 20000);
        _status.Text = text + "\n" + saved;
    }

    private readonly SavePanel _saving = new();
    private string _caption = "";

    private static string Length(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t:mm\\:ss} hours" : $"{(int)t.TotalMinutes}:{t:ss} minutes";

    private void ShowSaving()
    {
        _side.Enabled = false; // the pages are below it
        _saving.Begin();
    }

    private async Task StopRecordingAsync()
    {
        if (_starting) { CancelStart(); return; }
        if (_engine is not { IsRecording: true } || _busy) return;
        _busy = true;
        CloseRecordingWindows();
        try
        {
            _stop.Enabled = false;
            _pause.Enabled = false;
            _status.Text = "Saving the video...";
            _uiTimer.Stop();
            ShowSaving();
            WindowState = FormWindowState.Normal;
            var engine = _engine;
            engine.Saving += state =>
            {
                try
                {
                    BeginInvoke(() =>
                    {
                        if (!_busy || _engine != engine) return;
                        _saving.Progress(state);
                        Text = $"{_saving.Percent} % - saving the video"; // also readable in the taskbar
                        if (_tray != null) _tray.Text = $"ApnaRecorder - saving the video, {_saving.Percent} %";
                    });
                }
                catch (InvalidOperationException) { /* closing */ }
            };
            var finalPath = await _engine.StopAsync();
            _busy = false; // late progress messages must not replace the result
            _timer.Text = "00:00:00";
            _timer.ForeColor = Ui.Ink;
            _status.Text = $"Saved in {_engine.SavingTime.TotalSeconds:0.0} s: {finalPath}\n{_engine.Smoothness}" + (_engine.Warning == null ? "" : "\n" + _engine.Warning);
            RefreshHistory();
            Arrange();
            _saving.Done(finalPath, $"{Length(_engine.VideoLength)}, {new FileInfo(finalPath).Length / 1048576.0:0} MB, saved in {_engine.SavingTime.TotalSeconds:0} seconds\nFolder: {Path.GetDirectoryName(finalPath)}" +
                (_engine.Warning == null ? "" : "\n" + _engine.Warning));
        }
        catch (Exception ex)
        {
            _saving.Visible = false;
            _status.Text = "Stop failed - see message.";
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            if (_tray != null) _tray.Text = "ApnaRecorder";
            (Text, _side.Enabled) = (_caption, true);
            WindowState = FormWindowState.Normal;
            Activate();
            _engine?.Dispose();
            _engine = null;
            _start.Enabled = _ffmpegPath != null;
            DevicesChanged(); // anything connected during the recording
            if (_screensChanged) ScreensChanged();
            _stop.Enabled = false;
            _pause.Enabled = false;
            ShowPaused(false);
            _zoom.Enabled = false;
            ShowZoomed(false);
        }
    }

    // ---------------------------------------------------------- screenshot

    /// <summary>One click: picture, file, clipboard. While recording neither the panels nor the choosing of an area are in the video.</summary>
    private async Task TakeScreenshotAsync()
    {
        // During the countdown only the whole screen at once: nothing may get in the way of the beginning.
        if (_shooting || (_starting && Countdown.Current == null)) return;
        _shooting = true;
        bool counting = _starting;
        bool hide = Visible && WindowState != FormWindowState.Minimized, excluded = false;
        var kind = counting ? ShotKind.FullScreen : (ShotKind)Math.Max(0, _shotKind.SelectedIndex);
        Bitmap? picture = null;
        string? problem = null, file = null;
        try
        {
            int seconds = counting ? 0 : ShotSeconds[Math.Max(0, _shotDelay.SelectedIndex)];
            _note?.Close();
            // Nobody wants this window in the picture. Newer Windows can leave it out while it stays where it is.
            excluded = hide && seconds == 0 && SetWindowDisplayAffinity(Handle, 0x11);
            if (hide && !excluded) Hide();
            if (seconds > 0)
            {
                using var window = new Countdown(Screen.FromPoint(Cursor.Position).Bounds);
                try { await window.CountAsync(seconds); } finally { window.Remove(); }
            }
            if (hide || seconds > 0) await Task.Delay(excluded ? 80 : 220); // until the windows are really off the screen
            picture = Screenshot.Take(kind, _panelsInShot.Checked);
        }
        catch (Exception ex) { problem = ex.Message; }
        finally
        {
            if (excluded) SetWindowDisplayAffinity(Handle, 0);
            else if (hide) { Show(); Activate(); }
        }
        try
        {
            if (picture != null)
            {
                bool copied = false;
                if (_shotCopy.Checked) try { Clipboard.SetImage(picture); copied = true; } catch (ExternalException) { /* another program is using it */ }
                string folder = _shotFolder;
                file = await Task.Run(() => Screenshot.Save(picture, folder));
                ShowNote($"Screenshot saved{(copied ? " and copied" : "")}: {Path.GetFileName(file)}  ({picture.Width} x {picture.Height})", 3500);
            }
        }
        catch (Exception ex) { problem = ex.Message; }
        finally
        {
            picture?.Dispose();
            _shooting = false;
        }
        if (problem != null) ShowNote("The screenshot did not work: " + problem, 6000);
        else if (file == null) _status.Text = "No screenshot was taken.";
    }

    private void ShowPanelsText() => _panelsText.Text =
        "While you record you always see them on your screen. The two switches only decide what is saved:" + Environment.NewLine +
        (_panelsInShot.Checked ? "Screenshots: WITH the panels and the webcam window." : "Screenshots: WITHOUT them.") + Environment.NewLine +
        (_panelsInVideo.Checked ? "Video: WITH the panels." : "Video: WITHOUT the panels.") + " Your drawings and your webcam are always in the video, the webcam once.";

    private void ShowNote(string text, int milliseconds)
    {
        _status.Text = text;
        _note?.Close();
        var note = _note = new NotePanel(text, milliseconds);
        note.FormClosed += (_, _) => { if (_note == note) _note = null; };
        note.PlaceOn(_bar != null ? Screen.FromControl(_bar) : Screen.FromPoint(Cursor.Position));
        note.Show();
        note.Raise();
    }

    private void CloseRecordingWindows()
    {
        _drawing?.Close();
        _bar?.Close();
        _bar?.Dispose();
        _bar = null;
        CloseCameraWindow();
        _frame?.Dispose();
        _frame = null;
        _note?.Close();
        _clicks?.Dispose();
        _clicks = null;
    }

    private void ToggleZoom()
    {
        if (_engine is not { IsRecording: true } || _busy) return;
        if (_engine.IsPaused) { Notify("Press Resume first, then zoom."); return; }
        try
        {
            _engine.ToggleZoom(Cursor.Position);
            ShowZoomed(_engine.IsZoomed);
            _bar?.SetZoom(_engine.IsZoomed);
            _status.Text = _engine.IsZoomed
                ? "Zoomed in on the mouse area (you will see it in the saved video). Ctrl+Shift+Z = zoom out."
                : "Zoomed out to the full area.";
            _lastZoomRecenterUtc = DateTime.UtcNow;
        }
        catch (Exception ex) { Notify(ex.Message); }
    }

    /// <summary>
    /// A message during recording. The main window is usually minimized then, and a message box
    /// belonging to it would block the panel without being seen.
    /// </summary>
    private void Notify(string text)
    {
        _status.Text = text;
        if (_engine is { IsRecording: true }) ShowNote(text, 7000); else _note?.Close();
    }

    private void ToggleDrawing()
    {
        if (_drawing != null) { _drawing.Close(); return; }
        _drawing = new DrawOverlay();
        _drawing.FormClosing += (_, _) => // or they would close too
        {
            if (_bar != null) _bar.Owner = null;
            if (_cameraWindow != null) _cameraWindow.Owner = null;
        };
        _drawing.FormClosed += (_, _) => { _drawing = null; _bar?.SetDraw(false); }; // also when closed with Exit or Esc
        _drawing.Show();
        _bar?.SetDraw(true);
        if (_cameraWindow != null) _cameraWindow.Owner = _drawing;
        if (_bar == null) return;
        _bar.Owner = _drawing; // keeps Pause and Stop clickable above the drawing
        _bar.Raise();
    }

    /// <summary>Windows itself (Smart App Control or a rule of the administrator) did not let ffmpeg.exe start.</summary>
    private static bool IsBlockedByWindows(Exception ex) =>
        ex is System.ComponentModel.Win32Exception { NativeErrorCode: 4551 or 1260 }
        || ex.Message.Contains("Application Control policy", StringComparison.OrdinalIgnoreCase)
        || ex.InnerException is { } inner && IsBlockedByWindows(inner);

    private static string FriendlyError(Exception ex) => IsBlockedByWindows(ex)
        ? "Windows does not allow a part of ApnaRecorder (ffmpeg.exe) on this PC.\n\n" +
          "Smart App Control or a rule of the administrator only lets programs run that have a digital signature Windows trusts. " +
          "Nothing is wrong with your PC, and installing again does not help. " +
          "Please look at the download page for a newer, signed version."
        : ex.Message;

    private void UpdateTimer()
    {
        if (_engine == null) return;
        var t = _engine.Elapsed;
        _timer.Text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        _timer.ForeColor = _engine.IsPaused || _engine.PictureStopped ? Ui.Soft : Ui.Dark ? Color.FromArgb(0xFF, 0x6B, 0x6E) : Ui.Record;
        if (!_pauseBusy) _bar?.SetTimer(t, _engine.IsPaused);
        ShowCameraState(_engine);
        _bar?.SetLevels(_engine.MicLevel, _engine.SystemLevel);
        if (++_ticks % 5 == 0) FloatingPanel.KeepInFront();
        if (_engine.IsRecording && !_busy && _recorded is { } recorded && (_bar == null || _bar.IsDisposed || !_bar.Visible)) ShowOverlayBar(recorded); // it has to be there
        // Pictures come but the window does not show them: a new window does.
        if (_cameraWindow is { IsStuck: true })
        {
            Diary.Add("The webcam window stood still, although pictures came; it was opened again");
            CloseCameraWindow();
            OpenCameraWindow(_engine);
        }
        if (_engine.PictureStopped) _bar?.SetProblem("NO PICTURE", true);
        else _bar?.SetProblem(_engine.IsFallingBehind ? "PC SLOW" : _engine.Fps < _chosenFps ? $"{_engine.Fps} FPS" : "", false);
        if (_tray != null && _engine.IsRecording)
        {
            // Changing the tray text waits for Explorer, so do it only when something changed.
            var text = _engine.IsPaused ? "ApnaRecorder - paused" : _engine.PictureStopped ? "ApnaRecorder - NO PICTURE, starting it again"
                : _engine.Fps < _chosenFps ? $"ApnaRecorder - recording, PC slow: {_engine.Fps} fps" : "ApnaRecorder - recording";
            if (_tray.Text != text) _tray.Text = text;
        }

        // Zoom follow: the view glides after the mouse when it gets near the edge.
        if (_engine.IsZoomed && _zoomFollow.Checked &&
            DateTime.UtcNow - _lastZoomRecenterUtc > TimeSpan.FromSeconds(0.8) && _engine.FollowZoom(Cursor.Position))
            _lastZoomRecenterUtc = DateTime.UtcNow;
    }

    // --------------------------------------------------------------- history

    private int _historyNumber;

    private int _ticks;

    private async void RefreshHistory()
    {
        int number = ++_historyNumber;
        string folder = _outputFolder.Text;
        // A sleeping or slow drive must not stop the window.
        var items = await Task.Run(() =>
        {
            try
            {
                return new DirectoryInfo(folder).GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTime).Take(50)
                    .Select(file => (object)$"{file.Name}   ({file.Length / 1024.0 / 1024.0:0.0} MB, {file.LastWriteTime:g})").ToArray();
            }
            catch { return Array.Empty<object>(); } // folder may not exist yet
        });
        if (IsDisposed || number != _historyNumber) return;
        _history.BeginUpdate();
        _history.Items.Clear();
        _history.Items.AddRange(items);
        _history.EndUpdate();
        _videosCard.Show(_history, items.Length > 0);
        _videosCard.Show(_noVideos, items.Length == 0);
        _pages[4].Arrange();
    }

    private string? SelectedRecording => _history.SelectedItem is string item && Path.Combine(_outputFolder.Text, item.Split("   (")[0]) is var path && File.Exists(path) ? path : null;

    private void OpenSelectedRecording()
    {
        if (SelectedRecording is { } path) Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void EditOtherVideo()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Choose a video to edit", Multiselect = true, InitialDirectory = _outputFolder.Text,
            Filter = "Videos|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.m4v;*.ts;*.flv|All files|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) OpenEditor(dialog.FileNames);
    }

    private void OpenEditor(IReadOnlyCollection<string> files)
    {
        if (_ffmpegPath == null || _encoder == null) { _status.Text = "The editor needs FFmpeg and a working encoder."; return; }
        var editor = new EditorForm(_ffmpegPath, _encoder, files, _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null);
        editor.Exported += _ => { if (!IsDisposed) RefreshHistory(); };
        editor.FormClosed += (_, _) =>
        {
            if (!_minimizedForEditor || _engine != null || _busy || Application.OpenForms.OfType<EditorForm>().Any(f => f != editor)) return;
            _minimizedForEditor = false;
            if (WindowState != FormWindowState.Minimized) return;
            WindowState = FormWindowState.Normal;
            Activate();
        };
        editor.Show();
        if (_engine != null || _busy) return; // it belongs to the recording now
        if (WindowState != FormWindowState.Minimized) { _minimizedForEditor = true; WindowState = FormWindowState.Minimized; }
        editor.Activate();
    }

    private bool _minimizedForEditor; // it comes back when the editor is closed

    private void OpenFolder()
    {
        Directory.CreateDirectory(_outputFolder.Text);
        Process.Start(new ProcessStartInfo(_outputFolder.Text) { UseShellExecute = true });
    }

    // -------------------------------------------------------------- settings

    private sealed class SavedSettings
    {
        public string OutputFolder { get; set; } = "";
        public bool Dark { get; set; }
        public int QualityIndex { get; set; } = 1;
        public int FpsIndex { get; set; } = 2;
        public int ResolutionIndex { get; set; }
        public bool Cursor { get; set; } = true;
        public bool Highlight { get; set; } = true;
        public int ZoomIndex { get; set; }
        public bool Mic { get; set; } = true;
        public int MicVolume { get; set; } = 100;
        public int SystemVolume { get; set; } = 100;
        public bool SystemAudio { get; set; } = true;
        public bool ClearVoice { get; set; } = true;
        public bool Webcam { get; set; }
        public int WebcamSizeIndex { get; set; }
        public int WebcamShapeIndex { get; set; }
        public int WebcamBorderIndex { get; set; }
        public int WebcamBorderColour { get; set; } = Color.White.ToArgb();
        public int WebcamBackgroundIndex { get; set; }
        /// <summary>Blur was chosen on a small PC after it was explained what it costs.</summary>
        public bool BlurAnyway { get; set; }
        public int WebcamColour { get; set; } = CameraLook.Original.Colour.ToArgb();
        public bool ShowCamera { get; set; } = true;
        public float? WebcamX { get; set; }
        public float? WebcamY { get; set; }
        public bool MinimizeOnStart { get; set; } = true;
        /// <summary>Null in the settings of 0.7.2 and older.</summary>
        public int? CountdownIndex { get; set; }
        public bool PointerInPicture { get; set; }
        public bool ZoomFollow { get; set; }
        public int ShotKind { get; set; }
        public int ShotDelay { get; set; }
        public bool ShotCopy { get; set; } = true;
        public string ShotFolder { get; set; } = "";
        public bool PanelsInShot { get; set; } = true;
        public bool PanelsInVideo { get; set; }
        public CaptureMethod PreferredMethod { get; set; } = CaptureMethod.Auto;
        /// <summary>The PC check of another version says nothing about this one.</summary>
        public string PreferredFor { get; set; } = "";
        public PointerShape PointerShape { get; set; }
        public int PointerColour { get; set; } = PointerLook.Windows.Colour.ToArgb();
        public int PointerPercent { get; set; } = 100;
        public string PointerFile { get; set; } = "";
        public bool PointerMiddle { get; set; }
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var saved = new SavedSettings
            {
                OutputFolder = _outputFolder.Text.Trim(),
                Dark = _dark.Checked,
                MicVolume = _micVolume.Value,
                SystemVolume = _systemVolume.Value,
                QualityIndex = _quality.SelectedIndex,
                FpsIndex = _fps.SelectedIndex,
                ResolutionIndex = _resolution.SelectedIndex,
                Cursor = _cursor.Checked,
                Highlight = _highlight.Checked,
                ZoomIndex = _zoomFactor.SelectedIndex,
                Mic = _micOn.Checked || !_micOn.Enabled, // no device now is not the user's choice
                ClearVoice = _clearVoice.Checked,
                SystemAudio = _systemOn.Checked || !_systemOn.Enabled,
                Webcam = _webcamOn.Enabled ? _webcamOn.Checked : _wantWebcam,
                WebcamSizeIndex = _webcamSize.SelectedIndex,
                WebcamShapeIndex = _webcamShape.SelectedIndex,
                WebcamBorderIndex = _webcamBorder.SelectedIndex,
                WebcamBorderColour = _borderColour.ToArgb(),
                WebcamBackgroundIndex = _webcamBackground.SelectedIndex,
                BlurAnyway = _blurAnyway,
                WebcamColour = _colour.ToArgb(),
                ShowCamera = _showCamera,
                WebcamX = _cameraPlace?.X,
                WebcamY = _cameraPlace?.Y,
                MinimizeOnStart = _minimizeOnStart.Checked,
                CountdownIndex = _countdown.SelectedIndex,
                PointerInPicture = CaptureCommand.PointerInPicture,
                ZoomFollow = _zoomFollow.Checked,
                ShotKind = _shotKind.SelectedIndex,
                ShotDelay = _shotDelay.SelectedIndex,
                ShotCopy = _shotCopy.Checked,
                ShotFolder = _shotFolder,
                PanelsInShot = _panelsInShot.Checked,
                PanelsInVideo = _panelsInVideo.Checked,
                PreferredMethod = _preferredMethod,
                PreferredFor = Version,
                PointerShape = _pointerLook.Shape,
                PointerColour = _pointerLook.Colour.ToArgb(),
                PointerPercent = _pointerLook.Percent,
                PointerFile = _pointerLook.File,
                PointerMiddle = _pointerLook.PointInMiddle
            };
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(saved));
        }
        catch { /* settings are a convenience, never block recording */ }
    }

    private void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;
            var saved = JsonSerializer.Deserialize<SavedSettings>(File.ReadAllText(SettingsPath));
            if (saved == null) return;
            if (!string.IsNullOrWhiteSpace(saved.OutputFolder)) _outputFolder.Text = saved.OutputFolder;
            _dark.Checked = saved.Dark;
            Ui.UseDark(saved.Dark);
            (_micVolume.Value, _systemVolume.Value) = (saved.MicVolume, saved.SystemVolume);
            _quality.SelectedIndex = Math.Clamp(saved.QualityIndex, 0, _quality.Items.Count - 1);
            _fps.SelectedIndex = Math.Clamp(saved.FpsIndex, 0, _fps.Items.Count - 1);
            _resolution.SelectedIndex = Math.Clamp(saved.ResolutionIndex, 0, _resolution.Items.Count - 1);
            _cursor.Checked = saved.Cursor;
            _highlight.Checked = saved.Highlight;
            _zoomFactor.SelectedIndex = Math.Clamp(saved.ZoomIndex, 0, _zoomFactor.Items.Count - 1);
            if (_micOn.Enabled) _micOn.Checked = saved.Mic;
            if (_systemOn.Enabled) _systemOn.Checked = saved.SystemAudio;
            _clearVoice.Checked = saved.ClearVoice;
            _webcamOn.Checked = _wantWebcam = saved.Webcam;
            _webcamSize.SelectedIndex = Math.Clamp(saved.WebcamSizeIndex, 0, _webcamSize.Items.Count - 1);
            _webcamShape.SelectedIndex = Math.Clamp(saved.WebcamShapeIndex, 0, _webcamShape.Items.Count - 1);
            _webcamBorder.SelectedIndex = Math.Clamp(saved.WebcamBorderIndex, 0, _webcamBorder.Items.Count - 1);
            _borderColour = Color.FromArgb(255, Color.FromArgb(saved.WebcamBorderColour));
            _webcamBackground.SelectedIndex = Math.Clamp(saved.WebcamBackgroundIndex, 0, _webcamBackground.Items.Count - 1);
            _blurAnyway = saved.BlurAnyway;
            if (PcFit.Small && _webcamBackground.SelectedIndex == (int)CameraBackground.Blur && !_blurAnyway) (_blurTakenOut, _tellBlur, _webcamBackground.SelectedIndex) = (true, true, 0);
            _colour = Color.FromArgb(255, Color.FromArgb(saved.WebcamColour));
            _showCamera = saved.ShowCamera;
            if (saved is { WebcamX: >= 0 and <= 1, WebcamY: >= 0 and <= 1 }) _cameraPlace = new PointF(saved.WebcamX.Value, saved.WebcamY.Value);
            if (saved.CountdownIndex is { } countdown) // new in 0.7.3: before that, minimizing starts switched on
            {
                _countdown.SelectedIndex = Math.Clamp(countdown, 0, _countdown.Items.Count - 1);
                _minimizeOnStart.Checked = saved.MinimizeOnStart;
            }
            CaptureCommand.PointerInPicture = saved.PointerInPicture;
            _zoomFollow.Checked = saved.ZoomFollow;
            _shotKind.SelectedIndex = Math.Clamp(saved.ShotKind, 0, _shotKind.Items.Count - 1);
            _shotDelay.SelectedIndex = Math.Clamp(saved.ShotDelay, 0, _shotDelay.Items.Count - 1);
            _shotCopy.Checked = saved.ShotCopy;
            _panelsInShot.Checked = saved.PanelsInShot;
            _panelsInVideo.Checked = saved.PanelsInVideo;
            if (!string.IsNullOrWhiteSpace(saved.ShotFolder)) _shotFolder = saved.ShotFolder;
            if (saved.PreferredFor == Version) _preferredMethod = saved.PreferredMethod;
            if (Enum.IsDefined(saved.PointerShape))
                _pointerLook = new PointerLook(saved.PointerShape, Color.FromArgb(255, Color.FromArgb(saved.PointerColour)), Math.Clamp(saved.PointerPercent, 50, 400), saved.PointerFile ?? "", saved.PointerMiddle);
        }
        catch { /* corrupted settings file: keep defaults */ }
    }

    // ------------------------------------------------------- tray + overlay

    private static Icon MakeAppIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.FromArgb(28, 28, 30));
            using var brush = new SolidBrush(Color.Red);
            g.FillEllipse(brush, 6, 6, 20, 20);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private void SetupTrayIcon()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add("Show ApnaRecorder", null, (_, _) =>
        {
            WindowState = FormWindowState.Normal;
            Show();
            Activate();
        });
        menu.Items.Add("Screenshot", null, async (_, _) => await TakeScreenshotAsync());
        menu.Items.Add("Pause / Resume", null, async (_, _) => await PauseOrResumeAsync());
        menu.Items.Add("Stop recording", null, async (_, _) => await StopRecordingAsync());
        _tray = new NotifyIcon
        {
            Icon = MakeAppIcon(),
            Text = "ApnaRecorder",
            Visible = true,
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) =>
        {
            WindowState = FormWindowState.Normal;
            Show();
            Activate();
        };
    }

    private void ShowOverlayBar(RecordingSettings settings)
    {
        _bar?.Close();
        _bar = new OverlayBar();
        _bar.PlaceOn(settings.Kind is CaptureKind.Monitor or CaptureKind.Region
            ? Screen.FromRectangle(settings.Area) : Screen.PrimaryScreen!);
        _bar.PauseClicked += async () => await PauseOrResumeAsync();
        _bar.ZoomClicked += ToggleZoom;
        _bar.StopClicked += async () => await StopRecordingAsync();
        _bar.CamClicked += async () => await ToggleWebcamAsync();
        _bar.DrawClicked += ToggleDrawing;
        _bar.ShotClicked += async () => await TakeScreenshotAsync();
        _bar.ViewClicked += () => ShowCameraWindow(!_showCamera);
        _bar.SetView(_showCamera);
        _bar.Show();
        _recorded = settings;
    }

    /// <summary>
    /// The live webcam picture. A new window each time it is shown: a window that was hidden for a
    /// while can come back with an old, black area around it.
    /// </summary>
    private void OpenCameraWindow(RecorderEngine engine)
    {
        if (_recorded is not { } settings) return;

        var (w, h) = CaptureCommand.TargetSize(settings);
        var area = settings.Kind == CaptureKind.Window ? WindowEnumerator.WindowBounds(settings.WindowHandle) : settings.Area;
        if (area.Width < 50 || area.Height < 50) area = new Rectangle(Screen.PrimaryScreen!.Bounds.Location, new Size(w, h)); // the window is minimized
        // What the live window shows is what will be in the video: same picture, same size, same place.
        var window = _cameraWindow = new CameraWindow(CaptureCommand.WebcamBox(settings), area, new Size(w, h), settings.WebcamLook.Shape);
        window.HideClicked += () => ShowCameraWindow(false);
        window.MovedByUser += _ => { _cameraPlace = window.Place; engine.MoveWebcam(window.Place); SaveSettings(); };
        window.FormClosing += (_, _) => engine.CameraPicture -= window.ShowPicture;
        // It appears together with its first picture, never empty.
        window.FirstPicture += () =>
        {
            if (_cameraWindow != window || window.IsDisposed) return;
            if (window.WouldBeRecorded)
            {
                if (CameraWindow.Direct)
                {
                    // Perhaps only this kind of window: once more with the usual one.
                    CameraWindow.Direct = false;
                    Diary.Add("This Windows cannot leave the direct webcam window out of the video, so the usual one is shown");
                    BeginInvoke(() => { if (_cameraWindow == window) { CloseCameraWindow(); ShowCameraState(engine); } });
                    return;
                }
                // Else the webcam is in the video twice.
                Diary.Add("This Windows cannot leave the live webcam window out of the video, so the window is not shown");
                BeginInvoke(() => { if (_cameraWindow == window) ShowCameraWindow(false); });
                return;
            }
            if (_drawing != null) window.Owner = _drawing; // above the drawing
            window.Show();
            window.Raise();
        };
        _ = window.Handle; // so pictures can arrive before it is visible
        engine.CameraPicture += window.ShowPicture;
        if (engine.WebcamPicture is { } last) window.ShowPicture(last); // the camera may be pausing just now
    }

    private void CloseCameraWindow()
    {
        var window = _cameraWindow;
        _cameraWindow = null;
        window?.Close();
        window?.Dispose();
    }

    private void ShowCameraWindow(bool show)
    {
        _showCamera = show;
        _bar?.SetView(show);
        if (_engine is { } engine) ShowCameraState(engine);
        if (show && _engine is { IsWebcamOn: false }) _status.Text = "Press Cam first, then the live picture is shown.";
    }

    // --------------------------------------------------------- webcam background

    private Color _colour = CameraLook.Original.Colour;

    private CameraLook WebcamLook => new((CameraBackground)Math.Max(0, _webcamBackground.SelectedIndex), _colour)
    { Shape = (OverlayMask)Math.Max(0, _webcamShape.SelectedIndex), Border = Math.Max(0, _webcamBorder.SelectedIndex), BorderColour = _borderColour };

    private void WebcamOutlineChanged()
    {
        _webcamCard.Show(_webcamBorderColour, _webcamBorder.SelectedIndex > 0);
        _webcamBorderColour.Sample = _borderColour;
        ShowSketch();
        if (_engine is { IsRecording: true }) _status.Text = "The webcam shape changes with the next recording.";
        else if (_cameraPreview != null) TestWebcam(); // opens again in the new shape
    }

    // Blur takes a large part of a small processor, so there it goes back to "As it is" by itself. Who chooses it once more keeps it.
    private bool _blurAnyway, _blurTakenOut, _tellBlur;

    private void ShowBlurHint()
    {
        bool blur = _webcamBackground.SelectedIndex == (int)CameraBackground.Blur;
        string text = !PcFit.Small ? "" : blur ? "Blur makes this PC slow while recording. \"As it is\" keeps it fast."
            : _blurTakenOut && !_blurAnyway && _webcamBackground.SelectedIndex == 0 ? "Set to \"As it is\": blur would make this PC slow. If you still want it, choose Blurred once more." : "";
        _blurHint.Text = text;
        _webcamCard.Show(_blurHint, text.Length > 0);
        _pages[2].Arrange();
    }

    /// <summary>Also works while the camera is running, in the test window and in the recording.</summary>
    private void WebcamLookChanged()
    {
        _webcamCard.Show(_webcamColour, _webcamBackground.SelectedIndex == (int)CameraBackground.Colour);
        _webcamColour.Sample = _colour;
        ShowSketch();
        _cameraPreview?.SetLook(WebcamLook);
        _engine?.SetCameraLook(WebcamLook);
    }

    private void ChooseWebcamColour()
    {
        using var dialog = new ColorDialog { Color = _colour, FullOpen = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        _colour = dialog.Color;
        WebcamLookChanged();
    }

    private async Task ToggleWebcamAsync()
    {
        if (_engine is not { IsRecording: true } engine || _busy) return;
        if (engine.IsPaused) { Notify("Press Resume first, then switch the webcam."); return; }
        _cameraProblemShown = false;
        try
        {
            var switching = engine.ToggleWebcamAsync();
            ShowCameraState(engine); // "Wait..." at once
            await switching;
            _status.Text = engine.IsWebcamOn ? "Webcam picture-in-picture ON." : "Webcam OFF.";
        }
        catch (Exception ex) { Notify(ex.Message); }
        ShowCameraState(engine);
    }

    private void ShowCameraState(RecorderEngine engine)
    {
        _bar?.SetCam(engine.WebcamState switch
        {
            CameraState.Running => OverlayBar.Cam.On,
            CameraState.Starting => OverlayBar.Cam.Starting,
            CameraState.Failed => OverlayBar.Cam.Failed,
            _ => OverlayBar.Cam.Off
        });
        // Also while the camera pauses: its last picture stays, here and in the video.
        bool picture = engine.WebcamPicture != null, show = _showCamera && picture;
        if (show && _cameraWindow == null) OpenCameraWindow(engine);
        else if (!show && _cameraWindow != null) CloseCameraWindow();
        if (_cameraWindow != null) _cameraWindow.Waiting = engine.WebcamState != CameraState.Running;
        if (engine.CameraEffectProblem is { } problem && !_effectProblemShown)
        {
            _effectProblemShown = true;
            Notify("The webcam background cannot be changed on this PC: " + problem);
        }
        if (engine.WebcamState == CameraState.Running) { _cameraProblemShown = false; engine.CameraWorks(); }
        else if (engine.WebcamState == CameraState.Failed && !_cameraProblemShown)
        {
            _cameraProblemShown = true;
            if (picture) Notify("The webcam gives no new picture for 20 seconds. Its last picture stays in the video until it is back. Press Cam to take it out.");
            else if (engine.Warning == null) Notify("The webcam stopped. The recording continues without it.");
        }
    }

    // ------------------------------------------------------------ device tests

    private async Task CheckMyPcAsync()
    {
        if (_engine != null || _busy) { _status.Text = "Stop the recording first, then check the PC."; return; }
        _checkPc.Enabled = _checkPcToo.Enabled = false;
        _preparing?.Cancel(); // the check needs the PC for itself
        _status.Text = "Checking this PC...";
        try
        {
            var settings = BuildSettings(anyMonitor: true);
            var result = await SystemCheck.RunAsync(_ffmpegPath, settings,
                _mics.Count, _speakers.Count, _webcams.Count, text => _status.Text = text);
            _preferredMethod = result.BestMethod;
            using var form = new SystemCheckForm(result);
            if (form.ShowDialog(this) == DialogResult.OK)
            {
                _quality.SelectedIndex = result.QualityIndex;
                _fps.SelectedIndex = result.FpsIndex;
                _resolution.SelectedIndex = result.ResolutionIndex;
                _status.Text = "Recommended settings applied for this PC.";
            }
            else _status.Text = "PC check done.";
            SaveSettings();
        }
        catch (Exception ex) { _status.Text = "PC check failed: " + ex.Message; }
        finally { _checkPc.Enabled = _checkPcToo.Enabled = true; }
    }

    private async Task TestMicrophoneAsync()
    {
        if (_mics.Count == 0)
        {
            await DetectDevicesAsync();
            return;
        }
        _testMic.Enabled = false;
        var file = Path.Combine(Path.GetTempPath(), $"apna-mic-{Guid.NewGuid():N}.wav");
        var work = Path.ChangeExtension(file, null);
        try
        {
            const int seconds = 5;
            float peak = 0;
            var deviceId = _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null;
            // Same way as in a real recording, so "test OK" means it also records.
            using (var recorder = AudioTrackRecorder.StartMicrophone(deviceId, file))
            {
                for (int i = 0; i < seconds * 20; i++)
                {
                    if (i % 20 == 0) _status.Text = $"Mic test: speak now... {seconds - i / 20}";
                    await Task.Delay(50);
                    peak = Math.Max(peak, recorder.PeakLevel);
                }
                recorder.Stop(TimeSpan.FromSeconds(seconds));
            }
            int percent = (int)Math.Clamp(peak * 100, 0, 100);
            var result = percent > 2
                ? $"Mic test OK - your voice level reached {percent}%."
                : "Mic test: almost no sound heard. Check the mic is not muted and speak closer.";
            _status.Text = result + (_clearVoice.Checked ? " Cleaning your voice..." : " Now playing your voice...");
            try
            {
                string play = file;
                if (_clearVoice.Checked && _ffmpegPath != null)
                {
                    Directory.CreateDirectory(work);
                    var cleaned = Path.Combine(work, "clear.wav");
                    var (exit, _) = await Ffmpeg.RunAsync(_ffmpegPath, $"-hide_banner -loglevel error -y -i {Ffmpeg.Quote(file)} -af {Ffmpeg.Quote(VoiceCleaner.Prepare(work))} " +
                        $"-c:a pcm_s16le {Ffmpeg.Quote(cleaned)}", TimeSpan.FromSeconds(30), folder: work);
                    if (exit == 0) play = cleaned;
                    _status.Text = result + " Now playing your voice...";
                }
                var speakerId = _systemDevice.SelectedIndex > 0 ? _speakers[_systemDevice.SelectedIndex - 1].Id : null;
                await AudioPlayer.PlayAsync(play, speakerId, _micVolume.Value / 100f); // as loud as it will be in the video
                _status.Text = result + " This is how you will sound in the video.";
            }
            catch (Exception ex) { _status.Text = result + " It could not be played: " + ex.Message; }
        }
        catch (Exception ex)
        {
            _status.Text = "Mic test failed: " + ex.Message;
        }
        finally
        {
            _testMic.Enabled = true;
            try { File.Delete(file); if (Directory.Exists(work)) Directory.Delete(work, true); } catch { /* temp files */ }
        }
    }

    private void TestSpeaker()
    {
        try
        {
            // One-second 880 Hz beep generated in memory - no file needed.
            const int sampleRate = 44100;
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
            {
                int dataSize = sampleRate * 2;
                writer.Write("RIFF".ToCharArray()); writer.Write(36 + dataSize);
                writer.Write("WAVEfmt ".ToCharArray()); writer.Write(16);
                writer.Write((short)1); writer.Write((short)1);
                writer.Write(sampleRate); writer.Write(sampleRate * 2);
                writer.Write((short)2); writer.Write((short)16);
                writer.Write("data".ToCharArray()); writer.Write(dataSize);
                for (int i = 0; i < sampleRate; i++)
                {
                    double fade = Math.Min(1.0, (sampleRate - i) / 4000.0);
                    short s = (short)(Math.Sin(2 * Math.PI * 880 * i / sampleRate) * 12000 * fade);
                    writer.Write(s);
                }
            }
            stream.Position = 0;
            using var player = new SoundPlayer(stream);
            player.PlaySync();
            _status.Text = "Speaker test: you should have heard a beep. If not, check speaker volume/output device.";
        }
        catch (Exception ex)
        {
            _status.Text = "Speaker test failed: " + ex.Message;
        }
    }

    /// <summary>Opens a window with the live camera picture.</summary>
    private void TestWebcam()
    {
        if (_ffmpegPath == null || _webcams.Count == 0) { _status.Text = "No webcam was found. Press Detect devices."; return; }
        if (_engine != null) { _status.Text = "The webcam is used by the recording. Test it before or after recording."; return; }
        _cameraPreview?.Close();
        _cameraPreview = new CameraPreviewForm(_ffmpegPath, _webcams[Math.Max(0, _webcamDevice.SelectedIndex)], WebcamLook);
        _cameraPreview.FormClosed += (sender, _) => { if (_cameraPreview == sender) _cameraPreview = null; };
        _cameraPreview.Show(this);
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_starting)
        {
            e.Cancel = true;
            CancelStart();
        }
        else if (_busy && _engine != null)
        {
            e.Cancel = true;
            _status.Text = "The video is still being saved. Please wait a moment, then close.";
        }
        else if (_engine is { IsRecording: true })
        {
            e.Cancel = true;
            MessageBox.Show(this, "A recording is running. Press Stop first, then close.",
                "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            // The editors would end together with this window, and the changes would be lost without a question.
            foreach (var editor in Application.OpenForms.OfType<EditorForm>().ToList())
            {
                if (editor.WindowState == FormWindowState.Minimized) editor.WindowState = FormWindowState.Normal;
                editor.Activate();
                editor.Close();
                if (!editor.IsDisposed) { e.Cancel = true; return; }
            }
            try { Task.WaitAll(EditorForm.Ending.ToArray(), 3000); } catch { /* cancelled */ } // removes unfinished files
            SaveSettings();
            _prepareTimer.Stop();
            _preparing?.Cancel();
            _tray?.Dispose();
            _audioWatcher?.Dispose();
        }
    }

    // --------------------------------------------------------------- hotkeys

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HotkeyStart = 1, HotkeyPause = 2, HotkeyStop = 3, HotkeyZoom = 4, HotkeyDraw = 5, HotkeyCancel = 6, HotkeyShot = 7;
    private const uint ModControl = 0x0002, ModShift = 0x0004;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Ui.TitleBar(this, Ui.Dark);
        RegisterHotKey(Handle, HotkeyStart, ModControl | ModShift, (uint)Keys.R);
        RegisterHotKey(Handle, HotkeyPause, ModControl | ModShift, (uint)Keys.P);
        RegisterHotKey(Handle, HotkeyStop, ModControl | ModShift, (uint)Keys.S);
        RegisterHotKey(Handle, HotkeyZoom, ModControl | ModShift, (uint)Keys.Z);
        RegisterHotKey(Handle, HotkeyDraw, ModControl | ModShift, (uint)Keys.D);
        RegisterHotKey(Handle, HotkeyShot, ModControl | ModShift, (uint)Keys.X);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyStart);
        UnregisterHotKey(Handle, HotkeyPause);
        UnregisterHotKey(Handle, HotkeyStop);
        UnregisterHotKey(Handle, HotkeyZoom);
        UnregisterHotKey(Handle, HotkeyDraw);
        UnregisterHotKey(Handle, HotkeyShot);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_HOTKEY = 0x0312, WM_DEVICECHANGE = 0x0219, WM_DISPLAYCHANGE = 0x007E;
        if (m.Msg == WM_DISPLAYCHANGE) ScreensChanged();
        if (m.Msg == WM_DEVICECHANGE) DevicesChanged(); // a USB microphone or webcam was connected or removed
        if (m.Msg == WM_HOTKEY)
        {
            // WndProc itself cannot be async (ref parameter), so the hotkey
            // work runs as a fire-and-forget task; each handler catches its
            // own errors and shows them to the user.
            switch (m.WParam.ToInt32())
            {
                case HotkeyStart: _ = StartRecordingAsync(); return;
                case HotkeyPause: _ = PauseOrResumeAsync(); return;
                case HotkeyStop: _ = StopRecordingAsync(); return;
                case HotkeyCancel: if (_starting) CancelStart(); return;
                case HotkeyShot: _ = TakeScreenshotAsync(); return;
                case HotkeyZoom: ToggleZoom(); return;
                case HotkeyDraw: if (_engine is { IsRecording: true }) ToggleDrawing(); return;
            }
        }
        base.WndProc(ref m);
    }
}

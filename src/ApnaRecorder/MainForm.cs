using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Text.Json;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ApnaRecorder;

public sealed class MainForm : Form
{
    // ------------------------------------------------------------ controls
    private readonly ComboBox _sourceKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly ComboBox _monitor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly ComboBox _window = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 340 };
    private readonly Button _refreshWindows = new() { Text = "Refresh", Width = 80 };
    private readonly Button _selectRegion = new() { Text = "⬚ Select area...", Width = 130 };
    private readonly Label _regionLabel = new() { Text = "No area selected", AutoSize = true };

    private readonly ComboBox _quality = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly Label _slowPc = new() { AutoSize = true, Font = new Font("Segoe UI", 8), ForeColor = Color.FromArgb(190, 90, 0), UseMnemonic = false };
    private readonly ComboBox _fps = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 100 };
    private readonly ComboBox _resolution = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 220 };
    private readonly CheckBox _cursor = new() { Text = "🖱 Record mouse pointer", Checked = true, AutoSize = true };
    private readonly CheckBox _highlight = new() { Text = "⭕ Highlight clicks (red = left, blue = right)", Checked = true, AutoSize = true };
    private readonly ComboBox _zoomFactor = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 110 };
    private readonly CheckBox _zoomFollow = new() { Text = "🔍 Zoom follows mouse", Checked = false, AutoSize = true };
    private readonly Button _zoomPreview = new() { Text = "👁 Zoom preview", Width = 120 };
    private readonly Button _zoom = new() { Text = "🔍 Zoom in", Width = 110, Height = 42, Enabled = false };

    private readonly CheckBox _micOn = new() { Text = "🎙 Microphone", Checked = true, AutoSize = true };
    private readonly ComboBox _micDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly TrackBar _micVolume = new() { Minimum = 0, Maximum = 150, Value = 100, Width = 140, Height = 32, TickFrequency = 50 };

    private readonly CheckBox _systemOn = new() { Text = "🔊 System audio (speakers)", Checked = true, AutoSize = true };
    private readonly ComboBox _systemDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly TrackBar _systemVolume = new() { Minimum = 0, Maximum = 150, Value = 100, Width = 140, Height = 32, TickFrequency = 50 };

    private readonly CheckBox _webcamOn = new() { Text = "📷 Webcam picture-in-picture", AutoSize = true };
    private readonly ComboBox _webcamDevice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 300 };
    private readonly ComboBox _webcamSize = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly ComboBox _webcamBackground = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 210 };
    private readonly ComboBox _webcamShape = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private readonly ComboBox _webcamBorder = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
    private readonly Button _webcamBorderColour = new() { Text = "Border colour", Width = 130 };
    private Color _borderColour = Color.White;
    private readonly Button _webcamColour = new() { Text = "Choose colour", Width = 130 };
    private readonly CheckBox _clearVoice = new() { Text = "✨ Clear voice (no noise)", Checked = true, AutoSize = true };
    private readonly Button _testMic = new() { Text = "🎙 Test mic", Width = 90 };
    private readonly Button _testSpeaker = new() { Text = "🔊 Test speaker", Width = 110 };
    private readonly Button _testWebcam = new() { Text = "📷 Test webcam", Width = 125 };
    private readonly Button _detect = new() { Text = "🔄 Detect devices", Width = 130 };
    private readonly Button _checkPc = new() { Text = "🖥 Check my PC", Width = 125 };
    private readonly CheckBox _minimizeOnStart = new() { Text = "🗕 Minimize this window by itself", Checked = true, AutoSize = true };
    private readonly ComboBox _countdown = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 190 };
    private static readonly int[] CountdownSeconds = { 0, 3, 5, 10 };
    private Countdown? _counting;
    private bool _starting, _cancelStart;

    private readonly Button _shot = new() { Text = "📸 Screenshot", Width = 130 };
    private readonly ComboBox _shotKind = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 120 };
    private readonly ComboBox _shotDelay = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 130 };
    private static readonly int[] ShotSeconds = { 0, 3, 5, 10 };
    private readonly CheckBox _shotCopy = new() { Text = "Also copy", Checked = true, AutoSize = true };
    private readonly Button _shotOpen = new() { Text = "📁 Folder ▾", Width = 100 };
    private string _shotFolder = Screenshot.DefaultFolder;
    private readonly CheckBox _panelsInShot = new() { Text = "Side panel + drawer in screenshot", Checked = true, AutoSize = true };
    private readonly CheckBox _panelsInVideo = new() { Text = "Side panel + drawer in video", AutoSize = true };
    private readonly Label _panelsText = new() { AutoSize = true, Font = new Font("Segoe UI", 9), ForeColor = Color.FromArgb(70, 74, 86) };
    private bool _shooting;

    private readonly TextBox _outputFolder = new() { Width = 440 };
    private readonly Button _browse = new() { Text = "📁 Browse...", Width = 90 };

    private readonly Button _start = new() { Text = "⏺ Start recording", Width = 170, Height = 42 };
    private readonly Button _pause = new() { Text = "⏸ Pause", Width = 110, Height = 42, Enabled = false };
    private readonly Button _stop = new() { Text = "⏹ Stop", Width = 110, Height = 42, Enabled = false };
    private readonly Label _timer = new() { Text = "00:00:00", Font = new Font("Consolas", 20, FontStyle.Bold), AutoSize = true };
    private readonly Label _status = new() { Text = "Ready.", AutoSize = true, MaximumSize = new Size(700, 0) };
    private readonly Label _encoderLabel = new() { Text = "Encoder: detecting...", AutoSize = true };

    private readonly ListBox _history = new() { Width = 700, Height = 110 };
    private readonly Button _openFolder = new() { Text = "📂 Open recordings folder", Width = 190 };
    private readonly Button _report = new() { Text = "📄 Last recording report", Width = 190 };
    private readonly Button _pointer = new() { Text = "🖱 Pointer look...", Width = 150 };
    private PointerLook _pointerLook = PointerLook.Windows;
    private readonly Button _editVideo = new() { Text = "✂ Edit video", Width = 120 };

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
    private Point? _cameraPlace; // where the user dragged it to
    private RecordingSettings? _recorded;
    private NotePanel? _note;
    private bool _showCamera = true; // live webcam picture on the screen while recording

    /// <summary>Version from ApnaRecorder.csproj, e.g. 0.7.7.</summary>
    public static readonly string Version = Application.ProductVersion.Split('+')[0];
    private DateTime _lastZoomRecenterUtc = DateTime.MinValue;
    private readonly System.Windows.Forms.Timer _deviceTimer = new() { Interval = 1200 }; // waits until Windows has finished connecting a device
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 200 }; // smooth level animation

    private static string SettingsPath => Path.Combine(StorePackage.DataFolder, "settings.json");

    public MainForm()
    {
        Text = $"ApnaRecorder {Version} - free HD screen recorder";
        ClientSize = new Size(760, 1264);
        MinimumSize = new Size(720, 560);
        AutoScroll = true;
        // Small laptop screens: use the height that is there and scroll the rest.
        var desk = Screen.PrimaryScreen!.WorkingArea;
        if (Height > desk.Height) Size = new Size(Math.Min(Width + SystemInformation.VerticalScrollBarWidth, desk.Width), desk.Height);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(245, 246, 248);
        Font = new Font("Segoe UI", 10);
        Icon = MakeAppIcon();
        _start.BackColor = Color.FromArgb(20, 140, 70);
        _start.ForeColor = Color.White;
        _start.FlatStyle = FlatStyle.Flat;
        _start.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        _stop.BackColor = Color.FromArgb(190, 35, 35);
        _stop.ForeColor = Color.White;
        _stop.FlatStyle = FlatStyle.Flat;
        _stop.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        foreach (var b in new[] { _pause, _zoom })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.White;
            b.Font = new Font("Segoe UI", 10, FontStyle.Bold);
        }
        foreach (var b in new Button[] { _refreshWindows, _selectRegion, _browse, _testMic,
                     _testSpeaker, _testWebcam, _webcamColour, _webcamBorderColour, _zoomPreview, _pointer, _openFolder, _editVideo, _report, _detect, _checkPc, _shot, _shotOpen })
        {
            b.FlatStyle = FlatStyle.Flat;
            b.BackColor = Color.White;
            b.Height = 32;
            b.FlatAppearance.BorderColor = Color.FromArgb(200, 203, 210);
        }
        SetupTrayIcon();

        BuildLayout();
        LoadChoices();
        LoadSettings();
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
        _editVideo.Click += (_, _) => OpenEditor();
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
        _webcamBackground.SelectedIndexChanged += (_, _) => WebcamLookChanged();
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

    // ---------------------------------------------------------------- layout

    private void BuildLayout()
    {
        // Professional dark header bar with logo dot + title.
        var header = new Panel
        {
            Dock = DockStyle.Top, Height = 54,
            BackColor = Color.FromArgb(24, 24, 28)
        };
        var headerTitle = new Label
        {
            Text = "●  ApnaRecorder " + Version,
            Font = new Font("Segoe UI", 16, FontStyle.Bold),
            ForeColor = Color.White, AutoSize = true, Location = new Point(14, 6)
        };
        var headerSub = new Label
        {
            Text = "Free HD screen recorder  ·  no ads  ·  no tracking  ·  no licence key",
            Font = new Font("Segoe UI", 9),
            ForeColor = Color.FromArgb(180, 184, 195), AutoSize = true, Location = new Point(18, 34)
        };
        header.Controls.AddRange(new Control[] { headerTitle, headerSub });
        Controls.Add(header);

        int y = 68;
        Label Heading(string text)
        {
            var label = new Label
            {
                Text = text,
                Font = new Font("Segoe UI", 11, FontStyle.Bold),
                ForeColor = Color.FromArgb(24, 24, 28),
                AutoSize = true, Location = new Point(16, y)
            };
            Controls.Add(label);
            y += 24;
            return label;
        }
        void Row(params Control[] controls)
        {
            int x = 16;
            foreach (var c in controls)
            {
                c.Location = new Point(x, y);
                Controls.Add(c);
                x += c.Width + 10;
            }
            y += 42;
        }

        Heading("🖥  What to record");
        _sourceKind.Items.AddRange(new object[] { "One monitor", "All monitors", "Custom area", "One window" });
        _sourceKind.SelectedIndex = 0;
        Row(_sourceKind, _monitor, _selectRegion);
        Row(_window, _refreshWindows);
        _regionLabel.Location = new Point(16, y);
        Controls.Add(_regionLabel);
        y += 26;

        Heading("🎚  Quality");
        _quality.Items.AddRange(new object[] { "High (sharp, bigger file)", "Balanced (recommended)", "Small file" });
        _quality.SelectedIndex = 1;
        _fps.Items.AddRange(new object[] { "15", "24", "30", "60" });
        _fps.SelectedIndex = 2;
        _resolution.Items.AddRange(new object[] { "Native resolution", "Up to Full HD 1080p", "Up to HD 720p", "Up to 480p" });
        _resolution.SelectedIndex = 0;
        Row(_quality, _fps, _resolution);
        _slowPc.Location = new Point(16, y - 17); // in the gap below the row, empty on most PCs
        Controls.Add(_slowPc);
        _zoomFactor.Items.AddRange(new object[] { "Zoom 1.5x", "Zoom 2x", "Zoom 3x" });
        _zoomFactor.SelectedIndex = 0; // gentle 1.5x default
        Row(_cursor, _highlight, _pointer);
        Row(_zoomFactor, _zoomFollow, _zoomPreview);

        Heading("🎙  Audio");
        Row(_micOn, _micDevice, _micVolume);
        Row(_systemOn, _systemDevice, _systemVolume);
        Row(_testMic, _testSpeaker, _detect, _checkPc, _clearVoice);

        Heading("📷  Webcam");
        _webcamDevice.Items.Add("(Detecting webcam...)");
        _webcamDevice.SelectedIndex = 0;
        _webcamSize.Items.AddRange(new object[] { "Small picture", "Medium picture" });
        _webcamSize.SelectedIndex = 0;
        _webcamBackground.Items.AddRange(new object[] { "Background: as it is", "Background: blur", "Background: one colour" });
        _webcamBackground.SelectedIndex = 0;
        Row(_webcamOn, _webcamDevice, _testWebcam);
        _countdown.Items.AddRange(new object[] { "No countdown", "Countdown 3 seconds", "Countdown 5 seconds", "Countdown 10 seconds" }); // same order as CountdownSeconds
        _countdown.SelectedIndex = 1;
        _webcamShape.Items.AddRange(new object[] { "Shape: wide box", "Shape: rounded box", "Shape: circle", "Shape: oval", "Shape: square" }); // same order as OverlayMask
        _webcamShape.SelectedIndex = 0;
        _webcamBorder.Items.AddRange(new object[] { "No border", "Thin border", "Thick border" });
        _webcamBorder.SelectedIndex = 0;
        Row(_webcamSize, _webcamBackground, _webcamColour);
        Row(_webcamShape, _webcamBorder, _webcamBorderColour);
        Row(_countdown, _minimizeOnStart);

        Heading("📸  Screenshot (PNG)");
        _shotKind.Items.AddRange(new object[] { "Full screen", "Area", "Window" }); // same order as ShotKind
        _shotKind.SelectedIndex = 0;
        _shotDelay.Items.AddRange(new object[] { "No delay", "After 3 seconds", "After 5 seconds", "After 10 seconds" }); // same order as ShotSeconds
        _shotDelay.SelectedIndex = 0;
        Row(_shot, _shotKind, _shotDelay, _shotCopy, _shotOpen);

        Heading("👁  Side panel, drawing tools, live webcam window, countdown");
        Row(_panelsInShot, _panelsInVideo);
        y -= 16;
        _panelsText.Location = new Point(16, y);
        Controls.Add(_panelsText);
        y += 42;

        Heading("💾  Save to");
        Row(_outputFolder, _browse);

        y += 6;
        _timer.Location = new Point(16, y);
        Controls.Add(_timer);
        _start.Location = new Point(210, y);
        _pause.Location = new Point(390, y);
        _zoom.Location = new Point(510, y);
        _stop.Location = new Point(630, y);
        Controls.AddRange(new Control[] { _start, _pause, _zoom, _stop });
        y += 52;

        _encoderLabel.Location = new Point(16, y);
        Controls.Add(_encoderLabel);
        y += 22;
        _status.Location = new Point(16, y);
        Controls.Add(_status);
        y += 34;

        Heading("🎬  Recent recordings (double-click to play)");
        _history.Location = new Point(16, y);
        Controls.Add(_history);
        y += 118;
        _openFolder.Location = new Point(16, y);
        Controls.Add(_openFolder);
        _editVideo.Location = new Point(216, y);
        Controls.Add(_editVideo);

        var hotkeys = new Label
        {
            Text = "Hotkeys: Ctrl+Shift+ R start · P pause · S stop · Z zoom · D draw · X screenshot",
            AutoSize = true, Font = new Font("Segoe UI", 9),
            Location = new Point(16, y + 40)
        };
        Controls.Add(hotkeys);
        _report.Location = new Point(346, y);
        Controls.Add(_report);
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
        _monitor.Visible = _sourceKind.SelectedIndex == 0;
        _window.Visible = _refreshWindows.Visible = _sourceKind.SelectedIndex == 3;
        _selectRegion.Visible = _regionLabel.Visible = _sourceKind.SelectedIndex == 2;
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
                _regionLabel.Text = $"Area: {area.Width} x {area.Height} at {area.X},{area.Y}";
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
            _encoderLabel.Text = "Encoder: FFmpeg not found!";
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
            _encoderLabel.Text = IsBlockedByWindows(ex) ? "Encoder: blocked by Windows" : "Encoder: not found";
            _status.Text = IsBlockedByWindows(ex) ? "Windows (Smart App Control) does not allow ffmpeg.exe here. Press Start to read more." : ex.Message;
            return;
        }
        _encoderLabel.Text = _encoder == null
            ? "Encoder: none worked on this PC"
            : $"Encoder: {Ffmpeg.FriendlyEncoderName(_encoder)} (auto-detected)";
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
        return settings;

        void UseMonitor(RecordingSettings target, Screen screen)
        {
            target.MonitorBounds = screen.Bounds;
            target.MonitorHandle = SystemInterop.MonitorHandle(screen.Bounds);
            (target.MonitorAdapter, target.MonitorIndex) = SystemInterop.FindOutput(screen, _screens.FindIndex(x => x.DeviceName == screen.DeviceName));
        }
    }

    private async Task StartRecordingAsync()
    {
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
            _starting = _stop.Enabled = true; // Stop cancels
            await engine.StartAsync(settings, (tests, camera) => CountDownAsync(settings, engine, tests, camera));
            if (_cancelStart) throw new OperationCanceledException(); // Stop was pressed while the first picture was awaited
            _starting = false;
            if (_encoder != settings.Encoder && settings.Encoder is { } other) StartCache.Set("encoder", "best", other);
            _encoder = settings.Encoder;

            if (settings.HighlightClicks)
            {
                _clicks = new ClickHighlighter();
                _clicks.Start();
            }

            _pause.Enabled = true;
            _pause.Text = "⏸ Pause";
            _zoom.Enabled = true;
            _zoom.Text = "🔍 Zoom in";
            _stop.Enabled = true;
            var (videoW, videoH) = CaptureCommand.TargetSize(settings);
            int kbps = Ffmpeg.BitrateKbps(videoW, videoH, settings.Fps, settings.Quality);
            _status.Text = $"Recording {videoW}x{videoH}, {settings.Fps} fps, ~{kbps / 1000.0:0.0} Mbps - {_engine.CaptureMethodName}. " +
                           (_engine.Warning ?? "Ctrl+Shift+P pause, Ctrl+Shift+Z zoom, Ctrl+Shift+S stop.");
            _uiTimer.Start();
            ShowOverlayBar(settings);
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
        if (_slowPc.Text != text) _slowPc.Text = text;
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
                _pause.Text = "⏸ Pause";
                _status.Text = "Recording...";
            }
            else
            {
                _pause.Enabled = false;
                await _engine.PauseAsync();
                _pause.Text = "▶ Resume";
                _pause.Enabled = true;
                _status.Text = "Paused. The paused time will not be in the video.";
            }
        }
        catch (Exception ex) { Notify(ex.Message); }
        finally { _pauseBusy = false; }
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
            _status.Text = "Finishing video (mixing audio)...";
            _uiTimer.Stop();
            WindowState = FormWindowState.Normal;
            var finalPath = await _engine.StopAsync(text =>
            {
                try { BeginInvoke(() => { if (_busy) _status.Text = text; }); } catch (InvalidOperationException) { }
            });
            _busy = false; // late progress messages must not replace the result
            _timer.Text = "00:00:00";
            _status.Text = $"Saved in {_engine.SavingTime.TotalSeconds:0.0} s: {finalPath}\n{_engine.Smoothness}" + (_engine.Warning == null ? "" : "\n" + _engine.Warning);
            RefreshHistory();
        }
        catch (Exception ex)
        {
            _status.Text = "Stop failed - see message.";
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _busy = false;
            if (_tray != null) _tray.Text = "ApnaRecorder";
            WindowState = FormWindowState.Normal;
            Activate();
            _engine?.Dispose();
            _engine = null;
            _start.Enabled = _ffmpegPath != null;
            DevicesChanged(); // anything connected during the recording
            if (_screensChanged) ScreensChanged();
            _stop.Enabled = false;
            _pause.Enabled = false;
            _pause.Text = "⏸ Pause";
            _zoom.Enabled = false;
            _zoom.Text = "🔍 Zoom in";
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
        (_panelsInShot.Checked ? "Screenshot: SHOWS them, as you see them on the screen." : "Screenshot: HIDES them, only your screen.") + Environment.NewLine +
        (_panelsInVideo.Checked ? "Video: SHOWS them. The webcam is there twice if you move its window. The countdown ends before the video begins."
            : "Video: HIDES them, only your screen and your webcam picture.");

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
        _cameraPlace = null;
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
            _zoom.Text = _engine.IsZoomed ? "🔍 Zoom out" : "🔍 Zoom in";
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
        _timer.ForeColor = _engine.IsPaused ? Color.Gray : Color.Red;
        if (!_pauseBusy) _bar?.SetTimer(t, _engine.IsPaused);
        ShowCameraState(_engine);
        _bar?.SetLevels(_engine.MicLevel, _engine.SystemLevel);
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
    }

    private void OpenSelectedRecording()
    {
        if (_history.SelectedItem is not string item) return;
        var name = item.Split("   (")[0];
        var path = Path.Combine(_outputFolder.Text, name);
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    private void OpenEditor()
    {
        if (_ffmpegPath == null || _encoder == null) { _status.Text = "The editor needs FFmpeg and a working encoder."; return; }
        var files = new List<string>();
        if (_history.SelectedItem is string item)
        {
            var path = Path.Combine(_outputFolder.Text, item.Split("   (")[0]);
            if (File.Exists(path)) files.Add(path);
        }
        else
        {
            using var dialog = new OpenFileDialog
            {
                Title = "Choose a video to edit", Multiselect = true, InitialDirectory = _outputFolder.Text,
                Filter = "Videos|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.m4v;*.ts;*.flv|All files|*.*"
            };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            files.AddRange(dialog.FileNames);
        }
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
        public int QualityIndex { get; set; } = 1;
        public int FpsIndex { get; set; } = 2;
        public int ResolutionIndex { get; set; }
        public bool Cursor { get; set; } = true;
        public bool Highlight { get; set; } = true;
        public int ZoomIndex { get; set; }
        public bool Mic { get; set; } = true;
        public bool SystemAudio { get; set; } = true;
        public bool ClearVoice { get; set; } = true;
        public bool Webcam { get; set; }
        public int WebcamSizeIndex { get; set; }
        public int WebcamShapeIndex { get; set; }
        public int WebcamBorderIndex { get; set; }
        public int WebcamBorderColour { get; set; } = Color.White.ToArgb();
        public int WebcamBackgroundIndex { get; set; }
        public int WebcamColour { get; set; } = CameraLook.Original.Colour.ToArgb();
        public bool ShowCamera { get; set; } = true;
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
                WebcamColour = _colour.ToArgb(),
                ShowCamera = _showCamera,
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
            _colour = Color.FromArgb(255, Color.FromArgb(saved.WebcamColour));
            _showCamera = saved.ShowCamera;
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

        var box = CaptureCommand.WebcamBox(settings).Size;
        var area = settings.Kind == CaptureKind.Window ? Screen.PrimaryScreen!.Bounds
            : settings.Kind == CaptureKind.AllMonitors ? Screen.PrimaryScreen!.Bounds : settings.Area;
        double zoom = settings.Kind == CaptureKind.Window ? 1 : settings.Area.Width / (double)CaptureCommand.TargetSize(settings).W;
        var window = _cameraWindow = new CameraWindow(box, area, zoom, settings.WebcamLook.Shape);
        window.HideClicked += () => ShowCameraWindow(false);
        if (_cameraPlace is { } place) window.MoveTo(place);
        window.MovedByUser += p => _cameraPlace = p;
        window.FormClosing += (_, _) => engine.CameraPicture -= window.ShowPicture;
        // It appears together with its first picture, never empty.
        window.FirstPicture += () =>
        {
            if (_cameraWindow != window || window.IsDisposed) return;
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
        _webcamBorderColour.Enabled = _webcamBorder.SelectedIndex > 0;
        _webcamBorderColour.BackColor = _webcamBorderColour.Enabled ? _borderColour : Color.White;
        _webcamBorderColour.ForeColor = _webcamBorderColour.Enabled && _borderColour.GetBrightness() < 0.6f ? Color.White : Color.Black;
        if (_engine is { IsRecording: true }) _status.Text = "The webcam shape changes with the next recording.";
        else if (_cameraPreview != null) TestWebcam(); // opens again in the new shape
    }

    /// <summary>Also works while the camera is running, in the test window and in the recording.</summary>
    private void WebcamLookChanged()
    {
        _webcamColour.Enabled = _webcamBackground.SelectedIndex == (int)CameraBackground.Colour;
        _webcamColour.BackColor = _webcamColour.Enabled ? _colour : Color.White;
        _webcamColour.ForeColor = _webcamColour.Enabled && _colour.GetBrightness() < 0.6f ? Color.White : Color.Black;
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
        _checkPc.Enabled = false;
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
        finally { _checkPc.Enabled = true; }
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

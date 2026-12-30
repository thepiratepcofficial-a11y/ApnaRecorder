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
    private readonly Button _testMic = new() { Text = "🎙 Test mic", Width = 90 };
    private readonly Button _testSpeaker = new() { Text = "🔊 Test speaker", Width = 110 };
    private readonly Button _testWebcam = new() { Text = "📷 Test webcam", Width = 110 };
    private readonly Button _checkPc = new() { Text = "🖥 Check my PC", Width = 120 };
    private readonly CheckBox _minimizeOnStart = new() { Text = "🗕 Minimize window when recording starts", Checked = true, AutoSize = true };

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

    // --------------------------------------------------------------- state
    private readonly List<Screen> _screens = new();
    private List<WindowInfo> _windows = new();
    private List<AudioDeviceInfo> _mics = new();
    private List<AudioDeviceInfo> _speakers = new();
    private Rectangle? _region;
    private string? _ffmpegPath;
    private string? _encoder;
    private RecorderEngine? _engine;
    private ClickHighlightOverlay? _overlay;
    private OverlayBar? _bar;
    private NotifyIcon? _tray;
    private List<string> _webcams = new();
    private DateTime _lastZoomRecenterUtc = DateTime.MinValue;
    private bool _zoomBusy;
    private readonly System.Windows.Forms.Timer _uiTimer = new() { Interval = 200 }; // smooth level animation

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ApnaRecorder", "settings.json");

    public MainForm()
    {
        Text = "ApnaRecorder - free HD screen recorder";
        ClientSize = new Size(760, 1000);
        MinimumSize = new Size(720, 760);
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
                     _testSpeaker, _testWebcam, _zoomPreview, _openFolder })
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
        RefreshHistory();

        _uiTimer.Tick += (_, _) => UpdateTimer();
        _sourceKind.SelectedIndexChanged += (_, _) => UpdateSourceControls();
        _selectRegion.Click += (_, _) => PickRegion();
        _refreshWindows.Click += (_, _) => LoadWindows();
        _browse.Click += (_, _) => BrowseFolder();
        _start.Click += async (_, _) => await StartRecordingAsync();
        _pause.Click += async (_, _) => await PauseOrResumeAsync();
        _zoom.Click += async (_, _) => await ToggleZoomAsync();
        _stop.Click += async (_, _) => await StopRecordingAsync();
        _openFolder.Click += (_, _) => OpenFolder();
        _history.DoubleClick += (_, _) => OpenSelectedRecording();
        _testMic.Click += async (_, _) => await TestMicrophoneAsync();
        _testSpeaker.Click += (_, _) => TestSpeaker();
        _testWebcam.Click += async (_, _) => await TestWebcamAsync();
        _checkPc.Click += async (_, _) => await CheckMyPcAsync();
        _zoomPreview.Click += (_, _) =>
        {
            double factor = _zoomFactor.SelectedIndex switch { 0 => 1.5, 2 => 3.0, _ => 2.0 };
            new ZoomPreviewForm(factor).Show(this);
        };
        FormClosing += OnFormClosing;

        Shown += async (_, _) => await DetectEncoderAsync();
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
            Text = "●  ApnaRecorder",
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
        _zoomFactor.Items.AddRange(new object[] { "Zoom 1.5x", "Zoom 2x", "Zoom 3x" });
        _zoomFactor.SelectedIndex = 0; // gentle 1.5x default
        Row(_cursor, _highlight);
        Row(_zoomFactor, _zoomFollow, _zoomPreview);

        Heading("🎙  Audio");
        Row(_micOn, _micDevice, _micVolume);
        Row(_systemOn, _systemDevice, _systemVolume);
        Row(_testMic, _testSpeaker, _checkPc);

        Heading("📷  Webcam");
        _webcamDevice.Items.Add("(Detecting webcam...)");
        _webcamDevice.SelectedIndex = 0;
        Row(_webcamOn, _webcamDevice, _testWebcam);
        Row(_minimizeOnStart);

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

        var hotkeys = new Label
        {
            Text = "Hotkeys: Ctrl+Shift+R Start · P Pause · S Stop · Z Zoom in/out",
            AutoSize = true,
            Location = new Point(220, y + 4)
        };
        Controls.Add(hotkeys);
    }

    private void LoadChoices()
    {
        _screens.AddRange(Screen.AllScreens);
        for (int i = 0; i < _screens.Count; i++)
        {
            var b = _screens[i].Bounds;
            _monitor.Items.Add($"Monitor {i + 1}: {b.Width} x {b.Height}" +
                               (_screens[i].Primary ? " (main)" : "") + $"  at {b.X},{b.Y}");
        }
        if (_monitor.Items.Count > 0) _monitor.SelectedIndex = 0;

        LoadWindows();

        _mics = AudioDevices.Microphones();
        _micDevice.Items.Add("(Default microphone)");
        foreach (var m in _mics) _micDevice.Items.Add(m.Name);
        _micDevice.SelectedIndex = 0;
        if (_mics.Count == 0)
        {
            _micOn.Checked = false; _micOn.Enabled = false;
            _micDevice.Items[0] = "(No microphone detected - plug one in and reopen)";
        }

        _speakers = AudioDevices.Speakers();
        _systemDevice.Items.Add("(Default speakers)");
        foreach (var s in _speakers) _systemDevice.Items.Add(s.Name);
        _systemDevice.SelectedIndex = 0;
        if (_speakers.Count == 0)
        {
            _systemOn.Checked = false; _systemOn.Enabled = false;
            _systemDevice.Items[0] = "(No speakers detected)";
        }

        _outputFolder.Text = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "ApnaRecorder");
        UpdateSourceControls();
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
        try
        {
            _encoder = await Ffmpeg.ProbeEncoderAsync(_ffmpegPath);
        }
        catch (Exception ex)
        {
            _encoderLabel.Text = "Encoder: blocked by Windows";
            _status.Text = FriendlyError(ex);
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
        _webcams = await Ffmpeg.ListWebcamsAsync(_ffmpegPath);
        _webcamDevice.Items.Clear();
        if (_webcams.Count == 0)
        {
            _webcamDevice.Items.Add("(No webcam detected)");
            _webcamOn.Checked = false;
            _webcamOn.Enabled = false;
            _testWebcam.Enabled = false;
        }
        else
        {
            foreach (var cam in _webcams) _webcamDevice.Items.Add(cam);
            _webcamOn.Enabled = true;
            _testWebcam.Enabled = true;
        }
        _webcamDevice.SelectedIndex = 0;
    }

    private RecordingSettings BuildSettings()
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
            HighlightClicks = _highlight.Checked,
            ZoomFactor = _zoomFactor.SelectedIndex switch { 0 => 1.5, 2 => 3.0, _ => 2.0 },
            ZoomFollowMouse = _zoomFollow.Checked,
            RecordMicrophone = _micOn.Checked,
            MicrophoneDeviceId = _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null,
            MicrophoneVolume = _micVolume.Value / 100.0,
            RecordSystemAudio = _systemOn.Checked,
            SystemDeviceId = _systemDevice.SelectedIndex > 0 ? _speakers[_systemDevice.SelectedIndex - 1].Id : null,
            SystemVolume = _systemVolume.Value / 100.0,
            WebcamEnabled = _webcamOn.Checked && _webcams.Count > 0,
            WebcamDeviceName = _webcams.Count > 0 && _webcamDevice.SelectedIndex >= 0
                ? _webcams[_webcamDevice.SelectedIndex] : null,
            OutputFolder = _outputFolder.Text.Trim(),
            Encoder = _encoder
        };

        switch (_sourceKind.SelectedIndex)
        {
            case 0:
                settings.Kind = CaptureKind.Monitor;
                settings.MonitorIndex = Math.Max(0, _monitor.SelectedIndex);
                settings.Area = _screens[settings.MonitorIndex].Bounds;
                break;
            case 1:
                settings.Kind = CaptureKind.AllMonitors;
                settings.Area = SystemInformation.VirtualScreen;
                break;
            case 2:
                settings.Kind = CaptureKind.Region;
                settings.MonitorIndex = Math.Max(0,
                    Array.FindIndex(_screens.ToArray(), s => s.Bounds.Contains(_region?.Location ?? Point.Empty)));
                settings.Area = _region ?? throw new InvalidOperationException(
                    "Please click \"Select area...\" and drag over the part of the screen to record.");
                break;
            default:
                settings.Kind = CaptureKind.Window;
                if (_window.SelectedIndex < 0)
                    throw new InvalidOperationException("Please choose a window to record.");
                settings.WindowHandle = _windows[_window.SelectedIndex].Handle;
                settings.SourceSize = WindowEnumerator.WindowSize(settings.WindowHandle);
                break;
        }
        if (settings.Kind != CaptureKind.Window)
            settings.SourceSize = settings.Area.Size;
        return settings;
    }

    private async Task StartRecordingAsync()
    {
        if (_engine is { IsRecording: true }) return;
        try
        {
            if (_ffmpegPath == null) await DetectEncoderAsync();
            if (_ffmpegPath == null) return;

            var settings = BuildSettings();
            SaveSettings(settings);
            _status.Text = "Starting...";
            _engine = new RecorderEngine(_ffmpegPath);
            await _engine.StartAsync(settings);
            _encoder = settings.Encoder;

            if (settings.HighlightClicks)
            {
                _overlay = new ClickHighlightOverlay();
                _overlay.Start();
            }

            _start.Enabled = false;
            _pause.Enabled = true;
            _pause.Text = "⏸ Pause";
            _zoom.Enabled = true;
            _zoom.Text = "🔍 Zoom in";
            _stop.Enabled = true;
            int kbps = Ffmpeg.BitrateKbps(settings.SourceSize.Width, settings.SourceSize.Height,
                settings.Fps, settings.Quality);
            _status.Text = $"Recording at {settings.Quality} quality (~{kbps / 1000.0:0.0} Mbps, {_engine.CaptureMethod}). " +
                           "Ctrl+Shift+P pause, Ctrl+Shift+Z zoom, Ctrl+Shift+S stop.";
            _uiTimer.Start();
            ShowOverlayBar(settings.WebcamEnabled);
            if (_tray != null)
            {
                _tray.Text = "ApnaRecorder - recording";
                _tray.ShowBalloonTip(2000, "ApnaRecorder", "Recording started. Use the side bar or tray icon to pause/stop.", ToolTipIcon.Info);
            }
            if (_minimizeOnStart.Checked)
                WindowState = FormWindowState.Minimized;
        }
        catch (Exception ex)
        {
            _status.Text = "Could not start.";
            MessageBox.Show(this, FriendlyError(ex), "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task PauseOrResumeAsync()
    {
        if (_engine is not { IsRecording: true }) return;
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
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private async Task StopRecordingAsync()
    {
        if (_engine is not { IsRecording: true }) return;
        try
        {
            _stop.Enabled = false;
            _pause.Enabled = false;
            _status.Text = "Finishing video (mixing audio)...";
            var finalPath = await _engine.StopAsync();
            _uiTimer.Stop();
            _timer.Text = "00:00:00";
            _status.Text = "Saved: " + finalPath;
            RefreshHistory();
        }
        catch (Exception ex)
        {
            _status.Text = "Stop failed - see message.";
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _bar?.Close();
            _bar?.Dispose();
            _bar = null;
            if (_tray != null) _tray.Text = "ApnaRecorder";
            WindowState = FormWindowState.Normal;
            Activate();
            _overlay?.Dispose();
            _overlay = null;
            _engine?.Dispose();
            _engine = null;
            _start.Enabled = _ffmpegPath != null;
            _stop.Enabled = false;
            _pause.Enabled = false;
            _pause.Text = "⏸ Pause";
            _zoom.Enabled = false;
            _zoom.Text = "🔍 Zoom in";
        }
    }

    private async Task ToggleZoomAsync()
    {
        if (_engine is not { IsRecording: true } || _engine.IsPaused || _zoomBusy) return;
        _zoomBusy = true;
        try
        {
            _zoom.Enabled = false;
            await _engine.ToggleZoomAsync(Cursor.Position);
            _zoom.Text = _engine.IsZoomed ? "🔍 Zoom out" : "🔍 Zoom in";
            _bar?.SetZoom(_engine.IsZoomed);
            _status.Text = _engine.IsZoomed
                ? "Zoomed in on the mouse area. Ctrl+Shift+Z = zoom out."
                : "Zoomed out to the full area.";
            _lastZoomRecenterUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            _zoomBusy = false;
            _zoom.Enabled = _engine is { IsRecording: true };
        }
    }

    /// <summary>Turns the Windows "Application Control policy has blocked this file"
    /// error (Smart App Control vs unsigned ffmpeg.exe from a downloaded zip)
    /// into steps the user can actually follow.</summary>
    private static string FriendlyError(Exception ex)
    {
        if (ex.Message.Contains("Application Control policy", StringComparison.OrdinalIgnoreCase))
            return "Windows blocked ffmpeg.exe (Smart App Control, because the app is not code-signed yet).\n\n" +
                   "Fix: install ApnaRecorder with ApnaRecorder-Setup.exe instead of the portable zip. " +
                   "If you use the zip, right-click the downloaded zip > Properties > tick Unblock > OK, " +
                   "then extract it again into a fresh folder and run ApnaRecorder.exe from there.";
        return ex.Message;
    }

    private void UpdateTimer()
    {
        if (_engine == null) return;
        var t = _engine.Elapsed;
        _timer.Text = $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
        _timer.ForeColor = _engine.IsPaused ? Color.Gray : Color.Red;
        _bar?.SetTimer(t, _engine.IsPaused);
        _bar?.SetLevels(_engine.MicLevel, _engine.SystemLevel);
        if (_tray != null && _engine.IsRecording)
            _tray.Text = $"ApnaRecorder - {( _engine.IsPaused ? "paused" : "recording")} {_timer.Text}";

        // Zoom follow: mouse left the zoomed area -> re-center (with a
        // cooldown so fast mouse moves do not cause constant switching).
        if (_engine.IsZoomed && _zoomFollow.Checked && !_zoomBusy &&
            DateTime.UtcNow - _lastZoomRecenterUtc > TimeSpan.FromSeconds(2))
        {
            _zoomBusy = true;
            _ = _engine.RecenterZoomIfMouseOutsideAsync(Cursor.Position)
                .ContinueWith(task =>
                {
                    if (task.Status == TaskStatus.RanToCompletion && task.Result)
                        _lastZoomRecenterUtc = DateTime.UtcNow;
                    _zoomBusy = false;
                }, TaskScheduler.FromCurrentSynchronizationContext());
        }
    }

    // --------------------------------------------------------------- history

    private void RefreshHistory()
    {
        _history.Items.Clear();
        try
        {
            if (!Directory.Exists(_outputFolder.Text)) return;
            foreach (var file in new DirectoryInfo(_outputFolder.Text)
                         .GetFiles("*.mp4").OrderByDescending(f => f.LastWriteTime).Take(50))
            {
                _history.Items.Add($"{file.Name}   ({file.Length / 1024.0 / 1024.0:0.0} MB, {file.LastWriteTime:g})");
            }
        }
        catch { /* folder may not exist yet */ }
    }

    private void OpenSelectedRecording()
    {
        if (_history.SelectedItem is not string item) return;
        var name = item.Split("   (")[0];
        var path = Path.Combine(_outputFolder.Text, name);
        if (File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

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
        public bool Webcam { get; set; }
        public bool MinimizeOnStart { get; set; } = true;
    }

    private void SaveSettings(RecordingSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            var saved = new SavedSettings
            {
                OutputFolder = settings.OutputFolder,
                QualityIndex = _quality.SelectedIndex,
                FpsIndex = _fps.SelectedIndex,
                ResolutionIndex = _resolution.SelectedIndex,
                Cursor = _cursor.Checked,
                Highlight = _highlight.Checked,
                ZoomIndex = _zoomFactor.SelectedIndex,
                Mic = _micOn.Checked,
                SystemAudio = _systemOn.Checked,
                Webcam = _webcamOn.Checked,
                MinimizeOnStart = _minimizeOnStart.Checked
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
            _webcamOn.Checked = saved.Webcam;
            _minimizeOnStart.Checked = saved.MinimizeOnStart;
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

    private void ShowOverlayBar(bool webcamOn)
    {
        _bar?.Close();
        _bar = new OverlayBar();
        _bar.SetCam(webcamOn);
        _bar.PauseClicked += async () => await PauseOrResumeAsync();
        _bar.ZoomClicked += async () => await ToggleZoomAsync();
        _bar.StopClicked += async () => await StopRecordingAsync();
        _bar.CamClicked += async () => await ToggleWebcamAsync();
        _bar.DrawClicked += () => new DrawOverlay().Show();
        _bar.Show();
    }

    private async Task ToggleWebcamAsync()
    {
        if (_engine is not { IsRecording: true } || _engine.IsPaused) return;
        try
        {
            await _engine.ToggleWebcamAsync();
            _bar?.SetCam(_engine.IsWebcamOn);
            _status.Text = _engine.IsWebcamOn ? "Webcam picture-in-picture ON." : "Webcam OFF.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    // ------------------------------------------------------------ device tests

    private async Task CheckMyPcAsync()
    {
        _checkPc.Enabled = false;
        _status.Text = "Checking this PC...";
        try
        {
            bool hardware = _encoder is "h264_nvenc" or "h264_qsv" or "h264_amf" or "h264_mf";
            var result = await SystemCheck.RunAsync(
                _ffmpegPath,
                _encoder == null ? "not detected yet" : Ffmpeg.FriendlyEncoderName(_encoder),
                hardware,
                _mics.Count, _speakers.Count, _webcams.Count);
            var answer = MessageBox.Show(this,
                result.Report + "\nApply the recommended settings now?",
                "ApnaRecorder - Check my PC",
                MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (answer == DialogResult.Yes)
            {
                _quality.SelectedIndex = result.QualityIndex;
                _fps.SelectedIndex = result.FpsIndex;
                _resolution.SelectedIndex = result.ResolutionIndex;
                _status.Text = "Recommended settings applied for this PC.";
            }
            else _status.Text = "PC check done.";
        }
        finally { _checkPc.Enabled = true; }
    }

    private async Task TestMicrophoneAsync()
    {
        if (_mics.Count == 0)
        {
            _status.Text = "No microphone detected. Plug in a mic/headset, then reopen ApnaRecorder.";
            return;
        }
        _testMic.Enabled = false;
        _status.Text = "Mic test: speak now (3 seconds)...";
        try
        {
            float peak = 0;
            var deviceId = _micDevice.SelectedIndex > 0 ? _mics[_micDevice.SelectedIndex - 1].Id : null;
            using var capture = new WasapiCapture(AudioDevices.Resolve(deviceId, DataFlow.Capture));
            capture.DataAvailable += (_, e) =>
            {
                for (int i = 0; i + 3 < e.BytesRecorded; i += 4)
                {
                    float sample = Math.Abs(BitConverter.ToSingle(e.Buffer, i));
                    if (sample > peak) peak = sample;
                }
            };
            capture.StartRecording();
            await Task.Delay(3000);
            capture.StopRecording();
            int percent = (int)Math.Clamp(peak * 100, 0, 100);
            _status.Text = percent > 2
                ? $"Mic test OK - your voice level reached {percent}%. Mic is working."
                : "Mic test: almost no sound heard. Check the mic is not muted and speak closer.";
        }
        catch (Exception ex)
        {
            _status.Text = "Mic test failed: " + ex.Message;
        }
        finally { _testMic.Enabled = true; }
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

    private async Task TestWebcamAsync()
    {
        if (_ffmpegPath == null || _webcams.Count == 0)
        {
            _status.Text = "No webcam detected.";
            return;
        }
        _testWebcam.Enabled = false;
        _status.Text = "Webcam test: checking camera (2 seconds)...";
        try
        {
            var name = _webcams[Math.Max(0, _webcamDevice.SelectedIndex)];
            var args = $"-hide_banner -loglevel error -f dshow -video_size 640x360 -framerate 30 " +
                       $"-i video={Ffmpeg.Quote(name)} -t 2 -f null -";
            var (exitCode, output) = await Ffmpeg.RunAsync(_ffmpegPath, args, TimeSpan.FromSeconds(20));
            _status.Text = exitCode == 0
                ? $"Webcam test OK - '{name}' is working. Tick the webcam box to show it in recordings."
                : "Webcam test failed. Camera may be busy in another app. " + output.Trim();
        }
        catch (Exception ex)
        {
            _status.Text = "Webcam test failed: " + ex.Message;
        }
        finally { _testWebcam.Enabled = true; }
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_engine is { IsRecording: true })
        {
            e.Cancel = true;
            MessageBox.Show(this, "A recording is running. Press Stop first, then close.",
                "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            _tray?.Dispose();
        }
    }

    // --------------------------------------------------------------- hotkeys

    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint modifiers, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private const int HotkeyStart = 1, HotkeyPause = 2, HotkeyStop = 3, HotkeyZoom = 4;
    private const uint ModControl = 0x0002, ModShift = 0x0004;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        RegisterHotKey(Handle, HotkeyStart, ModControl | ModShift, (uint)Keys.R);
        RegisterHotKey(Handle, HotkeyPause, ModControl | ModShift, (uint)Keys.P);
        RegisterHotKey(Handle, HotkeyStop, ModControl | ModShift, (uint)Keys.S);
        RegisterHotKey(Handle, HotkeyZoom, ModControl | ModShift, (uint)Keys.Z);
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        UnregisterHotKey(Handle, HotkeyStart);
        UnregisterHotKey(Handle, HotkeyPause);
        UnregisterHotKey(Handle, HotkeyStop);
        UnregisterHotKey(Handle, HotkeyZoom);
        base.OnHandleDestroyed(e);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_HOTKEY = 0x0312;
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
                case HotkeyZoom: _ = ToggleZoomAsync(); return;
            }
        }
        base.WndProc(ref m);
    }
}

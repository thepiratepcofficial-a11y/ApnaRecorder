using System.Diagnostics;

namespace ApnaRecorder;

/// <summary>How the main window looks: a menu on the left, one page per subject, and the bar with Start below all of them.</summary>
public sealed partial class MainForm
{
    private readonly Panel _side = new() { Dock = DockStyle.Left, BackColor = Ui.Side }, _bottom = new() { Dock = DockStyle.Bottom }, _content = new() { Dock = DockStyle.Fill };
    private readonly List<FlatButton> _menu = new();
    private readonly CardPanel _sourceCard = new("Picture"), _webcamCard = new("Webcam"), _videosCard = new("Recordings");
    private readonly PagePanel[] _pages =
    {
        new("Record", "Choose what you want to record, then press the red button."), new("Sound", "Your voice and the sound of the PC."),
        new("Webcam", "A small picture of you in the video."), new("Screenshot", "A picture of the screen as a PNG file."),
        new("My videos", "Play, edit or find your recordings."), new("Settings", "This PC, the look of the app and where videos are saved.")
    };
    private readonly ToolTip _tips = new() { AutoPopDelay = 15000 };
    private readonly Font _big = new("Segoe UI", 21, FontStyle.Bold), _small = new("Segoe UI", 9);

    private void BuildLayout()
    {
        static (Control, string, double) Named(string label, Control c, double share = 1) => CardPanel.Named(label, c, share);
        static void Fill(ComboBox box, int chosen, params string[] items) { box.Items.AddRange(items); box.SelectedIndex = chosen; }

        Fill(_sourceKind, 0, "One monitor", "All monitors", "Custom area", "One window");
        Fill(_quality, 1, "High (sharp, bigger file)", "Balanced (recommended)", "Small file");
        Fill(_fps, 2, "15", "24", "30", "60");
        Fill(_resolution, 0, "As on the screen", "Up to Full HD 1080p", "Up to HD 720p", "Up to 480p");
        Fill(_zoomFactor, 0, "1.5 times", "2 times", "3 times");
        Fill(_countdown, 1, "No countdown", "3 seconds", "5 seconds", "10 seconds"); // same order as CountdownSeconds
        Fill(_webcamDevice, 0, "(Looking for a webcam...)");
        Fill(_webcamSize, 0, "Small", "Medium");
        Fill(_webcamBackground, 0, "As it is", "Blurred", "One colour");
        Fill(_webcamShape, 0, "Wide box", "Rounded box", "Circle", "Oval", "Square"); // same order as OverlayMask
        Fill(_webcamBorder, 0, "No border", "Thin", "Thick");
        Fill(_shotKind, 0, "Full screen", "Area", "Window"); // same order as ShotKind
        Fill(_shotDelay, 0, "At once", "After 3 seconds", "After 5 seconds", "After 10 seconds"); // same order as ShotSeconds

        // ---- pages
        var sources = new CardPanel("", plain: true).Row(new PickCard(_sourceKind, 0, "mon", "One monitor", "The whole screen"), new PickCard(_sourceKind, 1, "mons", "All monitors", "Side by side"),
            new PickCard(_sourceKind, 2, "area", "Custom area", "Draw a box"), new PickCard(_sourceKind, 3, "win", "One window", "Only one program"));
        _sourceCard.Row(Named("", _monitor), Named("", _window), Named("", _refreshWindows, 0), Named("", _selectRegion, 0), Named("", _regionLabel))
            .Row(Named("Quality", _quality, 1.3), Named("Size", _resolution, 1.1), Named("Pictures per second", _fps, 0.8))
            .Row(Named("", _slowPc), Named("", _checkPc, 0));
        _sourceCard.Show(_slowPc, false);
        var mouse = new CardPanel("Mouse and zoom").Row(_cursor).Row(_highlight).Row(_zoomFollow)
            .Row(Named("How far it zooms", _zoomFactor), Named("", _zoomPreview, 0)).Row(_pointer);
        var before = new CardPanel("Before it starts").Row(Named("Countdown", _countdown)).Row(_minimizeOnStart);
        _pages[0].Add(sources).Add(_sourceCard).Add(mouse, before);

        var mic = new CardPanel("Microphone").Row(_micOn).Row(_micDevice).Row(Named("Loudness", _micVolume)).Row(Named("What the microphone hears now", _micLevel)).Row(_micHint).Row(_clearVoice).Row(_testMic);
        var speakers = new CardPanel("PC sound").Row(_systemOn).Row(_systemDevice).Row(Named("Loudness", _systemVolume)).Row(Named("What the PC plays now", _pcLevel)).Row(_testSpeaker);
        var find = new CardPanel("Is something missing?").Row(Named("", Plain("Connect the microphone or webcam, then look again. Most are found by themselves.")), Named("", _detect, 0));
        _pages[1].Add(mic, speakers).Add(find);

        _webcamCard.Row(_webcamOn).Row(_webcamDevice).Row(Named("Size", _webcamSize), Named("Shape", _webcamShape))
            .Row(Named("Border", _webcamBorder), Named("", _webcamBorderColour, 0)).Row(Named("Background", _webcamBackground), Named("", _webcamColour, 0));
        var look = new CardPanel("This is how it looks in the video").Row(_sketch).Row(_testWebcam);
        _pages[2].Add(look, _webcamCard);

        var kinds = new CardPanel("", plain: true).Row(new PickCard(_shotKind, 0, "mon", "Full screen", "Everything you see"), new PickCard(_shotKind, 1, "area", "Area", "Draw a box"),
            new PickCard(_shotKind, 2, "win", "Window", "Click one window"));
        var shot = new CardPanel("Take it").Row(Named("When", _shotDelay)).Row(_shotCopy).Row(_shot, _shotOpen);
        var panels = new CardPanel("Side panel, drawing tools, webcam window").Row(_panelsInShot).Row(_panelsInVideo).Row(_panelsText);
        _pages[3].Add(kinds).Add(shot, panels);

        _videosCard.Row(_noVideos).Row(_history).Row(_openFolder, _editOther);
        _videosCard.Show(_history, false);
        _pages[4].Add(_videosCard);

        var pc = new CardPanel("This PC").Row(_encoderLabel).Row(Plain("The check measures what this PC can record without a stop and sets everything for it.")).Row(_checkPcToo, _report);
        var colours = new CardPanel("Look").Row(_dark).Row(Plain("The side panel and the video editor are always dark."));
        var folder = new CardPanel("Videos are saved in").Row(Named("", _outputFolder), Named("", _browse, 0));
        var keys = new CardPanel("Shortcuts").Row(Plain("Hold Ctrl + Shift and press:\n\nR   start recording\nP   pause and go on\nS   stop and save\nZ   zoom in and out\nD   draw on the screen\nX   screenshot"));
        var about = new CardPanel("ApnaRecorder " + Version).Row(Plain("Free and open-source. No ads, no tracking, no licence key. Everything stays on this PC."));
        _pages[5].Add(pc, colours).Add(folder).Add(keys, about);

        // ---- menu
        var icons = new[] { "rec", "mic", "cam", "shot", "videos", "settings" };
        var names = new[] { "Record", "Sound", "Webcam", "Screenshot", "My videos", "Settings" };
        for (int i = 0; i < names.Length; i++)
        {
            int page = i;
            var b = new FlatButton { Text = names[i], Icon = icons[i], Look = ButtonLook.Nav };
            b.Click += (_, _) => OpenPage(page);
            _tips.SetToolTip(b, names[i]);
            _menu.Add(b);
            _side.Controls.Add(b);
        }
        _side.Controls.Add(_editVideo);
        _editVideo.Font = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        _tips.SetToolTip(_editVideo, "Opens the video editor in its own window");
        _side.Paint += PaintLogo;
        _side.Resize += (_, _) => _side.Invalidate();

        // ---- bar at the bottom
        _start.Font = _stop.Font = new Font("Segoe UI", 11.5f, FontStyle.Bold);
        _timer.Font = _big;
        _summary.Font = _status.Font = _small;
        _bottom.Controls.AddRange(new Control[] { _timer, _status, _summary, _pause, _zoom, _start, _stop });
        _bottom.Paint += (_, e) => { using var pen = new Pen(Ui.Edge); e.Graphics.DrawLine(pen, 0, 0, _bottom.Width, 0); };
        _stop.Visible = false;
        // One place for both: Stop is there as soon as there is something to stop.
        _stop.EnabledChanged += (_, _) => { _stop.Visible = _stop.Enabled; _start.Visible = !_stop.Enabled; };
        _status.TextChanged += (_, _) => _tips.SetToolTip(_status, _status.Text);

        _content.Controls.AddRange(_pages);
        Controls.Add(_content);
        Controls.Add(_bottom);
        Controls.Add(_side);
        Controls.Add(_saving);
        _saving.PlayClicked += () => { try { Process.Start(new ProcessStartInfo(_saving.File) { UseShellExecute = true }); } catch (Exception ex) { _status.Text = "The video cannot be played: " + ex.Message; } };
        _saving.EditClicked += () => OpenEditor(new[] { _saving.File });

        _levelTimer.Tick += (_, _) => ShowLevels();
        _levelTimer.Start();

        _tips.SetToolTip(_highlight, "A ring around the pointer at every click: left red, right blue");
        _tips.SetToolTip(_zoomFactor, "Ctrl+Shift+Z or the panel zooms in on the mouse while recording");
        _tips.SetToolTip(_report, "What happened in the last recording, in plain words. Useful when something went wrong.");

        foreach (var box in new ComboBox[] { _sourceKind, _monitor, _window, _quality, _fps, _resolution, _webcamDevice }) box.SelectedIndexChanged += (_, _) => ShowSummary();
        foreach (var box in new CheckBox[] { _micOn, _systemOn, _webcamOn }) box.CheckedChanged += (_, _) => ShowSummary();
        _webcamSize.SelectedIndexChanged += (_, _) => ShowSketch();
        OpenPage(0);
    }

    private void OpenPage(int page)
    {
        if (!_busy) _saving.Visible = false;
        for (int i = 0; i < _pages.Length; i++) _menu[i].Chosen = i == page;
        _pages[page].Visible = true;
        for (int i = 0; i < _pages.Length; i++) if (i != page) _pages[i].Visible = false;
        if (page == 4) RefreshHistory();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_menu.Count > 0 && WindowState != FormWindowState.Minimized) Arrange();
        base.OnLayout(e);
    }

    /// <summary>Menu and bar for the present size: with little room only icons are left.</summary>
    private void Arrange()
    {
        bool narrow = ClientSize.Width < this.Dpi(880);
        int width = this.Dpi(narrow ? 64 : 220), edge = this.Dpi(narrow ? 8 : 12);
        if (_side.Width != width) _side.Width = width;
        int y = this.Dpi(84), high = this.Dpi(44);
        // A low window: the buttons get closer before one of them is lost.
        high = Math.Clamp((ClientSize.Height - y - this.Dpi(70)) / _menu.Count - this.Dpi(4), this.Dpi(30), high);
        foreach (var b in _menu)
        {
            b.Short = narrow;
            b.SetBounds(edge, y, width - 2 * edge, high);
            y += high + this.Dpi(4);
        }
        _editVideo.Short = narrow;
        _editVideo.SetBounds(edge, ClientSize.Height - this.Dpi(62), width - 2 * edge, this.Dpi(48));

        int bar = this.Dpi(84);
        if (_bottom.Height != bar) _bottom.Height = bar;
        int room = ClientSize.Width - width, right = room - this.Dpi(20), top = (bar - this.Dpi(48)) / 2;
        // As wide as the text needs, whatever the scaling; without enough room only the two small buttons lose theirs.
        int start = Math.Max(Math.Max(_start.Wanted(), _stop.Wanted()), this.Dpi(room < this.Dpi(700) ? 150 : 200));
        foreach (var b in new[] { _start, _stop }) b.SetBounds(right - start, top, start, this.Dpi(48));
        right -= start + this.Dpi(10);
        int pair = 0;
        foreach (var b in new[] { _zoom, _pause }) { b.Short = false; pair = Math.Max(pair, b.Wanted() + this.Dpi(10)); }
        bool icons = right - 2 * (pair + this.Dpi(10)) - _timer.PreferredWidth < this.Dpi(300);
        foreach (var b in new[] { _zoom, _pause })
        {
            b.Short = icons;
            int w = icons ? this.Dpi(48) : pair;
            b.SetBounds(right - w, top, w, this.Dpi(48));
            right -= w + this.Dpi(10);
        }
        _saving.SetBounds(width, 0, room, ClientSize.Height - (_busy ? 0 : bar)); // afterwards the next recording can begin at once
        _timer.Location = new Point(this.Dpi(20), (bar - _timer.Height) / 2);
        int x = _timer.Right + this.Dpi(16), text = Math.Max(0, right - x);
        _summary.SetBounds(x, this.Dpi(12), text, this.Dpi(20));
        _status.SetBounds(x, this.Dpi(33), text, this.Dpi(44));
    }

    private void PaintLogo(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        bool narrow = _side.Width < this.Dpi(100);
        int s = this.Dpi(28), x = narrow ? (_side.Width - s) / 2 : this.Dpi(18), y = this.Dpi(24);
        using (var ring = new Pen(Ui.Dot, this.Dpi(3))) g.DrawEllipse(ring, x + 2, y + 2, s - 4, s - 4);
        using (var dot = new SolidBrush(Ui.Dot)) g.FillEllipse(dot, x + s * 0.3f, y + s * 0.3f, s * 0.4f, s * 0.4f);
        if (narrow) return;
        using var bold = new Font("Segoe UI", 12.5f, FontStyle.Bold);
        int tx = x + s + this.Dpi(10);
        TextRenderer.DrawText(g, "ApnaRecorder", bold, new Point(tx, this.Dpi(15)), Color.White, TextFormatFlags.NoPadding);
        TextRenderer.DrawText(g, "Free, no ads", _small, new Point(tx, this.Dpi(40)), Ui.SideSoft, TextFormatFlags.NoPadding);
    }

    /// <summary>Gives every part its colour, at the start and when "Dark colours" is switched.</summary>
    private void UseColours()
    {
        BackColor = _content.BackColor = Ui.Back;
        _bottom.BackColor = Ui.Bar;
        _timer.ForeColor = _status.ForeColor = Ui.Ink;
        _summary.ForeColor = Ui.Soft;
        foreach (var page in _pages)
        {
            page.BackColor = Ui.Back;
            foreach (var card in page.Cards)
            {
                card.BackColor = card.Plain ? Ui.Back : Ui.Card;
                foreach (Control c in card.Controls)
                {
                    if (c is Label) (c.ForeColor, c.BackColor) = (c == _slowPc ? Ui.Dark ? Ui.Editor : Color.FromArgb(0x8F, 0x4A, 0x00) : Ui.Soft, card.BackColor);
                    else if (c is ComboBox or TextBox) (c.BackColor, c.ForeColor) = (Ui.Field, Ui.Ink);
                    else if (c is ListBox) { c.BackColor = Ui.Card; Ui.ScrollBars(c, Ui.Dark); }
                }
            }
        }
        if (IsHandleCreated) Ui.TitleBar(this, Ui.Dark);
        Invalidate(true);
    }

    // ---------------------------------------------------------------- level bars

    private readonly LevelBar _micLevel = new(), _pcLevel = new();
    private readonly Label _micHint = Plain("Speak: the bar has to move.");
    private readonly System.Windows.Forms.Timer _levelTimer = new() { Interval = 50 };
    private SoundLevels? _levels;
    private (string?, string?) _listensTo;
    private long _heardAt;

    /// <summary>The bars move as long as the page can be seen. While recording the recording itself knows the levels.</summary>
    private void ShowLevels()
    {
        bool seen = _pages[1].Visible && Visible && WindowState != FormWindowState.Minimized && !_saving.Visible;
        bool listen = seen && !_busy && !_starting && _engine == null;
        var mic = _micOn is { Checked: true, Enabled: true } ? _mics.ElementAtOrDefault(Math.Max(0, _micDevice.SelectedIndex - 1)) : null;
        var speaker = _systemOn is { Checked: true, Enabled: true } ? _speakers.ElementAtOrDefault(Math.Max(0, _systemDevice.SelectedIndex - 1)) : null;
        // "Default" is whatever Windows uses, so no name is given.
        if (mic != null && _micDevice.SelectedIndex <= 0) mic = new AudioDeviceInfo("", "");
        if (speaker != null && _systemDevice.SelectedIndex <= 0) speaker = new AudioDeviceInfo("", "");
        if (_levels != null && (!listen || _listensTo != (mic?.Id, speaker?.Id))) { _levels.Dispose(); _levels = null; }
        if (listen && _levels == null)
        {
            _levels = new SoundLevels(mic, speaker);
            _listensTo = (mic?.Id, speaker?.Id);
            _heardAt = Environment.TickCount64;
        }
        if (!seen) return;
        var engine = _engine;
        float voice = (engine?.MicLevel ?? _levels?.TakeMic() ?? 0) * _micVolume.Value / 100f, pc = (engine?.SystemLevel ?? _levels?.TakePc() ?? 0) * _systemVolume.Value / 100f;
        _micLevel.Show(voice);
        _pcLevel.Show(pc);
        long now = Environment.TickCount64;
        if (voice > 0.01) _heardAt = now;
        string hint = mic == null ? "The microphone is off." : _levels is { Problem.Length: > 0 } broken ? "The microphone does not answer: " + broken.Problem
            : now - _heardAt > 8000 ? "Nothing is heard. Is the microphone muted, or is it another one?" : voice >= 0.9 ? "Very loud. Pull the loudness down a little." : now - _heardAt < 1500 ? "Your voice arrives." : "Speak: the bar has to move.";
        if (hint == _micHint.Text) return;
        _micHint.Text = hint;
        _pages[1].Arrange();
    }

    private void ShowSketch()
    {
        _sketch.Medium = _webcamSize.SelectedIndex == 1;
        _sketch.Look = WebcamLook;
        _pages[2].Arrange();
    }

    /// <summary>One line beside the clock: what will be recorded.</summary>
    private void ShowSummary()
    {
        string what = _sourceKind.SelectedIndex switch { 0 => "Monitor " + (_monitor.SelectedIndex + 1), 1 => "All monitors", 2 => "Custom area", _ => _window.SelectedItem as string ?? "One window" };
        if (what.Length > 32) what = what[..30] + "...";
        string sound = (_micOn.Checked, _systemOn.Checked) switch { (true, true) => "Mic + PC sound", (true, false) => "Mic", (false, true) => "PC sound", _ => "No sound" };
        _summary.Text = $"{what}  ·  {_fps.SelectedItem} fps  ·  {sound}  ·  {(_webcamOn.Checked ? "Webcam on" : "Webcam off")}";
    }

    private void ShowPaused(bool paused) { _pause.Text = paused ? "Resume" : "Pause"; _pause.Icon = paused ? "play" : "pause"; }
    private void ShowZoomed(bool zoomed) { _zoom.Text = zoomed ? "Zoom out" : "Zoom in"; _zoom.Icon = zoomed ? "zoomout" : "zoomin"; }
}

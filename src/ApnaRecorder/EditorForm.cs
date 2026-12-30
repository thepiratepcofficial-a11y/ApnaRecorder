using System.Diagnostics;

namespace ApnaRecorder;

/// <summary>
/// Small built-in video editor. Left the picture, right the settings of what is selected, below the
/// tools and the time line. All work is done by FFmpeg on this PC.
/// </summary>
public sealed class EditorForm : Form
{
    private readonly string _ffmpeg, _encoder;
    private readonly string? _microphone;
    private readonly EditProject _project = new();
    private readonly EditorPreview _preview;
    private readonly PreviewScreen _screen = new() { Dock = DockStyle.Fill };
    private readonly TimelineView _timeline = new() { Dock = DockStyle.Bottom, Height = 170 };
    private readonly EditorPanel _panel;
    private readonly Label _time = new() { AutoSize = true, Font = new Font("Consolas", 11, FontStyle.Bold), ForeColor = EditorUi.Text, Margin = new Padding(6, 9, 8, 0) };
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = EditorUi.Dim, AutoEllipsis = true };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Right, Width = 220, Maximum = 1000, Visible = false };
    private readonly Button _cancel, _play, _split, _delete, _freeze, _remove, _keep, _undo, _redo, _voice;
    private readonly FlowLayoutPanel _tools, _adds;
    private readonly System.Windows.Forms.Timer _resized = new() { Interval = 150 };
    private CancellationTokenSource? _exporting;
    private EditState? _saved; // state of the last export, to warn before closing
    private AudioTrackRecorder? _voiceRecorder;
    private string _voiceFile = "";
    private double _voiceStart;
    private bool _voiceWaiting;

    /// <summary>The finished file, so the main window can refresh its list.</summary>
    public event Action<string>? Exported;

    public EditorForm(string ffmpeg, string encoder, IEnumerable<string> files, string? microphone = null)
    {
        _ffmpeg = ffmpeg;
        _encoder = encoder;
        _microphone = microphone;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = $"ApnaRecorder {MainForm.Version} - video editor";
        Font = new Font("Segoe UI", 9.5f);
        BackColor = EditorUi.Back;
        ForeColor = EditorUi.Text;
        ClientSize = new Size(1420, 820);
        MinimumSize = new Size(980, 560);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AllowDrop = true;

        FlowLayoutPanel Bar() => new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(6, 2, 6, 2), BackColor = EditorUi.Back };
        _tools = Bar();
        _adds = Bar();
        Button Tool(FlowLayoutPanel bar, string text, Action click, Color? back = null)
        {
            var b = EditorUi.Button(text, click, 0, back);
            bar.Controls.Add(b);
            return b;
        }
        _play = Tool(_tools, "▶ Play", TogglePlay, EditorUi.Accent);
        _play.Width = 92;
        _tools.Controls.Add(_time);
        _split = Tool(_tools, "✂ Split", Split);
        _delete = Tool(_tools, "🗑 Delete", Delete);
        _freeze = Tool(_tools, "❄ Freeze", () => _project.FreezeAt(_timeline.Position, 2));
        Tool(_tools, "[ From", () => MarkRange(start: true));
        Tool(_tools, "To ]", () => MarkRange(start: false));
        _remove = Tool(_tools, "Cut part", () => EditRange(_project.Remove));
        _keep = Tool(_tools, "Keep part", () => EditRange(_project.Keep));
        _undo = Tool(_tools, "↶ Undo", _project.Undo);
        _redo = Tool(_tools, "↷ Redo", _project.Redo);
        Tool(_tools, "−", () => _timeline.Zoom(0.6));
        Tool(_tools, "+", () => _timeline.Zoom(1.6));

        Tool(_adds, "+ Video", AddFiles);
        Tool(_adds, "T Text ▾", () => ShowMenu(_adds.Controls[1], TextPresets().Select(p => (p.Name, (Action)(() => AddItem(p.Item))))));
        Tool(_adds, "★ Sticker ▾", () => ShowMenu(_adds.Controls[2], Enum.GetValues<ShapeKind>().Select(s => (s.ToString(), (Action)(() => AddItem(new Overlay
        { Kind = OverlayKind.Shape, Shape = s, Width = s is ShapeKind.Highlight or ShapeKind.Box ? 0.3 : 0.14, Colour = s switch { ShapeKind.Check => Color.LimeGreen, ShapeKind.Highlight or ShapeKind.Star => Color.Gold, ShapeKind.Bubble => Color.White, _ => Color.Red } }))))));
        Tool(_adds, "🖼 Picture / logo", AddPicture);
        Tool(_adds, "▣ Video on top", AddVideoOnTop);
        Tool(_adds, "♫ Music", AddMusic);
        _voice = Tool(_adds, "🎙 Voiceover", ToggleVoice);
        Tool(_adds, "⚙ Shape and export", () => _timeline.Select(Pick.None), EditorUi.Go);

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(10, 3, 10, 3), BackColor = EditorUi.Side };
        _cancel = EditorUi.Button("Cancel", () => _exporting?.Cancel(), 80);
        _cancel.Dock = DockStyle.Right;
        _cancel.Visible = false;
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_progress);
        bottom.Controls.Add(_cancel);

        _panel = new EditorPanel(_project) { Dock = DockStyle.Right, Width = 326, ExportPage = MakeExportPage };
        _panel.DetachSound += index => { if (_project.DetachSound(index) is { } id) _timeline.Select(new Pick(PickKind.Sound, -1, id)); else _status.Text = "This clip has no sound."; };

        // The last one added is placed first: status line, time line, settings, then both tool rows.
        Controls.Add(_screen);
        Controls.Add(_adds);
        Controls.Add(_tools);
        Controls.Add(_panel);
        Controls.Add(_timeline);
        Controls.Add(bottom);
        ResumeLayout(false);
        PerformLayout();

        _preview = new EditorPreview(ffmpeg);
        _preview.FrameReady += (picture, time) =>
        {
            _screen.Show(picture, _preview.IsPlaying ? time : _timeline.Position);
            if (!_preview.IsPlaying) return;
            _timeline.SetPosition(time, follow: true);
            ShowTime();
        };
        _preview.Started += VoiceStarted;
        _preview.Stopped += () => { _play.Text = "▶ Play"; FinishVoice(); };
        _timeline.Moved += t => { _preview.Stop(); ShowFrame(); };
        _timeline.RangeChanged += UpdateButtons;
        _timeline.SelectionChanged += () => { _panel.ShowFor(_timeline.Selected); _screen.SetState(_project.State, _timeline.Selected.Id); UpdateButtons(); };
        _timeline.ClipTrimmed += (i, clip) => _project.SetClip(i, clip);
        _timeline.ClipMoved += (i, target) => { _project.MoveClipTo(i, target); _timeline.Select(new Pick(PickKind.Clip, target > i ? target - 1 : target)); };
        _timeline.ItemChanged += item => _project.Set(item);
        _timeline.Trimming += (state, t) => { _preview.Stop(); _preview.ShowFrame(state, Math.Max(0, t)); };
        _screen.ItemClicked += id => { if (id is { } known) _timeline.Select(new Pick(PickKind.Overlay, -1, known)); else if (_timeline.Selected.Kind == PickKind.Overlay) _timeline.Select(Pick.None); };
        _screen.ItemChanged += (item, done) => _project.Set(item, "mouse" + item.Id);
        _project.Changed += () => { _preview.Stop(); RefreshAll(); };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] dropped) await LoadFilesAsync(dropped); };
        // Every kind of resizing: border, maximize, snap, other monitor, other scaling. The picture is calculated again in the new size.
        _screen.Resize += (_, _) => { _resized.Stop(); _resized.Start(); };
        _resized.Tick += (_, _) =>
        {
            _resized.Stop();
            if (!SizeChangedNow()) return;
            if (_preview.IsPlaying) _preview.Play(_project.State, _timeline.Position); else ShowFrame();
            if (_preview.IsPlaying) _play.Text = "❚❚ Pause";
        };
        FormClosing += OnClosing;
        Load += (_, _) =>
        {
            var free = Screen.FromControl(this).WorkingArea; // small laptop screens
            if (Width > free.Width || Height > free.Height) WindowState = FormWindowState.Maximized;
        };
        Shown += async (_, _) => await LoadFilesAsync(files.ToArray());
        _panel.ShowFor(Pick.None);
        RefreshAll();
        _status.Text = "Open or drop a video to begin.";
    }

    public static string Time(double seconds, bool tenths = true)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        string text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        return tenths ? text + "." + t.Milliseconds / 100 : text;
    }

    private static void ShowMenu(Control below, IEnumerable<(string Text, Action Click)> items)
    {
        var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 10) };
        foreach (var (text, click) in items) menu.Items.Add(text, null, (_, _) => click());
        menu.Closed += (_, _) => menu.BeginInvoke(menu.Dispose);
        menu.Show(below, new Point(0, below.Height));
    }

    // -------------------------------------------------------------- adding

    private const string VideoTypes = "Videos|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.m4v;*.ts;*.flv|All files|*.*";

    private string[] Ask(string title, string filter, bool several)
    {
        using var dialog = new OpenFileDialog { Multiselect = several, Title = title, Filter = filter };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : Array.Empty<string>();
    }

    private async void AddFiles() => await LoadFilesAsync(Ask("Add videos", VideoTypes, several: true));

    private async Task LoadFilesAsync(string[] files)
    {
        foreach (var file in files)
        {
            try
            {
                _status.Text = "Opening " + Path.GetFileName(file) + "...";
                var media = await MediaInfo.ReadAsync(_ffmpeg, file);
                bool first = _project.Clips.Count == 0 && !_project.CanUndo;
                _project.Add(media);
                if (first) _saved = _project.State; // nothing edited yet
                _status.Text = $"Drag on the time scale to select a part. Drag the ends of a clip to shorten it. Preview {_preview.PictureSize.Width}x{_preview.PictureSize.Height}, {Math.Min(EditorPreview.MaxFps, _project.State.Fps)} fps.";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
    }

    private void AddItem(Overlay item)
    {
        if (_project.Clips.Count == 0) { _status.Text = "Add a video first."; return; }
        double start = Math.Min(_timeline.Position, Math.Max(0, _project.Length - 0.5));
        item = item with { Id = Guid.NewGuid(), Start = start, Length = Math.Min(item.Length, Math.Max(0.5, _project.Length - start)) };
        _project.Set(item);
        _timeline.Select(new Pick(PickKind.Overlay, -1, item.Id));
    }

    private static IEnumerable<(string Name, Overlay Item)> TextPresets()
    {
        var text = new Overlay { Kind = OverlayKind.Text, Width = 0.9, FadeIn = 0.3, FadeOut = 0.3 };
        yield return ("Title", text with { Text = "Your title", Size = 0.13, Outline = true });
        yield return ("Caption (bottom)", text with { Text = "Your caption", Size = 0.06, Y = 0.88, Outline = true, FadeIn = 0, FadeOut = 0 });
        yield return ("Lower third (name)", text with { Text = "Your name\nWhat you do", Size = 0.05, X = 0.2, Y = 0.8, Width = 0.5, Align = StringAlignment.Near, Box = Color.FromArgb(200, 20, 90, 170), Motion = TextMotion.SlideIn, FadeIn = 0 });
        yield return ("Label in a box", text with { Text = "Click here", Size = 0.06, Colour = Color.Black, Box = Color.FromArgb(230, 255, 205, 50), Width = 0.6 });
        yield return ("Credits", text with { Text = "Thank you for watching\n\nMade with\nApnaRecorder", Size = 0.07, Motion = TextMotion.Credits, Length = 8, FadeIn = 0, FadeOut = 0 });
    }

    private void AddPicture()
    {
        if (Ask("Add a picture or logo", "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff", false).FirstOrDefault() is not { } file) return;
        try { using var test = Image.FromFile(file); }
        catch { _status.Text = "This picture could not be opened."; return; }
        AddItem(new Overlay { Kind = OverlayKind.Image, File = file, Width = 0.18, X = 0.88, Y = 0.12, Length = 36000 });
    }

    private async void AddVideoOnTop()
    {
        if (_project.Clips.Count == 0) { _status.Text = "Add a video first."; return; }
        if (Ask("Video on top (picture in picture)", VideoTypes, false).FirstOrDefault() is not { } file) return;
        try
        {
            var media = await MediaInfo.ReadAsync(_ffmpeg, file);
            AddItem(new Overlay { Kind = OverlayKind.Video, Media = media, Width = 0.3, X = 0.82, Y = 0.8, Length = media.Duration });
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async void AddMusic()
    {
        if (_project.Clips.Count == 0) { _status.Text = "Add a video first."; return; }
        if (Ask("Background music", "Sound|*.mp3;*.m4a;*.wav;*.aac;*.ogg;*.opus;*.flac;*.wma;*.mp4|All files|*.*", false).FirstOrDefault() is not { } file) return;
        try
        {
            double length = await MediaInfo.ReadSoundLengthAsync(_ffmpeg, file);
            var music = new Sound { Kind = SoundKind.Music, File = file, FileLength = length, Length = _project.Length, Loop = length < _project.Length, Volume = 0.4, Duck = true, FadeOut = 2 };
            _project.Set(music);
            _timeline.Select(new Pick(PickKind.Sound, -1, music.Id));
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    // ----------------------------------------------------------- voiceover

    private void ToggleVoice()
    {
        if (_voiceRecorder != null || _voiceWaiting) { _preview.Stop(); return; }
        if (_project.Clips.Count == 0) { _status.Text = "Add a video first."; return; }
        if (_timeline.Position > _project.Length - 0.5) _timeline.SetPosition(0);
        _voiceWaiting = true;
        _voiceStart = _timeline.Position;
        _voice.Text = "■ Stop";
        _voice.BackColor = Color.FromArgb(190, 32, 32);
        _status.Text = "Get ready...";
        _preview.Play(_project.State, _voiceStart, sound: false); // silent, or the microphone would record the video too
        _play.Text = "❚❚ Pause";
    }

    private void VoiceStarted()
    {
        if (!_voiceWaiting) return;
        _voiceWaiting = false;
        try
        {
            _voiceFile = Path.Combine(Path.GetDirectoryName(_project.Clips[0].Media.File)!, $"Voiceover {DateTime.Now:yyyy-MM-dd HH-mm-ss}.wav");
            _voiceRecorder = AudioTrackRecorder.StartMicrophone(_microphone, _voiceFile);
            _status.Text = "Recording your voice. The video plays without sound. Press Stop when you are done.";
        }
        catch (Exception ex)
        {
            _status.Text = "The microphone could not be used: " + ex.Message;
            _voiceRecorder = null;
            _preview.Stop();
        }
    }

    private void FinishVoice()
    {
        _voiceWaiting = false;
        _voice.Text = "🎙 Voiceover";
        _voice.BackColor = EditorUi.Field;
        if (_voiceRecorder is not { } recorder) return;
        _voiceRecorder = null;
        double seconds = (DateTime.UtcNow - recorder.StartedAtUtc).TotalSeconds;
        recorder.Stop(TimeSpan.FromSeconds(seconds));
        recorder.Dispose();
        if (seconds < 0.3 || IsDisposed) return;
        var voice = new Sound { Kind = SoundKind.Voice, File = _voiceFile, FileLength = seconds, Start = _voiceStart, Length = seconds };
        _project.Set(voice);
        _timeline.Select(new Pick(PickKind.Sound, -1, voice.Id));
        _status.Text = "Voice added. File: " + _voiceFile;
    }

    // ------------------------------------------------------------- editing

    private void Split()
    {
        var pick = _timeline.Selected;
        bool done = pick.Kind is PickKind.Overlay or PickKind.Sound ? _project.SplitItem(pick.Id, _timeline.Position) : _project.SplitAt(_timeline.Position);
        if (!done) _status.Text = "Put the red line inside the clip first, then press Split.";
        else if (pick.Kind is PickKind.None or PickKind.Clip && _project.State.Locate(_timeline.Position) is { } at)
        {
            _timeline.Select(new Pick(PickKind.Clip, at.Index));
            _status.Text = "Split. Select a part and press Delete, or drag it to another place.";
        }
    }

    private void Delete()
    {
        var pick = _timeline.Selected;
        if (pick.Kind == PickKind.Clip) _project.RemoveClip(pick.Index);
        else if (pick.Kind != PickKind.None) _project.RemoveItem(pick.Id);
        else if (_timeline.Range != null) EditRange(_project.Remove);
    }

    private void MarkRange(bool start)
    {
        double now = _timeline.Position;
        var old = _timeline.Range;
        _timeline.SetRange(start
            ? (now, old is { } a && a.To > now ? a.To : _project.Length)
            : (old is { } b && b.From < now ? b.From : 0, now));
    }

    private void EditRange(Action<double, double> edit)
    {
        if (_timeline.Range is not { } r) return;
        bool keep = edit == _project.Keep;
        _timeline.SetRange(null);
        edit(r.From, r.To);
        _timeline.SetPosition(keep ? 0 : Math.Min(r.From, _project.Length));
        ShowFrame();
    }

    private void TogglePlay()
    {
        if (_preview.IsPlaying) { _preview.Stop(); return; }
        if (_project.Clips.Count == 0) return;
        SizeChangedNow();
        double from = _timeline.Position >= _project.Length - 0.1 ? 0 : _timeline.Position;
        _preview.Play(_project.State, from);
        _play.Text = "❚❚ Pause";
    }

    private void RefreshAll()
    {
        _timeline.Load(_project.State);
        // The time line grows with its lanes, but never over the picture.
        int height = Math.Clamp(_timeline.WantedHeight, 110 * DeviceDpi / 96, Math.Max(120, ClientSize.Height * 2 / 5));
        if (_timeline.Height != height) _timeline.Height = height;
        _screen.SetState(_project.State, _timeline.Selected.Id);
        _panel.ShowFor(_timeline.Selected);
        SizeChangedNow();
        ShowFrame();
        UpdateButtons();
    }

    /// <summary>Real screen pixels of the picture; true when they changed.</summary>
    private bool SizeChangedNow()
    {
        var size = _screen.Canvas.Size;
        bool changed = size != _preview.PictureSize;
        _preview.PictureSize = size;
        return changed;
    }

    private void ShowFrame()
    {
        _screen.SetTime(_timeline.Position);
        if (!_preview.IsPlaying) _preview.ShowFrame(_project.State, _timeline.Position);
        ShowTime();
    }

    private void ShowTime() => _time.Text = $"{Time(_timeline.Position)} / {Time(_project.Length)}";

    private void UpdateButtons()
    {
        bool idle = _exporting == null, any = _project.Clips.Count > 0;
        _tools.Enabled = _adds.Enabled = _panel.Enabled = _timeline.Enabled = _screen.Enabled = idle;
        _split.Enabled = _freeze.Enabled = _play.Enabled = any;
        _delete.Enabled = _timeline.Selected.Kind != PickKind.None || _timeline.Range != null;
        _remove.Enabled = _keep.Enabled = _timeline.Range != null;
        _undo.Enabled = _project.CanUndo;
        _redo.Enabled = _project.CanRedo;
        _cancel.Visible = _progress.Visible = !idle;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_exporting != null || ActiveControl is TextBox or ComboBox || FocusedTextBox(this)) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Space: TogglePlay(); return true;
            case Keys.S: Split(); return true;
            case Keys.I: MarkRange(start: true); return true;
            case Keys.O: MarkRange(start: false); return true;
            case Keys.Delete: Delete(); return true;
            case Keys.Control | Keys.Z: _project.Undo(); return true;
            case Keys.Control | Keys.Y: _project.Redo(); return true;
            case Keys.Left: Step(-1); return true;
            case Keys.Right: Step(1); return true;
            case Keys.Home: _timeline.SetPosition(0, true); _preview.Stop(); ShowFrame(); return true;
            case Keys.End: _timeline.SetPosition(_project.Length, true); _preview.Stop(); ShowFrame(); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private static bool FocusedTextBox(Control parent) => parent.Controls.Cast<Control>().Any(c => c.ContainsFocus && (c is TextBox or ComboBox || FocusedTextBox(c)));

    private void Step(int frames)
    {
        _preview.Stop();
        _timeline.SetPosition(_timeline.Position + frames / (double)_project.State.Fps, true);
        ShowFrame();
    }

    // -------------------------------------------------------------- export

    private int _format, _size, _fps, _quality = 1, _rate;
    private static readonly string[] Formats = { "mp4", "mov", "gif", "m4a", "mp3", "wav" };
    private static readonly int[] Sizes = { 0, 2160, 1440, 1080, 720, 480 }, Rates = { 0, 24, 25, 30, 60 }, Megabits = { 0, 2, 4, 8, 12, 20, 40 };

    private ExportOptions Options => new(Formats[_format], Sizes[_size], Rates[_fps],
        _quality switch { 0 => QualityPreset.High, 2 => QualityPreset.SmallFile, _ => QualityPreset.Balanced }, Megabits[_rate] * 1000, _encoder);

    private Control MakeExportPage()
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        var info = new Label { AutoSize = false, Width = 286, Height = 62, ForeColor = EditorUi.Dim, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(3, 8, 3, 3) };
        bool undoing = false;
        void Update()
        {
            if (_project.Clips.Count == 0) { info.Text = ""; return; }
            var o = Options;
            var canvas = _project.State.Canvas(o.ShortSide);
            double mb = EditExport.ExpectedMegabytes(_project.State, o);
            info.Text = o.IsSound ? $"About {mb:0.0} MB" : o.Format == "gif" ? "A GIF is made small (480 pixels, 12 fps) and has no sound."
                : $"{canvas.Width} x {canvas.Height}, {(o.Fps > 0 ? o.Fps : _project.State.Fps)} fps, up to about {mb:0} MB.\nUnchanged parts are copied: fast and without quality loss.";
        }
        void Heading(string text) => page.Controls.Add(new Label { Text = text, Width = 286, Height = 26, Font = new Font("Segoe UI", 10, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(3, 6, 3, 2) });
        ComboBox Choice(string label, string[] items, int now, Action<int> set)
        {
            var row = new Panel { Width = 286, Height = 32, Margin = new Padding(3) };
            row.Controls.Add(new Label { Text = label, Location = new Point(2, 6), AutoSize = true, Font = new Font("Segoe UI", 9) });
            var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(78, 3), Width = 204, Font = new Font("Segoe UI", 9) };
            box.Items.AddRange(items.Cast<object>().ToArray());
            box.SelectedIndex = now;
            box.SelectedIndexChanged += (_, _) => { if (!undoing) set(box.SelectedIndex); Update(); };
            row.Controls.Add(box);
            page.Controls.Add(row);
            return box;
        }
        Heading("Shape of the video");
        var shape = Choice("Shape", new[] { "Like the first video", "16:9  YouTube", "9:16  Reels, Shorts, TikTok", "1:1  Square", "4:5  Instagram, Facebook" }, (int)_project.State.Shape,
            i => _project.Apply(_project.State with { Shape = (CanvasShape)i }));
        var fill = Choice("Fill", new[] { "Black bars", "Fill, cut the sides off", "Blurred video behind" }, (int)_project.State.Fill, i => _project.Apply(_project.State with { Fill = (CanvasFill)i }));
        Heading("Save");
        Choice("Format", new[] { "MP4 video (recommended)", "MOV video", "GIF, no sound", "Only sound: M4A", "Only sound: MP3", "Only sound: WAV" }, _format, i => _format = i);
        Choice("Size", new[] { "Like the video", "4K (2160p)", "1440p", "1080p Full HD", "720p HD", "480p" }, _size, i => _size = i);
        Choice("Pictures", new[] { "Like the video", "24 fps", "25 fps", "30 fps", "60 fps" }, _fps, i => _fps = i);
        Choice("Quality", new[] { "High", "Balanced (recommended)", "Small file" }, _quality, i => _quality = i);
        Choice("Bitrate", Megabits.Select(m => m == 0 ? "Automatic" : $"{m} Mbit/s").ToArray(), _rate, i => _rate = i);
        var save = EditorUi.Button("Save video...", async () => await ExportAsync(), 282, EditorUi.Go);
        save.Height = 40;
        save.Font = new Font("Segoe UI", 11, FontStyle.Bold);
        page.Controls.Add(save);
        page.Controls.Add(info);
        void Changed()
        {
            if (page.IsDisposed) { _project.Changed -= Changed; return; }
            undoing = true; // the state may come from Undo: only show it
            (shape.SelectedIndex, fill.SelectedIndex) = ((int)_project.State.Shape, (int)_project.State.Fill);
            undoing = false;
            Update();
        }
        _project.Changed += Changed;
        Update();
        return page;
    }

    private string? AskFileName(string extension)
    {
        var source = _project.Clips[0].Media.File;
        using var dialog = new SaveFileDialog
        {
            Filter = $"{extension.ToUpperInvariant()}|*.{extension}", DefaultExt = extension, OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(source),
            FileName = Path.GetFileNameWithoutExtension(source) + " (edited)." + extension
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        var used = _project.Clips.Select(c => c.Media.File).Concat(_project.State.Overlays.Select(o => o.Media?.File ?? o.File)).Concat(_project.State.Sounds.Select(s => s.File));
        if (used.Any(f => string.Equals(f, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Please choose another name. The original file is kept unchanged.", "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        return dialog.FileName;
    }

    private async Task ExportAsync()
    {
        if (_project.Clips.Count == 0 || _exporting != null) return;
        var options = Options;
        if (options.IsSound && !EditorGraph.HasSound(_project.State)) { _status.Text = "This video has no sound."; return; }
        if (AskFileName(options.Format) is { } target) await SaveAsync(target, options);
    }

    /// <summary>Writes to a temporary name first, so a cancelled or failed export never leaves a broken video.</summary>
    public async Task SaveAsync(string target, ExportOptions options)
    {
        _preview.Stop();
        var state = _project.State;
        var cancel = _exporting = new CancellationTokenSource();
        string temp = target + ".saving", folder = target + ".parts";
        var watch = Stopwatch.StartNew();
        double shown = 0;
        _progress.Value = 0;
        _status.Text = "Saving " + Path.GetFileName(target) + "...";
        UpdateButtons();
        try
        {
            var export = new EditExport(_ffmpeg, state, options, folder, part =>
            {
                try { BeginInvoke(() => { if (part <= shown || _exporting != cancel) return; shown = part; _progress.Value = (int)(part * 1000); }); }
                catch (InvalidOperationException) { /* window closed */ }
            }, cancel.Token);
            await Task.Run(() => export.RunAsync(temp));
            File.Move(temp, target, overwrite: true);
            _saved = state;
            _status.Text = $"Saved in {watch.Elapsed.TotalSeconds:0.0} s{(export.Copied > 0.01 ? $" ({export.Copied * 100:0} % copied without quality loss)" : "")}: {target}";
            Exported?.Invoke(target);
        }
        catch (OperationCanceledException) { _status.Text = "Cancelled. Nothing was saved."; }
        catch (Exception ex)
        {
            _status.Text = "Saving failed.";
            if (!IsDisposed)
                MessageBox.Show(this, "The video could not be saved.\n\n" + (ex.Message.Length > 1200 ? ex.Message[^1200..] : ex.Message),
                    "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally
        {
            try { File.Delete(temp); if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { /* temp files */ }
            _exporting = null;
            if (!IsDisposed) UpdateButtons();
        }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exporting != null || _project.Clips.Count > 0 && _project.State != _saved && e.CloseReason == CloseReason.UserClosing)
        {
            string question = _exporting != null ? "The video is still being saved. Stop and close?" : "The changes are not saved as a video yet. Close anyway?";
            if (MessageBox.Show(this, question, "ApnaRecorder", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
        }
        _exporting?.Cancel();
        _voiceRecorder?.Dispose();
        _voiceRecorder = null;
        _preview.Dispose();
        _resized.Dispose();
    }
}

using System.Diagnostics;

namespace ApnaRecorder;

/// <summary>
/// Small built-in video editor. Left the library with everything that can be added, in the middle the picture,
/// right the settings of what is selected, below the tools and the time line. All work is done by FFmpeg on this PC.
/// </summary>
public sealed class EditorForm : Form
{
    private readonly string _ffmpeg, _encoder;
    private readonly string? _microphone;
    private readonly EditProject _project = new();
    private readonly EditorPreview _preview;
    private readonly PreviewScreen _screen = new() { Dock = DockStyle.Fill };
    private readonly ScrubBar _scrub = new() { Dock = DockStyle.Bottom, Height = 46 };
    private readonly TimelineView _timeline = new() { Dock = DockStyle.Bottom, Height = 190 };
    private readonly EditorPanel _panel;
    private readonly Label _status = new() { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, ForeColor = EditorUi.Dim, AutoEllipsis = true };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Right, Width = 220, Maximum = 1000, Visible = false };
    private readonly SavePanel _overlay = new(inEditor: true) { Dock = DockStyle.None };
    private readonly Label _saving = new() { Dock = DockStyle.Right, Width = 190, TextAlign = ContentAlignment.MiddleRight, ForeColor = EditorUi.Text, Visible = false, Padding = new Padding(0, 0, 8, 0) };
    private readonly FlatButton _cancel, _split, _delete, _freeze, _remove, _keep, _undo, _redo, _voice, _group, _ungroup;
    private readonly ToolRow _tools = new() { Dock = DockStyle.Bottom, Height = 46, BackColor = EditorUi.Side };
    private readonly TopBar _top = new() { Dock = DockStyle.Top, Height = 48, BackColor = EditorUi.Side };
    private readonly LibraryPanel _library;
    private readonly ValueSlider _zoom;
    private readonly ToolTip _tips = new() { AutoPopDelay = 12000 };
    private readonly System.Windows.Forms.Timer _resized = new() { Interval = 150 };
    private CancellationTokenSource? _exporting;
    private EditState? _saved; // state of the last export, to warn before closing
    private AudioTrackRecorder? _voiceRecorder;
    private string _voiceFile = "";
    private double _voiceStart;
    private bool _voiceWaiting, _resumeAfterScrub;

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
        MinimumSize = new Size(860, 560);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AllowDrop = true;

        FlatButton Tool(string text, string icon, string tip, Action click, bool right = false)
        {
            var b = new FlatButton { Text = text, Icon = icon, Look = ButtonLook.DarkPlain, Font = new Font("Segoe UI", 9) };
            b.Click += (_, _) => click();
            _tips.SetToolTip(b, tip);
            _tools.Add(b, right);
            return b;
        }
        _voice = Tool("Stop voice", "stop", "End the voice recording", ToggleVoice);
        _voice.Fill = Ui.Record;
        _tools.Show(_voice, false);
        _split = Tool("Split", "edit", "Cut at the red line (S)", Split);
        _delete = Tool("Delete", "trash", "Delete what is selected (Del)", Delete);
        _freeze = Tool("Freeze picture", "freeze", "Let the picture stand still for 2 seconds at the red line", () => _project.FreezeAt(_timeline.Position, 2));
        Tool("From here", "from", "The selected part begins at the red line (I). Or drag in the strip at the top of the time line.", () => MarkRange(start: true));
        Tool("To here", "to", "The selected part ends at the red line (O)", () => MarkRange(start: false));
        _remove = Tool("Cut out this part", "cutpart", "Remove the selected part: first mark it with \"From here\" and \"To here\", or drag in the strip at the top of the time line", () => EditRange(_project.Remove));
        _keep = Tool("Keep only this part", "keep", "Keep only the selected part", () => EditRange(_project.Keep));
        _group = Tool("Group", "group", "Selected parts stay together (Ctrl+G). Select several: Ctrl + click, or draw a frame in the empty area of the time line.", GroupSelected);
        _ungroup = Tool("Ungroup", "ungroup", "Take the group apart (Ctrl+Shift+G)", UngroupSelected);
        _zoom = new ValueSlider("Time line size", 0, 1, 0, _ => "", v => _timeline.ZoomPart = v) { Width = 130, Height = 36, BackColor = EditorUi.Side, Font = new Font("Segoe UI", 8) };
        _tips.SetToolTip(_zoom, "Zoom of the time line. Also: Ctrl + mouse wheel.");
        _tools.Add(_zoom, right: true);
        Tool("Show all", "fit", "Show the whole video in the time line", _timeline.Fit, right: true);

        FlatButton Top(string text, string icon, string tip, Action click, ButtonLook look = ButtonLook.DarkPlain)
        {
            var b = new FlatButton { Text = text, Icon = icon, Look = look, Font = new Font("Segoe UI", 9.5f, look == ButtonLook.DarkGo ? FontStyle.Bold : FontStyle.Regular) };
            b.Click += (_, _) => click();
            _tips.SetToolTip(b, tip);
            _top.Add(b);
            return b;
        }
        _undo = Top("Undo", "undo", "Ctrl+Z", _project.Undo);
        _redo = Top("Redo", "redo", "Ctrl+Y", _project.Redo);
        Top("Recorder", "rec", "Back to the recorder window. This editor stays open.", ShowRecorder, ButtonLook.Dark);
        Top("Save video", "export", "Shape (16:9, Reels 9:16), format, size, save", () => { _timeline.Select(Pick.None); _panel!.ShowFor(Pick.None, _timeline.SelectedIds); _panel.AutoScrollPosition = Point.Empty; }, ButtonLook.DarkGo);

        _library = new LibraryPanel(_tips) { Dock = DockStyle.Left, Width = 308 };
        _library.Used += item => Use(item, null, null);
        _library.Dragged += DragItem;
        _library.Cancelled += ClearHints;

        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 32, Padding = new Padding(12, 3, 10, 3), BackColor = EditorUi.Back };
        _cancel = EditorUi.Button("Cancel", CancelSaving, 80, icon: "");
        _cancel.Dock = DockStyle.Right;
        _cancel.Visible = false;
        bottom.Controls.Add(_status);
        bottom.Controls.Add(_saving);
        bottom.Controls.Add(_progress);
        bottom.Controls.Add(_cancel);

        _panel = new EditorPanel(_project) { Dock = DockStyle.Right, Width = 340, ExportPage = MakeExportPage };
        _panel.DetachSound += index => { if (_project.DetachSound(index) is { } id) _timeline.Select(new Pick(PickKind.Sound, -1, id)); else _status.Text = "This clip has no sound."; };

        _panel.ShowTransition += PlayTransition;
        _panel.ExtractSound += ExtractSound;
        _panel.ReplaceSound += ReplaceSound;
        // These buttons are part of the page that is built again afterwards.
        _panel.GroupWanted += () => BeginInvoke(GroupSelected);
        _panel.UngroupWanted += () => BeginInvoke(UngroupSelected);
        _panel.DeleteWanted += () => BeginInvoke(Delete);

        // The last one added is placed first: top bar, status line, time line, tools, then library and settings beside the picture.
        Controls.Add(_screen);
        Controls.Add(_scrub); // directly below the picture
        Controls.Add(_library);
        Controls.Add(_panel);
        Controls.Add(_tools);
        Controls.Add(_timeline);
        Controls.Add(bottom);
        Controls.Add(_top);
        Controls.Add(_overlay);
        _overlay.PlayClicked += () => { try { Process.Start(new ProcessStartInfo(_overlay.File) { UseShellExecute = true }); } catch (Exception ex) { _status.Text = "The video cannot be played: " + ex.Message; } };
        ResumeLayout(false);
        PerformLayout();

        _preview = new EditorPreview(ffmpeg);
        _preview.FrameReady += (picture, time) =>
        {
            Diary.Doing = "painting the preview";
            _screen.Playing = _preview.IsPlaying;
            _screen.Show(picture, _preview.IsPlaying ? time : _timeline.Position);
            if (!_preview.IsPlaying) return;
            _timeline.SetPosition(time, follow: true);
            ShowTime();
            // Paint at once and together. Windows would paint only when nothing else is to do, and then the red line sticks and jumps.
            _screen.Update();
            _scrub.Update();
            _timeline.Update();
        };
        _scrub.PlayClicked += TogglePlay;
        _scrub.Moved += (time, done) =>
        {
            if (_preview.IsPlaying) { _resumeAfterScrub = true; _preview.Stop(); }
            _timeline.SetPosition(time, follow: true);
            ShowFrame();
            if (!done) return;
            if (_resumeAfterScrub && time < _project.Length - 0.1) TogglePlay();
            _resumeAfterScrub = false;
        };
        _preview.Started += VoiceStarted;
        _preview.Stopped += () =>
        {
            _screen.Playing = false;
            ShowPlaying(false);
            FinishVoice();
            // The last picture of the playback may be one before the red line. Later, because often a new playback begins at once.
            if (IsHandleCreated && !IsDisposed) BeginInvoke(() => { if (!IsDisposed && !_preview.IsPlaying) ShowFrame(); });
        };
        _preview.Failed += text => _status.Text = text;
        _timeline.Moved += t => { _preview.Stop(); ShowFrame(); };
        _timeline.RangeChanged += UpdateButtons;
        _timeline.SelectionChanged += () => { ShowSelection(); UpdateButtons(); if (_timeline.Selected.Kind == PickKind.Join) _library.Open(LibraryPanel.TransitionPage); };
        _timeline.JoinClicked += i => { if (_project.Clips[i].Transition != Transition.None) PlayTransition(i); else _status.Text = "Choose a transition: on the left or on the right side."; };
        _timeline.Zoomed += () => _zoom.SetValue(_timeline.ZoomPart);
        _timeline.MenuWanted += TimelineMenu;
        _timeline.ClipTrimmed += (i, clip) => _project.SetClip(i, clip);
        _timeline.ClipsMoved += (ids, target) => _project.MoveMany(ids, target);
        _timeline.ItemsChanged += items => _project.SetMany(items);
        _timeline.Trimming += (state, t) => { _preview.Stop(); _preview.ShowFrame(state, Math.Max(0, t)); };
        _screen.ItemClicked += (id, alone) => { if (id is { } known) _timeline.Select(new Pick(PickKind.Overlay, -1, known), alone); else if (_timeline.Selected.Kind == PickKind.Overlay) _timeline.Select(Pick.None); };
        _screen.ItemsChanged += (items, done) => _project.SetMany(items, "mouse" + items.First().Id);
        _project.Changed += () => { _preview.Stop(); RefreshAll(); };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragOver += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) != true) return;
            var p = _timeline.PointToClient(new Point(e.X, e.Y));
            if (_timeline.ClientRectangle.Contains(p) && _project.Clips.Count > 0) _timeline.HintInsert(p.X); else _timeline.ClearHint();
        };
        DragLeave += (_, _) => ClearHints();
        DragDrop += (_, e) => { ClearHints(); if (e.Data?.GetData(DataFormats.FileDrop) is string[] dropped) DropFiles(dropped, new Point(e.X, e.Y)); };
        // Every kind of resizing: border, maximize, snap, other monitor, other scaling. The picture is calculated again in the new size.
        _screen.Resize += (_, _) => { _resized.Stop(); _resized.Start(); };
        _resized.Tick += (_, _) =>
        {
            _resized.Stop();
            if (!SizeChangedNow()) return;
            if (_preview.IsPlaying) _preview.Play(_project.State, _timeline.Position); else ShowFrame();
            if (_preview.IsPlaying) ShowPlaying(true);
        };
        FormClosing += OnClosing;
        void WaveReady() { try { BeginInvoke(_timeline.ShowWaves); } catch (InvalidOperationException) { /* closing */ } }
        Waveform.Ready += WaveReady;
        FormClosed += (_, _) => Waveform.Ready -= WaveReady;
        HandleCreated += (_, _) => Ui.TitleBar(this, dark: true);
        Load += (_, _) =>
        {
            var free = Screen.FromControl(this).WorkingArea; // small laptop screens
            if (Width > free.Width || Height > free.Height) WindowState = FormWindowState.Maximized;
        };
        Shown += async (_, _) => await LoadFilesAsync(files.ToArray());
        _panel.ShowFor(Pick.None, _timeline.SelectedIds);
        RefreshAll();
        _status.Text = "Open or drop a video to begin.";
    }

    public static string Time(double seconds, bool tenths = true)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        string text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        return tenths ? text + "." + t.Milliseconds / 100 : text;
    }

    private static void ShowMenu(Control owner, Point at, IEnumerable<(string Text, Action Click)> items)
    {
        var menu = new ContextMenuStrip { Font = new Font("Segoe UI", 10) };
        foreach (var (text, click) in items) menu.Items.Add(text, null, (_, _) => click());
        menu.Closed += (_, _) => menu.BeginInvoke(menu.Dispose);
        menu.Show(owner, at);
    }

    // -------------------------------------------------------------- adding

    private const string VideoTypes = "Videos|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.m4v;*.ts;*.flv|All files|*.*";

    private string[] Ask(string title, string filter, bool several)
    {
        using var dialog = new OpenFileDialog { Multiselect = several, Title = title, Filter = filter };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileNames : Array.Empty<string>();
    }

    private static readonly string[] PictureTypes = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff" }, SoundTypes = { ".mp3", ".m4a", ".wav", ".aac", ".ogg", ".opus", ".flac", ".wma" };
    private static bool Is(string file, string[] types) => types.Contains(Path.GetExtension(file).ToLowerInvariant());

    /// <summary>Puts videos between the clips. Null = at the end.</summary>
    private async Task LoadFilesAsync(string[] files, double? time = null)
    {
        var videos = new List<MediaInfo>();
        string? problem = null;
        foreach (var file in files)
        {
            _status.Text = "Opening " + Path.GetFileName(file) + "...";
            try { videos.Add(await MediaInfo.ReadAsync(_ffmpeg, file)); } catch (Exception ex) { problem = ex.Message; }
        }
        if (IsDisposed) return;
        if (videos.Count > 0)
        {
            bool first = _project.Clips.Count == 0 && !_project.CanUndo;
            int index = _project.InsertAt(time ?? _project.Length, videos);
            if (first) _saved = _project.State; // nothing edited yet
            else ShowClip(index);
        }
        _status.Text = problem ?? (videos.Count == 0 ? "" : $"Drag things from the left onto the picture or the time line. Preview {_preview.PictureSize.Width}x{_preview.PictureSize.Height}, {Math.Min(EditorPreview.MaxFps, _project.State.Fps)} fps.");
    }

    private void ShowClip(int index)
    {
        _timeline.Select(new Pick(PickKind.Clip, index));
        _timeline.SetPosition(_project.State.StartOf(index) + _project.State.OverlapAt(index), follow: true);
        ShowFrame();
    }

    /// <summary>Files from the Windows Explorer.</summary>
    private async void DropFiles(string[] files, Point screen)
    {
        var onLine = _timeline.PointToClient(screen);
        bool line = _timeline.ClientRectangle.Contains(onLine);
        double? time = line ? _timeline.TimeAt(onLine.X) : null;
        var place = _screen.PlaceAt(_screen.PointToClient(screen));
        var videos = files.Where(f => !Is(f, PictureTypes) && !Is(f, SoundTypes)).ToArray();
        if (_project.Clips.Count == 0) await LoadFilesAsync(videos);
        else if (videos.Length > 0 && line) await LoadFilesAsync(videos, _timeline.InsertPlace(onLine.X).Time);
        else if (videos.Length > 0) AskPlace(this, PointToClient(screen), videos, place);
        foreach (var file in files.Where(f => Is(f, PictureTypes))) AddPicture(file, time, place);
        foreach (var file in files.Where(f => Is(f, SoundTypes))) await AddMusicAsync(file, time);
    }

    /// <summary>Asks where videos belong. Without files they are chosen afterwards.</summary>
    private void AskPlace(Control owner, Point at, string[]? files, PointF? place = null)
    {
        async void Insert(double time) { double t = time; if ((files ?? Ask("Add videos", VideoTypes, several: true)) is { Length: > 0 } f) await LoadFilesAsync(f, t); }
        if (_project.Clips.Count == 0) { Insert(0); return; }
        double now = _timeline.Position;
        var menu = new List<(string, Action)>();
        if (now > 0.05 && now < _project.Length - 0.05) menu.Add(($"At the red line ({Time(now)})", () => Insert(now)));
        menu.Add(("At the beginning", () => Insert(0)));
        menu.Add(("At the end", () => Insert(_project.Length)));
        menu.Add(("Small, on top of the video", () => AddVideoOnTop(files?.FirstOrDefault(), null, place)));
        ShowMenu(owner, at, menu);
    }

    // ------------------------------------------------------------- library

    /// <summary>Uses something from the library. Without time it goes to the red line, without place to its usual place.</summary>
    private async void Use(LibraryItem item, double? time, PointF? place)
    {
        _timeline.Focus(); // otherwise Delete would still go to a text field
        if (_project.Clips.Count == 0 && item.Kind != LibraryKind.Video) { Tell("Add a video first."); return; }
        switch (item.Kind)
        {
            case LibraryKind.Video when time is { } t:
                if (Ask("Add videos", VideoTypes, several: true) is { Length: > 0 } files) await LoadFilesAsync(files, t);
                break;
            case LibraryKind.Video: AskPlace(this, PointToClient(MousePosition), null); break;
            case LibraryKind.VideoOnTop: AddVideoOnTop(null, time, place); break;
            case LibraryKind.Picture:
                if (Ask("Add a picture or logo", "Pictures|" + string.Join(";", PictureTypes.Select(t => "*" + t)), false).FirstOrDefault() is { } picture) AddPicture(picture, time, place);
                break;
            case LibraryKind.Music:
                if (Ask("Background music", SoundFilter, false).FirstOrDefault() is { } music) await AddMusicAsync(music, time);
                break;
            case LibraryKind.Voice:
                if (time is { } from) _timeline.SetPosition(from);
                ToggleVoice();
                break;
            case LibraryKind.Overlay: AddItem(item.Overlay!, time, place); break;
            case LibraryKind.Transition: UseTransition(item.Transition, time ?? (_timeline.Selected.Kind == PickKind.Join ? null : _timeline.Position)); break;
            case LibraryKind.Sound:
                if (AskSound("Audio file") is { } sound) await AddSoundAsync(sound, time ?? _timeline.Position);
                break;
            case LibraryKind.Template: await UseTemplateAsync(item.Template!, time, place); break;
        }
    }

    /// <summary>Text that cannot be overlooked: at the bottom, and for a moment above the time line.</summary>
    private void Tell(string text)
    {
        _status.Text = text;
        _tips.Show(text, _timeline, _timeline.Width / 3, 4, 5000);
    }

    /// <param name="time">Null = at the selected place between two clips.</param>
    private void UseTransition(Transition kind, double? time)
    {
        int index = _timeline.Selected.Index;
        _status.Text = "";
        if (time is { } t)
        {
            bool cuts = _project.Clips.Count == 1;
            index = _project.AddTransitionAt(t, kind);
            if (index == 0) { Tell("There is only one clip. Put the red line where the transition belongs (not at the very beginning or end), then click the transition again. Or add a second video."); return; }
            if (cuts) _status.Text = "The clip was cut here and got the transition. Undo takes both back.";
        }
        else _project.SetTransition(index, kind);
        _timeline.Select(new Pick(PickKind.Join, index));
        if (kind == Transition.None) return;
        PlayTransition(index);
        if (_project.State.OverlapAt(index) is > 0 and < 0.3)
            Tell("One of the two clips is very short, so there is hardly any time for the transition.");
    }

    /// <summary>Plays from shortly before to shortly after a transition.</summary>
    private void PlayTransition(int index)
    {
        if (index < 1 || index >= _project.Clips.Count) return;
        var state = _project.State;
        double from = Math.Max(0, state.StartOf(index) - 0.8), to = Math.Min(state.Length, state.StartOf(index) + state.OverlapAt(index) + 0.8);
        _preview.Stop();
        SizeChangedNow();
        _timeline.SetPosition(from, follow: true);
        _preview.Play(state, from, until: to);
        ShowPlaying(true);
    }

    private async Task UseTemplateAsync(EditorTemplates.Template template, double? time, PointF? place)
    {
        MediaInfo? video = null;
        if (template.NeedsVideo)
        {
            if (Ask("Second video", VideoTypes, false).FirstOrDefault() is not { } file) return;
            try { video = await MediaInfo.ReadAsync(_ffmpeg, file); } catch (Exception ex) { _status.Text = ex.Message; return; }
            if (IsDisposed || _project.Clips.Count == 0) return;
        }
        var (state, main) = EditorTemplates.Apply(template, _project.State, time ?? _timeline.Position, video, place);
        _project.Apply(state);
        _timeline.Select(new Pick(PickKind.Overlay, -1, main));
        ShowItem(state.Overlays.First(o => o.Id == main));
        _status.Text = "Added as a group. Click a part and change its text on the right. It moves together; \"Ungroup\" takes it apart.";
    }

    /// <summary>Moves the red line to where the new thing can be seen, if it is not there already.</summary>
    private void ShowItem(Item item)
    {
        double now = _timeline.Position;
        if (item is Overlay { Motion: TextMotion.Credits }) _timeline.SetPosition(item.Start + item.Length / 2, follow: true); // before that they are still below the picture
        else if (now < item.Start || now >= item.End - 0.05) _timeline.SetPosition(item.Start + Math.Min(0.6, item.Length / 2), follow: true);
        ShowFrame();
    }

    /// <summary>Something from the library is dragged over the window, or dropped.</summary>
    private void DragItem(LibraryItem item, Point screen, bool done)
    {
        var p = _timeline.PointToClient(screen);
        bool line = _timeline.ClientRectangle.Contains(p) && _project.Clips.Count > 0;
        var place = _project.Clips.Count > 0 ? _screen.PlaceAt(_screen.PointToClient(screen)) : null;
        if (!done)
        {
            Overlay? ghost = item.Kind switch
            {
                LibraryKind.Overlay => item.Overlay!,
                LibraryKind.Picture => new Overlay { Kind = OverlayKind.Image, Width = 0.18 },
                LibraryKind.VideoOnTop => new Overlay { Kind = OverlayKind.Video, Width = 0.3 },
                LibraryKind.Template when item.Template!.Free => new Overlay { Kind = OverlayKind.Video, Width = 0.4, Height = 0.2 },
                _ => null
            };
            if (place is { } at && ghost != null) _screen.SetGhost(ghost with { X = at.X, Y = at.Y }, item.Name); else _screen.SetGhost(null);
            if (!line) _timeline.ClearHint();
            else if (item.Kind == LibraryKind.Video) _timeline.HintInsert(p.X);
            else if (item.Kind == LibraryKind.Transition) _timeline.HintJoin(p.X);
            else _timeline.HintItem(p.X, item.Overlay?.Length ?? 4, item.Name);
            return;
        }
        ClearHints();
        _timeline.Focus();
        if (item.Kind == LibraryKind.Transition) { if (line) UseTransition(item.Transition, _timeline.TimeAt(p.X)); }
        else if (line) Use(item, item.Kind == LibraryKind.Video ? _timeline.InsertPlace(p.X).Time : _timeline.TimeAt(p.X), null);
        else if (place != null) Use(item, null, place);
    }

    private void ClearHints() { _screen.SetGhost(null); _timeline.ClearHint(); }

    private void AddItem(Overlay item, double? time = null, PointF? place = null)
    {
        if (_project.Clips.Count == 0) { Tell("Add a video first."); return; }
        double start = Math.Clamp(time ?? _timeline.Position, 0, Math.Max(0, _project.Length - 0.5));
        item = item with { Id = Guid.NewGuid(), Start = start, Length = Math.Min(item.Length, Math.Max(0.5, _project.Length - start)) };
        if (place is { } p) item = item with { X = p.X, Y = p.Y };
        _project.Set(item);
        _timeline.Select(new Pick(PickKind.Overlay, -1, item.Id));
        ShowItem(item);
    }

    private void AddPicture(string file, double? time, PointF? place)
    {
        try { using var test = Image.FromFile(file); }
        catch { _status.Text = "This picture could not be opened."; return; }
        AddItem(new Overlay { Kind = OverlayKind.Image, File = file, Width = 0.18, X = 0.88, Y = 0.12, Length = 36000 }, time, place);
    }

    private async void AddVideoOnTop(string? file, double? time, PointF? place)
    {
        if (_project.Clips.Count == 0) { Tell("Add a video first."); return; }
        file ??= Ask("Video on top (picture in picture)", VideoTypes, false).FirstOrDefault();
        if (file == null) return;
        try
        {
            var media = await MediaInfo.ReadAsync(_ffmpeg, file);
            AddItem(new Overlay { Kind = OverlayKind.Video, Media = media, Width = 0.3, X = 0.82, Y = 0.8, Length = media.Duration }, time, place);
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private static readonly string SoundFilter = "Sound or video|" + string.Join(";", SoundTypes.Select(t => "*" + t)) + ";*.mp4;*.mkv;*.mov;*.webm|All files|*.*";
    private string? AskSound(string title) => Ask(title, SoundFilter, false).FirstOrDefault();

    /// <summary>A sound file at this place. It moves along when something before it is cut.</summary>
    private async Task AddSoundAsync(string file, double time)
    {
        try
        {
            double length = await MediaInfo.ReadSoundLengthAsync(_ffmpeg, file), start = Math.Clamp(time, 0, Math.Max(0, _project.Length - 0.3));
            var sound = new Sound { Kind = SoundKind.Extra, File = file, FileLength = length, Start = start, Length = Math.Min(length, _project.Length - start) };
            _project.Set(sound);
            _timeline.Select(new Pick(PickKind.Sound, -1, sound.Id));
            _status.Text = "Audio added. Drag the green bar to move it. Volume and fades are on the right.";
        }
        catch (Exception ex) { Tell(ex.Message); }
    }

    /// <summary>The sound of the clip goes off, the chosen file comes in its place.</summary>
    private async void ReplaceSound(int index)
    {
        if (index < 0 || index >= _project.Clips.Count || AskSound("New audio for this clip") is not { } file) return;
        try
        {
            double length = await MediaInfo.ReadSoundLengthAsync(_ffmpeg, file);
            if (IsDisposed || index >= _project.Clips.Count) return;
            double clip = _project.Clips[index].Length;
            _timeline.Select(new Pick(PickKind.Sound, -1, _project.ReplaceSound(index, file, length)));
            _status.Text = "The sound of the clip is off, the new audio is the green bar below it."
                + (length < clip - 0.5 ? $" It is {clip - length:0.0} s shorter than the clip; the rest is silent." : "");
        }
        catch (Exception ex) { Tell(ex.Message); }
    }

    /// <summary>Saves the sound of one clip as a file. The edit does not change.</summary>
    private async void ExtractSound(int index)
    {
        if (index < 0 || index >= _project.Clips.Count) return;
        if (_exporting != null) { Tell(StillSaving); return; }
        var clip = _project.Clips[index];
        if (!clip.Media.HasAudio || clip.Freeze > 0) { Tell("This clip has no sound."); return; }
        using var dialog = new SaveFileDialog
        {
            Title = "Save the sound of this clip", Filter = "MP3|*.mp3|WAV (best quality, large)|*.wav|M4A|*.m4a", DefaultExt = "mp3", AddExtension = true, OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(clip.Media.File), FileName = Path.GetFileNameWithoutExtension(clip.Media.File) + " (sound)"
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        string format = Path.GetExtension(dialog.FileName).TrimStart('.').ToLowerInvariant();
        if (format is not ("mp3" or "wav" or "m4a")) format = new[] { "mp3", "wav", "m4a" }[Math.Clamp(dialog.FilterIndex - 1, 0, 2)];
        await SaveAsync(dialog.FileName, new ExportOptions(format, 0, 0, QualityPreset.Balanced, 0, _encoder), SoundOf(clip));
    }

    /// <summary>An edit with only this clip and its sound.</summary>
    public static EditState SoundOf(Clip clip) => new()
    { Clips = System.Collections.Immutable.ImmutableList<Clip>.Empty.Add(clip with { Muted = false, Volume = clip.Volume > 0 ? clip.Volume : 1, Transition = Transition.None }) };

    private async Task AddMusicAsync(string file, double? time)
    {
        if (_project.Clips.Count == 0) { Tell("Add a video first."); return; }
        try
        {
            double length = await MediaInfo.ReadSoundLengthAsync(_ffmpeg, file);
            double start = Math.Clamp(time ?? 0, 0, Math.Max(0, _project.Length - 0.5)), needed = _project.Length - start;
            var music = new Sound { Kind = SoundKind.Music, File = file, FileLength = length, Start = start, Length = needed, Loop = length < needed, Volume = 0.4, Duck = true, FadeOut = 2 };
            _project.Set(music);
            _timeline.Select(new Pick(PickKind.Sound, -1, music.Id));
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    // ----------------------------------------------------------- voiceover

    private void ToggleVoice()
    {
        if (_voiceRecorder != null || _voiceWaiting) { _preview.Stop(); return; }
        if (_project.Clips.Count == 0) { Tell("Add a video first."); return; }
        if (_timeline.Position > _project.Length - 0.5) _timeline.SetPosition(0);
        _voiceWaiting = true;
        _voiceStart = _timeline.Position;
        _tools.Show(_voice, true);
        _status.Text = "Get ready...";
        _preview.Play(_project.State, _voiceStart, sound: false); // silent, or the microphone would record the video too
        ShowPlaying(true);
    }

    private async void VoiceStarted()
    {
        if (!_voiceWaiting) return;
        _voiceWaiting = false;
        int number = ++_voiceNumber;
        var begun = DateTime.UtcNow;
        string file = Path.Combine(Path.GetDirectoryName(_project.Clips[0].Media.File)!, $"Voiceover {DateTime.Now:yyyy-MM-dd HH-mm-ss}.wav");
        try
        {
            // A Bluetooth microphone may need seconds; the window does not wait for it.
            var recorder = await Task.Run(() => AudioTrackRecorder.StartMicrophone(_microphone, file));
            if (number != _voiceNumber || IsDisposed || !_preview.IsPlaying) // stopped before it was ready
            {
                _ = Task.Run(() => { recorder.Dispose(); try { File.Delete(file); } catch { /* stays */ } });
                return;
            }
            _voiceFile = file;
            _voiceStart += Math.Max(0, (recorder.StartedAtUtc - begun).TotalSeconds); // the video went on meanwhile
            _voiceRecorder = recorder;
            _status.Text = "Recording your voice. The video plays without sound. Press \"Stop voice\" when you are done.";
        }
        catch (Exception ex)
        {
            if (number != _voiceNumber || IsDisposed) return;
            _status.Text = "The microphone could not be used: " + ex.Message;
            _voiceRecorder = null;
            _preview.Stop();
        }
    }

    private int _voiceNumber;

    private async void FinishVoice()
    {
        _voiceWaiting = false;
        _voiceNumber++;
        if (!IsDisposed) _tools.Show(_voice, false);
        if (_voiceRecorder is not { } recorder) return;
        _voiceRecorder = null;
        double seconds = (DateTime.UtcNow - recorder.StartedAtUtc).TotalSeconds, start = _voiceStart;
        string file = _voiceFile;
        await Task.Run(() => { recorder.Stop(TimeSpan.FromSeconds(seconds)); recorder.Dispose(); }); // ends the file
        if (seconds < 0.3 || IsDisposed || start >= _project.Length) return;
        var voice = new Sound { Kind = SoundKind.Voice, File = file, FileLength = seconds, Start = start, Length = seconds };
        _project.Set(voice);
        _timeline.Select(new Pick(PickKind.Sound, -1, voice.Id));
        _status.Text = "Voice added. File: " + file;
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
        if (pick.Kind == PickKind.Join) _project.SetTransition(pick.Index, Transition.None);
        else if (_timeline.SelectedIds.Count > 0) _project.RemoveMany(_timeline.SelectedIds.ToList());
        else if (_timeline.Range != null) EditRange(_project.Remove);
    }

    private void GroupSelected() { if (_group.Enabled) _project.SetGroup(_timeline.SelectedIds.ToList(), together: true); }
    private void UngroupSelected()
    {
        if (!_ungroup.Enabled) return;
        var pick = _timeline.Selected;
        _project.SetGroup(_timeline.SelectedIds.ToList(), together: false);
        _timeline.Select(pick);
    }

    private void TimelineMenu(Point at)
    {
        double now = _timeline.Position;
        var menu = new List<(string, Action)>
        {
            ("Insert video here...", async () => { if (Ask("Add videos", VideoTypes, several: true) is { Length: > 0 } files) await LoadFilesAsync(files, _timeline.InsertPlace(at.X).Time); }),
            ("Split here", Split)
        };
        if (_delete.Enabled) menu.Add(("Delete", Delete));
        if (_timeline.Selected is { Kind: PickKind.Clip, Index: var clip } && clip < _project.Clips.Count && _project.Clips[clip].Media.HasAudio)
        {
            menu.Add(("Extract audio (MP3, WAV, M4A)...", () => ExtractSound(clip)));
            menu.Add((_project.Clips[clip].Muted ? "Put audio back" : "Remove audio", () => _project.SetClip(clip, _project.Clips[clip] with { Muted = !_project.Clips[clip].Muted })));
            menu.Add(("Replace audio...", () => ReplaceSound(clip)));
        }
        if (_group.Enabled) menu.Add(("Group", GroupSelected));
        if (_ungroup.Enabled) menu.Add(("Ungroup", UngroupSelected));
        ShowMenu(_timeline, at, menu);
    }

    private void ShowSelection()
    {
        _library.MarkTransition(_timeline.Selected is { Kind: PickKind.Join, Index: var join } && join < _project.Clips.Count ? _project.Clips[join].Transition : null);
        _panel.ShowFor(_timeline.Selected, _timeline.SelectedIds);
        _screen.SetState(_project.State, _timeline.Selected.Id, _timeline.SelectedIds);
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

    /// <summary>A recording begins: it needs the whole PC.</summary>
    public void StopPlaying() => _preview.Stop();

    private void TogglePlay()
    {
        if (_preview.IsPlaying) { _preview.Stop(); return; }
        if (_project.Clips.Count == 0) return;
        SizeChangedNow();
        double from = _timeline.Position >= _project.Length - 0.1 ? 0 : _timeline.Position;
        _preview.Play(_project.State, from);
        ShowPlaying(true);
    }

    private void ShowPlaying(bool playing) => _scrub.SetPlaying(playing);

    private void ShowRecorder()
    {
        if (Application.OpenForms.OfType<MainForm>().FirstOrDefault() is not { } main) return;
        main.Show();
        if (main.WindowState == FormWindowState.Minimized) main.WindowState = FormWindowState.Normal;
        main.Activate();
    }

    /// <summary>A small window gives its room to the picture: library and settings get narrower.</summary>
    protected override void OnLayout(LayoutEventArgs e)
    {
        if (_panel != null && WindowState != FormWindowState.Minimized)
        {
            bool large = ClientSize.Width >= this.Dpi(1250), small = ClientSize.Width < this.Dpi(1000);
            int left = this.Dpi(large ? 308 : small ? 184 : 264), right = this.Dpi(large ? 340 : small ? 250 : 290);
            if (_library.Width != left) _library.Width = left;
            if (_panel.Width != right) _panel.Width = right;
        }
        base.OnLayout(e);
        if (_overlay != null && _top != null) _overlay.SetBounds(0, _top.Bottom, ClientSize.Width, Math.Max(10, _cancel.Parent!.Top - _top.Bottom)); // the line with Cancel stays free
    }

    private void RefreshAll()
    {
        Diary.Doing = "showing the changed edit";
        _timeline.Load(_project.State);
        _top.FileName = _project.Clips.Count == 0 ? "" : Path.GetFileNameWithoutExtension(_project.Clips[0].Media.File);
        Waveform.Want(_ffmpeg, _project.Clips.Where(c => c.Media.HasAudio).Select(c => c.Media.File).Concat(_project.State.Sounds.Select(x => x.File)));
        _scrub.SetVideo(_project.Length, Enumerable.Range(1, Math.Max(0, _project.Clips.Count - 1)).Select(_project.State.StartOf));
        // The time line grows with its lanes, but never over the picture.
        int height = Math.Clamp(_timeline.WantedHeight, this.Dpi(110), Math.Max(this.Dpi(110), ClientSize.Height * 36 / 100));
        if (_timeline.Height != height) _timeline.Height = height;
        ShowSelection();
        _zoom.SetValue(_timeline.ZoomPart);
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

    private void ShowTime() => _scrub.SetPosition(_timeline.Position);

    private void UpdateButtons()
    {
        bool any = _project.Clips.Count > 0;
        _split.Enabled = _freeze.Enabled = any;
        _delete.Enabled = _timeline.Selected.Kind != PickKind.None || _timeline.Range != null;
        var groups = EditProject.Members(_project.State).Where(m => _timeline.SelectedIds.Contains(m.Id)).Select(m => m.Group).ToList();
        _ungroup.Enabled = groups.Any(g => g != Guid.Empty);
        _group.Enabled = groups.Count > 1 && (groups.Contains(Guid.Empty) || groups.Distinct().Count() > 1);
        _remove.Enabled = _keep.Enabled = _timeline.Range != null;
        _undo.Enabled = _project.CanUndo;
        _redo.Enabled = _project.CanRedo;
        _cancel.Visible = _progress.Visible = _saving.Visible = _exporting != null;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape && (_library.CancelDrag() | _timeline.CancelDrag())) return true;
        if (ActiveControl is TextBox or ComboBox || FocusedTextBox(this)) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Space: TogglePlay(); return true;
            case Keys.S: Split(); return true;
            case Keys.I: MarkRange(start: true); return true;
            case Keys.O: MarkRange(start: false); return true;
            case Keys.Delete: Delete(); return true;
            case Keys.Control | Keys.Z: _project.Undo(); return true;
            case Keys.Control | Keys.Y: _project.Redo(); return true;
            case Keys.Control | Keys.A: _timeline.SelectAll(); return true;
            case Keys.Control | Keys.G: GroupSelected(); return true;
            case Keys.Control | Keys.Shift | Keys.G: UngroupSelected(); return true;
            case Keys.Control | Keys.Oemplus or Keys.Control | Keys.Add: _timeline.Zoom(1.5); return true;
            case Keys.Control | Keys.OemMinus or Keys.Control | Keys.Subtract: _timeline.Zoom(1 / 1.5); return true;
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

    private Control MakeExportPage(int width)
    {
        var page = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = Padding.Empty };
        var info = new Label { AutoSize = false, Width = width, Height = 84, ForeColor = EditorUi.Dim, Font = new Font("Segoe UI", 8.5f), Margin = new Padding(3, 8, 3, 3) };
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
        void Heading(string text) => page.Controls.Add(new Label { Text = text, Width = width, Height = 26, Font = new Font("Segoe UI", 10, FontStyle.Bold), TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(3, 6, 3, 2) });
        FlatCombo Choice(string label, string[] items, int now, Action<int> set)
        {
            var row = new Panel { Width = width, Height = 32, Margin = new Padding(3) };
            row.Controls.Add(new Label { Text = label, Location = new Point(2, 6), AutoSize = true, Font = new Font("Segoe UI", 9) });
            var box = new FlatCombo { InEditor = true, BackColor = EditorUi.Back, ForeColor = EditorUi.Text, Location = new Point(70, 1), Width = width - 72, Font = new Font("Segoe UI", 9) };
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
        var save = EditorUi.Button("Save video...", async () => await ExportAsync(), width, EditorUi.Go, "export");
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

    private const string StillSaving = "A video is being saved. Wait until it is ready, or press Cancel at the bottom right.";

    private async Task ExportAsync()
    {
        if (_project.Clips.Count == 0) return;
        if (_exporting != null) { Tell(StillSaving); return; }
        var options = Options;
        if (options.IsSound && !EditorGraph.HasSound(_project.State)) { _status.Text = "This video has no sound."; return; }
        if (AskFileName(options.Format) is { } target) await SaveAsync(target, options);
    }

    /// <summary>Saving that has not ended yet, with its cleaning up. The app waits a moment for it when it is closed.</summary>
    public static readonly List<Task> Ending = new();

    private void CancelSaving()
    {
        if (_exporting is not { } saving) return;
        _cancel.Enabled = false;
        _saving.Text = "Stopping...";
        Task.Run(saving.Cancel);
    }

    /// <summary>
    /// Writes to a temporary name first, so a cancelled or failed export never leaves a broken video. Everything happens beside the
    /// window: meanwhile the edit can be played and changed. The video gets the state it had when saving began.
    /// </summary>
    public async Task SaveAsync(string target, ExportOptions options, EditState? only = null)
    {
        if (_exporting != null) return;
        _preview.Stop();
        var state = only ?? _project.State;
        var cancel = _exporting = new CancellationTokenSource();
        string temp = target + ".saving", folder = target + ".parts";
        var watch = Stopwatch.StartNew();
        double shown = 0;
        _progress.Value = 0;
        _cancel.Enabled = true;
        _saving.Text = "Saving...";
        _overlay.Begin();
        _status.Text = "Saving " + Path.GetFileName(target) + ". You can go on working.";
        UpdateButtons();
        void Moved(double part)
        {
            if (part <= shown || _exporting != cancel || IsDisposed) return;
            shown = part;
            _progress.Value = (int)(part * 1000);
            if (!_cancel.Enabled) return; // stopping
            double left = watch.Elapsed.TotalSeconds * (1 - part) / part;
            _overlay.Progress(new SaveState(part, watch.Elapsed.TotalSeconds > 4 && part > 0.03 ? left : -1, ""));
            _saving.Text = $"Saving {part * 100:0} %" + (watch.Elapsed.TotalSeconds > 4 && part > 0.03 ? $", about {Time(left, tenths: false)} left" : "");
        }
        var work = Task.Run(async () =>
        {
            try
            {
                var export = new EditExport(_ffmpeg, state, options, folder, part =>
                {
                    try { BeginInvoke(() => Moved(part)); } catch (InvalidOperationException) { /* window closed */ }
                }, cancel.Token);
                await export.RunAsync(temp);
                return (File: PutInPlace(temp, target), export.Copied);
            }
            finally { await CleanAsync(temp, folder); }
        });
        Ending.Add(work);
        void Held(bool hold)
        {
            try { BeginInvoke(() => { if (_exporting == cancel && _cancel.Enabled) _saving.Text = hold ? "Waits until the recording ends" : "Saving..."; }); }
            catch (InvalidOperationException) { /* window closed */ }
        }
        Ffmpeg.HoldChanged += Held;
        if (Ffmpeg.HoldExports) Held(true);
        try
        {
            var (file, copied) = await work;
            if (only == null) _saved = state;
            if (!IsDisposed)
                _status.Text = $"Saved in {watch.Elapsed.TotalSeconds:0.0} s{(copied > 0.01 ? $" ({copied * 100:0} % copied without quality loss)" : "")}: {file}";
            if (!IsDisposed) _overlay.Done(file, $"{new FileInfo(file).Length / 1048576.0:0.0} MB, saved in {watch.Elapsed.TotalSeconds:0} seconds\nFolder: {Path.GetDirectoryName(file)}");
            Exported?.Invoke(file);
        }
        catch (OperationCanceledException) { if (!IsDisposed) _status.Text = "Cancelled. Nothing was saved."; }
        catch (Exception ex)
        {
            Diary.Add("Editor: saving failed. " + (ex.Message.Length > 300 ? ex.Message[^300..] : ex.Message).ReplaceLineEndings(" "));
            if (!IsDisposed)
            {
                _status.Text = "Saving failed.";
                _exporting = null; // the message may stay open for long
                UpdateButtons();
                MessageBox.Show(this, "The video could not be saved.\n\n" + (ex.Message.Length > 1200 ? ex.Message[^1200..] : ex.Message),
                    "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }
        finally
        {
            if (!IsDisposed && !_overlay.IsDone) _overlay.Visible = false;
            Ffmpeg.HoldChanged -= Held;
            Ending.Remove(work);
            if (_exporting == cancel) _exporting = null;
            if (!IsDisposed) UpdateButtons();
        }
    }

    /// <summary>Gives the finished video its name. If the old file with this name is open somewhere, the new one gets a number: it must not be lost.</summary>
    private static string PutInPlace(string temp, string target)
    {
        for (int i = 2; ; i++)
        {
            string file = i == 2 ? target : Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)} ({i - 1}){Path.GetExtension(target)}");
            if (i > 2 && File.Exists(file)) continue;
            try { File.Move(temp, file, overwrite: i == 2); return file; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < 50 && File.Exists(temp) && File.Exists(target)) { /* next name */ }
        }
    }

    private static async Task CleanAsync(string temp, string folder)
    {
        for (int i = 0; i < 5; i++)
        {
            try
            {
                File.Delete(temp);
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
                return;
            }
            catch { await Task.Delay(300); } // a virus scanner still reads them
        }
    }

    private void OnClosing(object? sender, FormClosingEventArgs e)
    {
        if (_exporting != null || _project.Clips.Count > 0 && _project.State != _saved && e.CloseReason == CloseReason.UserClosing)
        {
            string question = _exporting != null ? "The video is still being saved. Stop and close?" : "The changes are not saved as a video yet. Close anyway?";
            if (MessageBox.Show(this, question, "ApnaRecorder", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) { e.Cancel = true; return; }
        }
        if (_exporting is { } saving) Task.Run(saving.Cancel);
        var voice = _voiceRecorder;
        _voiceRecorder = null;
        if (voice != null) Task.Run(voice.Dispose);
        _preview.Dispose();
        _resized.Dispose();
        _tips.Dispose();
    }
}

/// <summary>The bar at the top of the editor: name on the left, buttons on the right.</summary>
public sealed class TopBar : Panel
{
    private readonly List<FlatButton> _buttons = new();
    private string _file = "";
    public string FileName { get => _file; set { if (_file == value) return; _file = value; Invalidate(); } }

    public TopBar() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    public void Add(FlatButton b) { _buttons.Add(b); Controls.Add(b); }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        int x = Width - this.Dpi(10), high = this.Dpi(34);
        for (int i = _buttons.Count - 1; i >= 0; i--)
        {
            _buttons[i].Short = i < 2 && Width < this.Dpi(1000); // Undo and Redo are known by their sign
            int w = _buttons[i].Wanted();
            _buttons[i].SetBounds(x -= w, (Height - high) / 2, w, high);
            x -= this.Dpi(6);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int s = this.Dpi(14), x = this.Dpi(14);
        using (var dot = new SolidBrush(Ui.Dot)) g.FillEllipse(dot, x, (Height - s) / 2f, s, s);
        using var bold = new Font("Segoe UI", 10.5f, FontStyle.Bold);
        x += s + this.Dpi(9);
        TextRenderer.DrawText(g, "ApnaRecorder", bold, new Rectangle(x, 0, Width, Height), EditorUi.Text, Ui.OneLine | TextFormatFlags.NoPadding);
        x += Ui.Wide("ApnaRecorder", bold, TextFormatFlags.NoPadding) + this.Dpi(18);
        int room = (_buttons.Count > 0 ? _buttons[0].Left : Width) - x - this.Dpi(12);
        if (room > this.Dpi(60)) TextRenderer.DrawText(g, _file, Font, new Rectangle(x, 0, room, Height), EditorUi.Dim, Ui.OneLine | TextFormatFlags.NoPadding);
        using var line = new Pen(EditorUi.Line);
        g.DrawLine(line, 0, Height - 1, Width, Height - 1);
    }
}

/// <summary>The tools above the time line in one row. When there is no room for all names, the tools used less show only their icon.</summary>
public sealed class ToolRow : Panel
{
    private readonly List<(Control Control, bool Right)> _tools = new();
    private readonly HashSet<Control> _hidden = new();

    public ToolRow() => SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);

    public void Add(Control c, bool right) { _tools.Add((c, right)); Controls.Add(c); }

    public void Show(Control c, bool show)
    {
        c.Visible = show;
        if (show) _hidden.Remove(c); else _hidden.Add(c);
        PerformLayout();
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        var seen = _tools.Where(t => !_hidden.Contains(t.Control)).ToList();
        int gap = this.Dpi(2), edge = this.Dpi(10), high = this.Dpi(34);
        int Wide(Control c) => c is FlatButton b ? b.Wanted() : this.Dpi(Width < this.Dpi(1000) ? 96 : 130);
        var buttons = seen.Select(t => t.Control).OfType<FlatButton>().ToList();
        foreach (var b in buttons) b.Short = false;
        // From the right to the left only icons, until everything fits. Split and Delete keep their names.
        for (int i = buttons.Count - 1; i >= 0 && seen.Sum(t => Wide(t.Control) + gap) + 2 * edge > Width; i--)
            if (buttons[i].Icon is not ("edit" or "trash" or "stop")) buttons[i].Short = true;
        int left = edge, right = Width - edge;
        foreach (var (c, atRight) in seen)
        {
            if (atRight) continue;
            int w = Wide(c);
            c.SetBounds(left, (Height - high) / 2, w, high);
            left += w + gap;
        }
        foreach (var (c, atRight) in Enumerable.Reverse(seen))
        {
            if (!atRight) continue;
            int w = Wide(c);
            c.SetBounds(right -= w, (Height - high) / 2, w, high);
            right -= gap;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var line = new Pen(EditorUi.Line);
        e.Graphics.DrawLine(line, 0, 0, Width, 0);
    }
}

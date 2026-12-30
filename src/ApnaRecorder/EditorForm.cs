using System.Drawing.Drawing2D;

namespace ApnaRecorder;

/// <summary>Timeline: click = go there, drag = select a part.</summary>
public sealed class TimelineBar : Control
{
    private double _position, _length = 1, _dragFrom;
    private List<double> _joins = new();
    private bool _dragging;

    public (double From, double To)? Selection { get; private set; }
    public double Position => _position;

    /// <summary>The user went to another moment.</summary>
    public event Action<double>? Moved;
    public event Action? SelectionChanged;

    public TimelineBar()
    {
        DoubleBuffered = true;
        SetStyle(ControlStyles.Selectable, true);
        Height = 64;
        Cursor = Cursors.Hand;
    }

    public void Load(EditProject project)
    {
        _length = Math.Max(0.001, project.Length);
        _joins = Enumerable.Range(1, Math.Max(0, project.Clips.Count - 1)).Select(project.StartOf).ToList();
        _position = Math.Clamp(_position, 0, _length);
        Select(null);
    }

    public void SetPosition(double seconds) { _position = Math.Clamp(seconds, 0, _length); Invalidate(); }

    public void Select((double From, double To)? selection)
    {
        if (selection is { } s)
            selection = s.To < s.From ? (s.To, s.From) : s;
        Selection = selection is { } r && r.To - r.From >= 0.05 ? (Math.Max(0, r.From), Math.Min(_length, r.To)) : null;
        SelectionChanged?.Invoke();
        Invalidate();
    }

    private const int Side = 10;
    private int X(double seconds) => Side + (int)(seconds / _length * (Width - 2 * Side));
    private double Seconds(int x) => Math.Clamp((x - Side) / (double)Math.Max(1, Width - 2 * Side), 0, 1) * _length;

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        Focus();
        _dragging = true;
        _dragFrom = Seconds(e.X);
        SetPosition(_dragFrom);
        Moved?.Invoke(_position);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!_dragging) return;
        SetPosition(Seconds(e.X));
        if (Math.Abs(X(_dragFrom) - e.X) > 4) Select((_dragFrom, _position));
        Moved?.Invoke(_position);
    }

    protected override void OnMouseUp(MouseEventArgs e) => _dragging = false;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.Clear(Color.FromArgb(38, 38, 44));
        var track = new Rectangle(Side, 22, Width - 2 * Side, Height - 30);
        using (var fill = new SolidBrush(Color.FromArgb(70, 110, 160))) g.FillRectangle(fill, track);
        if (Selection is { } s)
            using (var fill = new SolidBrush(Color.FromArgb(235, 165, 45)))
                g.FillRectangle(fill, X(s.From), track.Y, Math.Max(2, X(s.To) - X(s.From)), track.Height);
        using (var join = new Pen(Color.White, 2))
            foreach (var at in _joins) g.DrawLine(join, X(at), track.Y, X(at), track.Bottom);

        // Time marks with a round distance, about every 90 pixels.
        double rough = _length / Math.Max(1, Width / 90.0);
        double step = new[] { 0.5, 1, 2, 5, 10, 15, 30, 60, 120, 300, 600, 1800, 3600 }.FirstOrDefault(v => v >= rough, 7200);
        using var small = new Font("Segoe UI", 8);
        for (double t = 0; t <= _length; t += step)
            g.DrawString(EditorForm.Time(t, step < 1), small, Brushes.Gainsboro, X(t) - 2, 4);

        int x = X(_position);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var needle = new Pen(Color.Red, 2);
        g.DrawLine(needle, x, 18, x, Height);
        g.FillPolygon(Brushes.Red, new[] { new Point(x - 6, 14), new Point(x + 6, 14), new Point(x, 22) });
    }
}

/// <summary>
/// Small built-in video editor: trim, remove parts, merge, extract audio,
/// change size and quality, export as MP4.
/// </summary>
public sealed class EditorForm : Form
{
    private readonly string _ffmpeg, _encoder;
    private readonly EditProject _project = new();
    private readonly EditorPreview _preview;
    private readonly TimelineBar _timeline = new() { Dock = DockStyle.Bottom };
    private readonly PictureBox _picture = new() { Dock = DockStyle.Fill, BackColor = Color.Black, SizeMode = PictureBoxSizeMode.Zoom };
    private readonly ListBox _clips = new() { IntegralHeight = false };
    private readonly Label _time = new() { AutoSize = true, Font = new Font("Consolas", 12, FontStyle.Bold), Margin = new Padding(8, 9, 8, 0) };
    private readonly ComboBox _size = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _quality = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ComboBox _audioFormat = new() { DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly ProgressBar _progress = new() { Maximum = 1000, Visible = false };
    private readonly Label _status = new() { AutoSize = false, TextAlign = ContentAlignment.TopLeft };
    private readonly Button _play, _remove, _keep, _undo, _export, _exportAudio, _cancel;
    private readonly List<Control> _lockedWhileExporting = new();
    private CancellationTokenSource? _exporting;

    /// <summary>The finished file, so the main window can refresh its list.</summary>
    public event Action<string>? Exported;

    public EditorForm(string ffmpeg, string encoder, IEnumerable<string> files)
    {
        _ffmpeg = ffmpeg;
        _encoder = encoder;
        Text = "ApnaRecorder - video editor";
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 246, 248);
        ClientSize = new Size(1200, 680);
        MinimumSize = new Size(1160, 600);
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;
        AllowDrop = true;

        // ---- buttons under the timeline
        var tools = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, Padding = new Padding(6, 4, 6, 4), WrapContents = false };
        Button Tool(string text, int width, Action click)
        {
            var b = MakeButton(text, width, click);
            tools.Controls.Add(b);
            _lockedWhileExporting.Add(b);
            return b;
        }
        _play = Tool("▶ Play", 90, TogglePlay);
        tools.Controls.Add(_time);
        Tool("[ Start here", 100, () => MarkSelection(start: true));
        Tool("End here ]", 100, () => MarkSelection(start: false));
        _remove = Tool("✂ Remove selected", 150, () => EditSelection(_project.Remove));
        _keep = Tool("Keep only selected", 145, () => EditSelection(_project.Keep));
        _undo = Tool("Undo", 70, _project.Undo);

        // ---- right side: clips and export
        var side = new TableLayoutPanel { Dock = DockStyle.Right, Width = 300, ColumnCount = 1, Padding = new Padding(10, 8, 10, 8) };
        void Row(Control c, int height, bool grow = false)
        {
            c.Dock = DockStyle.Fill;
            side.RowStyles.Add(grow ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
            side.Controls.Add(c, 0, side.RowCount++);
        }
        side.RowCount = 0;
        Row(Heading("Videos, played in this order"), 26);
        Row(_clips, 0, grow: true);
        var order = new FlowLayoutPanel { WrapContents = false, Margin = Padding.Empty };
        var add = MakeButton("+ Add video", 104, AddFiles);
        var up = MakeButton("↑", 36, () => MoveClip(-1));
        var down = MakeButton("↓", 36, () => MoveClip(1));
        var drop = MakeButton("Delete", 66, () => { if (_clips.SelectedIndex >= 0) _project.RemoveClip(_clips.SelectedIndex); });
        order.Controls.AddRange(new Control[] { add, up, down, drop });
        _lockedWhileExporting.AddRange(new Control[] { add, up, down, drop, _clips, _size, _quality, _audioFormat, _timeline });
        Row(order, 44);
        Row(Heading("Export"), 26);
        _size.Items.AddRange(new object[] { "Same size as the video", "Up to 1080p", "Up to 720p", "Up to 480p" });
        _size.SelectedIndex = 0;
        Row(_size, 34);
        _quality.Items.AddRange(new object[] { "High quality", "Balanced (recommended)", "Small file", "Fast copy, no quality loss (cuts up to 2 s early)" });
        _quality.SelectedIndex = 1;
        _quality.DropDownWidth = 360;
        _quality.SelectedIndexChanged += (_, _) => _size.Enabled = _quality.SelectedIndex != 3;
        Row(_quality, 34);
        _export = MakeButton("Save as MP4...", 240, async () => await ExportVideoAsync());
        _export.BackColor = Color.FromArgb(20, 140, 70);
        _export.ForeColor = Color.White;
        Row(_export, 46);
        var audio = new FlowLayoutPanel { WrapContents = false, Margin = Padding.Empty };
        _audioFormat.Items.AddRange(new object[] { "M4A", "MP3", "WAV" });
        _audioFormat.SelectedIndex = 0;
        _audioFormat.Width = 72;
        _audioFormat.Margin = new Padding(3, 7, 3, 0);
        _exportAudio = MakeButton("Save only the sound...", 168, async () => await ExportAudioAsync());
        audio.Controls.AddRange(new Control[] { _audioFormat, _exportAudio });
        Row(audio, 46);
        Row(_progress, 22);
        _cancel = MakeButton("Cancel", 240, () => _exporting?.Cancel());
        _cancel.Visible = false;
        Row(_cancel, 40);
        Row(_status, 76);

        Controls.Add(_picture);
        Controls.Add(_timeline);
        Controls.Add(tools);
        Controls.Add(side);

        _preview = new EditorPreview(ffmpeg);
        _preview.FrameReady += picture => { var old = _picture.Image; _picture.Image = picture; old?.Dispose(); };
        _preview.PositionChanged += t => { _timeline.SetPosition(t); ShowTime(); };
        _preview.Stopped += () => _play.Text = "▶ Play";
        _timeline.Moved += t => { _preview.Stop(); ShowFrame(); ShowTime(); };
        _timeline.SelectionChanged += UpdateButtons;
        _project.Changed += () => { _preview.Stop(); RefreshAll(); };
        _clips.SelectedIndexChanged += (_, _) =>
        {
            if (_clips.SelectedIndex < 0 || !_clips.Focused) return;
            _preview.Stop();
            _timeline.SetPosition(_project.StartOf(_clips.SelectedIndex));
            ShowFrame();
            ShowTime();
        };
        DragEnter += (_, e) => e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
        DragDrop += async (_, e) => { if (e.Data?.GetData(DataFormats.FileDrop) is string[] dropped) await LoadFilesAsync(dropped); };
        ResizeEnd += (_, _) => { FitPreview(); ShowFrame(); };
        FormClosing += (_, _) => { _exporting?.Cancel(); _preview.Dispose(); };
        Shown += async (_, _) => { FitPreview(); await LoadFilesAsync(files.ToArray()); };
        RefreshAll();
    }

    private static Label Heading(string text) => new()
    { Text = text, Font = new Font("Segoe UI", 10, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft };

    private static Button MakeButton(string text, int width, Action click)
    {
        var b = new Button { Text = text, Width = width, Height = 34, FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        b.FlatAppearance.BorderColor = Color.FromArgb(200, 203, 210);
        b.Click += (_, _) => click();
        return b;
    }

    public static string Time(double seconds, bool tenths = true)
    {
        var t = TimeSpan.FromSeconds(Math.Max(0, seconds));
        string text = t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes:00}:{t.Seconds:00}";
        return tenths ? text + "." + t.Milliseconds / 100 : text;
    }

    // ------------------------------------------------------------- editing

    private void AddFiles()
    {
        using var dialog = new OpenFileDialog
        {
            Multiselect = true, Title = "Add videos",
            Filter = "Videos|*.mp4;*.mkv;*.mov;*.avi;*.webm;*.wmv;*.m4v;*.ts;*.flv|All files|*.*"
        };
        if (dialog.ShowDialog(this) == DialogResult.OK) _ = LoadFilesAsync(dialog.FileNames);
    }

    private async Task LoadFilesAsync(string[] files)
    {
        foreach (var file in files)
        {
            try
            {
                _status.Text = "Opening " + Path.GetFileName(file) + "...";
                _project.Add(await MediaInfo.ReadAsync(_ffmpeg, file));
                _status.Text = "Drag on the timeline to select a part.";
            }
            catch (Exception ex) { _status.Text = ex.Message; }
        }
    }

    private void MoveClip(int by)
    {
        int index = _clips.SelectedIndex;
        if (index < 0) return;
        _project.MoveClip(index, by);
        _clips.SelectedIndex = Math.Clamp(index + by, 0, _clips.Items.Count - 1);
    }

    private void MarkSelection(bool start)
    {
        double now = _timeline.Position;
        var old = _timeline.Selection;
        _timeline.Select(start
            ? (now, old is { } a && a.To > now ? a.To : _project.Length)
            : (old is { } b && b.From < now ? b.From : 0, now));
    }

    private void EditSelection(Action<double, double> edit)
    {
        if (_timeline.Selection is not { } s) return;
        edit(s.From, s.To);
        _timeline.SetPosition(Math.Min(s.From, _project.Length));
        ShowFrame();
        ShowTime();
    }

    private void TogglePlay()
    {
        if (_preview.IsPlaying) { _preview.Stop(); return; }
        if (_project.Clips.Count == 0) return;
        double from = _timeline.Position >= _project.Length - 0.1 ? 0 : _timeline.Position;
        _play.Text = "❚❚ Pause";
        _preview.Play(_project, from);
    }

    private void RefreshAll()
    {
        _timeline.Load(_project);
        int selected = _clips.SelectedIndex;
        _clips.Items.Clear();
        foreach (var c in _project.Clips)
            _clips.Items.Add($"{Path.GetFileNameWithoutExtension(c.Media.File)}  ({Time(c.In)} - {Time(c.Out)})");
        if (selected >= 0 && selected < _clips.Items.Count) _clips.SelectedIndex = selected;
        ShowFrame();
        ShowTime();
        UpdateButtons();
    }

    private void FitPreview()
    {
        // Match the real pixels on screen (display scaling included), so the
        // preview is as sharp as the exported video.
        double scale = DeviceDpi / 96.0;
        _preview.PictureSize = new Size(
            Math.Clamp((int)(_picture.Width * scale) / 8 * 8, 320, 1920),
            Math.Clamp((int)(_picture.Height * scale) / 8 * 8, 180, 1080));
    }

    private void ShowFrame()
    {
        if (_project.Locate(_timeline.Position) is { } at) _preview.ShowFrame(_project.Clips[at.Index], at.FileTime);
    }

    private void ShowTime() => _time.Text = $"{Time(_timeline.Position)} / {Time(_project.Length)}";

    private void UpdateButtons()
    {
        bool idle = _exporting == null, any = _project.Clips.Count > 0;
        foreach (var c in _lockedWhileExporting) c.Enabled = idle;
        _size.Enabled = idle && _quality.SelectedIndex != 3;
        _play.Enabled = idle && any;
        _remove.Enabled = _keep.Enabled = idle && _timeline.Selection != null;
        _undo.Enabled = idle && _project.CanUndo;
        _export.Enabled = idle && any;
        _exportAudio.Enabled = idle && _project.Clips.Any(c => c.Media.HasAudio);
        _cancel.Visible = _progress.Visible = !idle;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (_exporting != null) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Space: TogglePlay(); return true;
            case Keys.I: MarkSelection(start: true); return true;
            case Keys.O: MarkSelection(start: false); return true;
            case Keys.Delete when !_clips.Focused: EditSelection(_project.Remove); return true;
            case Keys.Control | Keys.Z: _project.Undo(); return true;
            case Keys.Left when !_clips.Focused: Step(-1); return true;
            case Keys.Right when !_clips.Focused: Step(1); return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Step(int frames)
    {
        if (_project.Locate(_timeline.Position) is not { } at) return;
        _preview.Stop();
        _timeline.SetPosition(_timeline.Position + frames / _project.Clips[at.Index].Media.Fps);
        ShowFrame();
        ShowTime();
    }

    // -------------------------------------------------------------- export

    private string? AskFileName(string extension, string filter)
    {
        var source = _project.Clips[0].Media.File;
        using var dialog = new SaveFileDialog
        {
            Filter = filter, DefaultExt = extension, OverwritePrompt = true,
            InitialDirectory = Path.GetDirectoryName(source),
            FileName = Path.GetFileNameWithoutExtension(source) + " (edited)." + extension
        };
        if (dialog.ShowDialog(this) != DialogResult.OK) return null;
        if (_project.Clips.Any(c => string.Equals(c.Media.File, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, "Please choose another name. The original video is kept unchanged.", "ApnaRecorder",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return null;
        }
        return dialog.FileName;
    }

    private async Task ExportVideoAsync()
    {
        if (AskFileName("mp4", "MP4 video|*.mp4") is not { } target) return;
        var clips = _project.Clips.ToList();
        int height = _size.SelectedIndex switch { 1 => 1080, 2 => 720, 3 => 480, _ => 0 };
        var quality = _quality.SelectedIndex switch { 0 => QualityPreset.High, 2 => QualityPreset.SmallFile, _ => QualityPreset.Balanced };
        bool fast = _quality.SelectedIndex == 3;
        await RunExportAsync(target, async (temp, ct) =>
        {
            if (fast)
            {
                var work = temp + ".parts";
                try { await EditExport.FastCopyAsync(_ffmpeg, clips, temp, work, ct); }
                finally { try { Directory.Delete(work, true); } catch { /* temp folder */ } }
                return;
            }
            var (exit, log) = await RunAsync(EditExport.VideoArgs(clips, new ExportOptions(height, quality, _encoder), temp), ct);
            // Hardware encoders refuse unusual picture sizes; the software encoder takes everything.
            if (exit != 0 && _encoder != "libopenh264")
                (exit, log) = await RunAsync(EditExport.VideoArgs(clips, new ExportOptions(height, quality, "libopenh264"), temp), ct);
            if (exit != 0) throw new InvalidOperationException(log);
        });
    }

    private async Task ExportAudioAsync()
    {
        var format = ((string)_audioFormat.SelectedItem!).ToLowerInvariant();
        if (AskFileName(format, $"{format.ToUpperInvariant()} sound|*.{format}") is not { } target) return;
        var clips = _project.Clips.ToList();
        await RunExportAsync(target, async (temp, ct) =>
        {
            var (exit, log) = await RunAsync(EditExport.AudioArgs(clips, format, temp), ct);
            if (exit != 0) throw new InvalidOperationException(log);
        });
    }

    private Task<(int ExitCode, string Output)> RunAsync(string args, CancellationToken ct)
    {
        double length = Math.Max(0.1, _project.Length);
        return Ffmpeg.RunAsync(_ffmpeg, args, TimeSpan.FromHours(12), ct, seconds =>
        {
            try { BeginInvoke(() => _progress.Value = (int)Math.Clamp(seconds / length * 1000, 0, 1000)); }
            catch (InvalidOperationException) { /* window closed */ }
        });
    }

    /// <summary>Writes to a temporary name first, so a cancelled or failed export never leaves a broken video.</summary>
    private async Task RunExportAsync(string target, Func<string, CancellationToken, Task> work)
    {
        _preview.Stop();
        var cancel = _exporting = new CancellationTokenSource();
        var temp = target + ".saving";
        _progress.Value = 0;
        _status.Text = "Saving " + Path.GetFileName(target) + "...";
        UpdateButtons();
        try
        {
            await work(temp, cancel.Token);
            File.Move(temp, target, overwrite: true);
            _status.Text = "Saved: " + target;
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
            try { File.Delete(temp); File.Delete(EditExport.GraphFile(temp)); } catch { /* temp files */ }
            _exporting = null;
            if (!IsDisposed) UpdateButtons();
        }
    }
}

using System.Collections.Immutable;
using System.Drawing.Drawing2D;

namespace ApnaRecorder;

/// <summary>Looks of the editor in one place.</summary>
public static class EditorUi
{
    public static readonly Color Back = Color.FromArgb(32, 32, 38), Side = Color.FromArgb(40, 40, 47), Field = Color.FromArgb(62, 62, 72),
        Text = Color.FromArgb(232, 232, 238), Dim = Color.FromArgb(160, 160, 172), Accent = Color.FromArgb(40, 130, 220), Go = Color.FromArgb(24, 145, 75);

    /// <summary>Width at 100 % scaling; the window scales everything together afterwards.</summary>
    public static int TextWidth(string text, float points)
    {
        using var font = new Font("Segoe UI", points * 96 / 72, GraphicsUnit.Pixel);
        return TextRenderer.MeasureText(text, font).Width;
    }

    public static Button Button(string text, Action click, int width = 0, Color? back = null)
    {
        var b = new Button
        {
            Text = text, FlatStyle = FlatStyle.Flat, BackColor = back ?? Field, ForeColor = Text, Height = 32, Margin = new Padding(3),
            Font = new Font("Segoe UI", 9.5f), TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false, UseVisualStyleBackColor = false
        };
        b.FlatAppearance.BorderSize = 0;
        b.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back ?? Field, 0.25f);
        b.Width = width > 0 ? width : TextWidth(text, 9.5f) + 18;
        b.Click += (_, _) => click();
        return b;
    }
}

/// <summary>Label, value and bar in one. Click or drag; double click goes back to normal.</summary>
public sealed class ValueSlider : Control
{
    private readonly string _label;
    private readonly double _min, _max, _normal;
    private readonly bool _steps; // equal distance = equal factor, for speed
    private readonly Func<double, string> _format;
    private readonly Action<double> _changed;
    private double _value;
    private bool _dragging;

    public ValueSlider(string label, double min, double max, double normal, Func<double, string> format, Action<double> changed, bool factor = false)
    {
        (_label, _min, _max, _normal, _format, _changed, _steps, _value) = (label, min, max, normal, format, changed, factor, normal);
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.StandardDoubleClick, true);
        Height = 38;
        Cursor = Cursors.Hand;
    }

    public void SetValue(double value) { if (_dragging || value == _value) return; _value = value; Invalidate(); }

    private double Place(double v) => _steps ? Math.Log(v / _min) / Math.Log(_max / _min) : (v - _min) / (_max - _min);
    private double At(double place) => _steps ? _min * Math.Pow(_max / _min, place) : _min + place * (_max - _min);
    private float Scaled(float v) => v * DeviceDpi / 96f;

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        bool on = Enabled;
        TextRenderer.DrawText(g, _label, Font, new Point((int)Scaled(2), 0), on ? EditorUi.Text : EditorUi.Dim);
        TextRenderer.DrawText(g, _format(_value), Font, new Rectangle(0, 0, Width - (int)Scaled(4), Height / 2 + 2), EditorUi.Dim, TextFormatFlags.Right);
        float left = Scaled(8), width = Width - Scaled(16), y = Height - Scaled(10), x = left + width * (float)Math.Clamp(Place(_value), 0, 1);
        float zero = left + width * (float)Math.Clamp(Place(_normal), 0, 1);
        using var track = new Pen(EditorUi.Field, Scaled(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        g.DrawLine(track, left, y, left + width, y);
        using var used = new Pen(on ? EditorUi.Accent : EditorUi.Field, Scaled(4)) { StartCap = LineCap.Round, EndCap = LineCap.Round };
        if (Math.Abs(x - zero) > 1) g.DrawLine(used, zero, y, x, y);
        using var knob = new SolidBrush(on ? Color.White : EditorUi.Dim);
        g.FillEllipse(knob, x - Scaled(6), y - Scaled(6), Scaled(12), Scaled(12));
    }

    private void Follow(int mouse)
    {
        double value = At(Math.Clamp((mouse - Scaled(8)) / (double)(Width - Scaled(16)), 0, 1));
        if (Math.Abs(Place(value) - Place(_normal)) < 0.015) value = _normal;
        if (value == _value) return;
        _value = value;
        Invalidate();
        _changed(value);
    }

    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button != MouseButtons.Left) return; _dragging = true; Follow(e.X); }
    protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) Follow(e.X); }
    protected override void OnMouseUp(MouseEventArgs e) => _dragging = false;
    protected override void OnDoubleClick(EventArgs e) { _dragging = false; _value = _normal; Invalidate(); _changed(_normal); }
}

/// <summary>Button with the outline of a video on top.</summary>
public sealed class MaskTile : Control
{
    private readonly OverlayMask _mask;
    private bool _chosen;
    public bool Chosen { get => _chosen; set { if (_chosen == value) return; _chosen = value; Invalidate(); } }

    public MaskTile(OverlayMask mask)
    {
        _mask = mask;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Cursor = Cursors.Hand;
        AccessibleName = mask.ToString();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(EditorUi.Field);
        float d = DeviceDpi / 96f, h = 28 * d, w = _mask is OverlayMask.Circle or OverlayMask.Square ? h : 42 * d, x = (Width - w) / 2, y = 7 * d;
        using var fill = new SolidBrush(Color.FromArgb(230, 150, 70));
        if (_mask is OverlayMask.Circle or OverlayMask.Oval) g.FillEllipse(fill, x, y, w, h);
        else if (_mask == OverlayMask.Rounded)
            using (var path = new GraphicsPath())
            {
                float r = 14 * d;
                path.AddArc(x, y, r, r, 180, 90); path.AddArc(x + w - r, y, r, r, 270, 90); path.AddArc(x + w - r, y + h - r, r, r, 0, 90); path.AddArc(x, y + h - r, r, r, 90, 90);
                path.CloseFigure();
                g.FillPath(fill, path);
            }
        else g.FillRectangle(fill, x, y, w, h);
        TextRenderer.DrawText(g, _mask.ToString(), Font, new Rectangle(0, (int)(38 * d), Width, (int)(18 * d)), EditorUi.Text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (_chosen) using (var pen = new Pen(Color.Gold, 3 * d)) g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
    }
}

/// <summary>Right side of the editor: the settings of what is selected.</summary>
public sealed class EditorPanel : Panel
{
    private readonly EditProject _project;
    private readonly List<Action> _refresh = new();
    private Pick _pick = Pick.None;
    private int _tab;
    private string _form = "";
    private bool _filling; // values are being shown, not changed by the user
    private const int RowWidth = 286;
    private FlowLayoutPanel _rows = null!;

    /// <summary>The export page; made by the window.</summary>
    public Func<Control>? ExportPage;
    public event Action<int>? DetachSound, ExtractSound, ReplaceSound;
    /// <summary>Plays the transition in front of this clip.</summary>
    public event Action<int>? ShowTransition;
    /// <summary>Group, take apart, delete: for everything that is selected.</summary>
    public event Action? GroupWanted, UngroupWanted, DeleteWanted;
    private IReadOnlyCollection<Guid> _ids = Array.Empty<Guid>();

    public EditorPanel(EditProject project)
    {
        _project = project;
        BackColor = EditorUi.Side;
        ForeColor = EditorUi.Text;
        AutoScroll = true;
    }

    public void ShowFor(Pick pick, IReadOnlyCollection<Guid> ids)
    {
        _ids = ids;
        // The same number can be another kind of clip after deleting or undo, and that needs other rows.
        string form = pick.Kind == PickKind.Clip && pick.Index < _project.Clips.Count ? $"{_project.Clips[pick.Index].Freeze > 0}{pick.Index == 0}"
            : pick.Kind == PickKind.Overlay ? $"{_project.State.Overlays.Find(o => o.Id == pick.Id)?.CanStretch}" : "";
        int groups = EditProject.Members(_project.State).Where(m => _ids.Contains(m.Id)).Select(m => m.Group).Distinct().Count();
        bool grouped = EditProject.Members(_project.State).Any(m => _ids.Contains(m.Id) && m.Group != Guid.Empty);
        if (_ids.Count > 1 || grouped) form += $"{_ids.Count} {groups} {grouped}";
        _several = _ids.Count > 1 || grouped ? (_ids.Count, groups > 1 || !grouped, grouped) : null;
        if (pick != _pick || _rows == null || form != _form) { (_pick, _form) = (pick, form); Build(); }
        Fill();
    }

    private (int Count, bool CanGroup, bool CanUngroup)? _several;

    private void SeveralRow()
    {
        if (_several is not { } s) return;
        Heading(s.CanGroup ? $"{s.Count} parts selected" : s.Count > 1 ? $"Group of {s.Count} parts" : "Part of a group");
        var buttons = new List<(string, Action)>();
        if (s.CanGroup && s.Count > 1) buttons.Add(("Group", () => GroupWanted?.Invoke()));
        if (s.CanUngroup) buttons.Add(("Ungroup", () => UngroupWanted?.Invoke()));
        buttons.Add((s.Count > 1 ? "Delete all" : "Delete", () => DeleteWanted?.Invoke()));
        Buttons(buttons.ToArray());
        Note("Below: the settings of the part you clicked. Click another part to change that one.");
    }

    /// <summary>Values may have changed (undo, mouse in the preview).</summary>
    public void Fill()
    {
        _filling = true;
        try { foreach (var r in _refresh) r(); } finally { _filling = false; }
    }

    // ------------------------------------------------------------ building

    private void Build()
    {
        SuspendLayout();
        foreach (Control c in Controls.Cast<Control>().ToList()) { Controls.Remove(c); c.Dispose(); }
        _refresh.Clear();
        _rows = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Location = new Point(8, 6), BackColor = EditorUi.Side };
        SeveralRow();
        switch (_pick.Kind)
        {
            case PickKind.Join: TransitionRows(); break;
            case PickKind.Clip: ClipPage(); break;
            case PickKind.Overlay: OverlayPage(); break;
            case PickKind.Sound: SoundPage(); break;
            default: if (ExportPage?.Invoke() is { } page) _rows.Controls.Add(page); break;
        }
        float dpi = DeviceDpi / 96f;
        if (dpi != 1) _rows.Scale(new SizeF(dpi, dpi)); // everything here is written for 100 %
        Controls.Add(_rows);
        AutoScrollPosition = Point.Empty;
        ResumeLayout(true);
    }

    private void Heading(string text) => _rows.Controls.Add(new Label
    { Text = text, AutoSize = false, Width = RowWidth, Height = 26, Font = new Font("Segoe UI", 10, FontStyle.Bold), ForeColor = EditorUi.Text, TextAlign = ContentAlignment.BottomLeft, Margin = new Padding(3, 6, 3, 2) });

    private void Note(string text) => _rows.Controls.Add(new Label
    { Text = text, AutoSize = true, MaximumSize = new Size(RowWidth, 0), Font = new Font("Segoe UI", 8.5f), ForeColor = EditorUi.Dim, Margin = new Padding(3, 2, 3, 6) });

    private void Slider(string label, double min, double max, double normal, Func<double, string> format, Func<double> get, Action<double> set, bool factor = false)
    {
        var s = new ValueSlider(label, min, max, normal, format, v => { if (!_filling) set(v); }, factor) { Width = RowWidth, Font = new Font("Segoe UI", 9), BackColor = EditorUi.Side };
        _refresh.Add(() => s.SetValue(get()));
        _rows.Controls.Add(s);
    }

    private void Choice(string label, string[] items, Func<int> get, Action<int> set)
    {
        var row = new Panel { Width = RowWidth, Height = 32, Margin = new Padding(3) };
        row.Controls.Add(new Label { Text = label, Location = new Point(2, 6), AutoSize = true, Font = new Font("Segoe UI", 9) });
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Location = new Point(112, 3), Width = RowWidth - 114, Font = new Font("Segoe UI", 9) };
        box.Items.AddRange(items.Cast<object>().ToArray());
        box.SelectedIndexChanged += (_, _) => { if (!_filling && box.SelectedIndex >= 0) set(box.SelectedIndex); };
        row.Controls.Add(box);
        _refresh.Add(() => box.SelectedIndex = Math.Clamp(get(), -1, box.Items.Count - 1));
        _rows.Controls.Add(row);
    }

    private void Tick(string text, Func<bool> get, Action<bool> set)
    {
        var c = new CheckBox { Text = text, Width = RowWidth, Height = 26, ForeColor = EditorUi.Text, Font = new Font("Segoe UI", 9), UseMnemonic = false };
        c.CheckedChanged += (_, _) => { if (!_filling) set(c.Checked); };
        _refresh.Add(() => c.Checked = get());
        _rows.Controls.Add(c);
    }

    private FlowLayoutPanel Buttons(params (string Text, Action Click)[] buttons)
    {
        var row = new FlowLayoutPanel { AutoSize = true, MaximumSize = new Size(RowWidth + 6, 0), Margin = Padding.Empty };
        foreach (var (text, click) in buttons) row.Controls.Add(EditorUi.Button(text, click));
        _rows.Controls.Add(row);
        return row;
    }

    private void ColourButton(string text, Func<Color> get, Action<Color> set)
    {
        var b = EditorUi.Button(text, () =>
        {
            using var dialog = new ColorDialog { Color = get().A == 0 ? Color.Black : Color.FromArgb(255, get()), FullOpen = true };
            if (dialog.ShowDialog(this) == DialogResult.OK) set(dialog.Color);
        }, RowWidth);
        _refresh.Add(() =>
        {
            var c = get();
            b.BackColor = c.A == 0 ? EditorUi.Field : Color.FromArgb(255, c);
            b.ForeColor = c.A == 0 || c.GetBrightness() < 0.6f ? Color.White : Color.Black;
        });
        _rows.Controls.Add(b);
    }

    private static string Percent(double v) => $"{v * 100:0} %";
    private static string Signed(double v) => v == 0 ? "0" : $"{v * 100:+0;-0}";
    private static string Sec(double v) => v < 0.05 ? "off" : $"{v:0.0} s";

    // ---------------------------------------------------------------- clip

    private Clip C => _project.Clips[Math.Clamp(_pick.Index, 0, _project.Clips.Count - 1)];
    private void Set(Clip clip, string? key = null) => _project.SetClip(_pick.Index, clip, key + _pick.Index);

    private void ClipPage()
    {
        if (_project.Clips.Count == 0) return;
        var tabs = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        string[] names = { "Speed", "Sound", "Picture", "Colour", "Transition" };
        for (int i = 0; i < names.Length; i++)
        {
            int tab = i;
            var b = EditorUi.Button(names[i], () => { _tab = tab; BeginInvoke(() => { Build(); Fill(); }); }, 0, i == _tab ? EditorUi.Accent : EditorUi.Field);
            b.Margin = new Padding(1, 3, 1, 3);
            b.Font = new Font("Segoe UI", 8.5f);
            b.Width = EditorUi.TextWidth(names[i], 8.5f) + 9;
            tabs.Controls.Add(b);
        }
        _rows.Controls.Add(tabs);
        switch (_tab)
        {
            case 0:
                if (C.Freeze > 0)
                {
                    Heading("Still picture");
                    Slider("Duration", 0.2, 15, 2, v => $"{v:0.0} s", () => C.Freeze, v => Set(C with { Freeze = Math.Round(v, 1) }, "freeze"));
                    break;
                }
                Heading("Speed");
                Slider("Speed", 0.1, 10, 1, v => $"{v:0.00}x", () => C.Speed, v => Set(C with { Speed = Math.Round(v, 2) }, "speed"), factor: true);
                Buttons(("0.25x", () => Set(C with { Speed = 0.25 })), ("0.5x", () => Set(C with { Speed = 0.5 })), ("1x", () => Set(C with { Speed = 1 })), ("1.5x", () => Set(C with { Speed = 1.5 })), ("2x", () => Set(C with { Speed = 2 })), ("4x", () => Set(C with { Speed = 4 })));
                Note("The voice keeps its normal height. For different speeds in one video: split it, then set each part.");
                break;
            case 1:
                Heading("Audio of this clip");
                Buttons(("⬇ Extract audio (MP3, WAV, M4A)...", () => ExtractSound?.Invoke(_pick.Index)));
                var removing = Buttons(("🔇 Remove audio", () => Set(C with { Muted = !C.Muted })), ("⇄ Replace audio...", () => ReplaceSound?.Invoke(_pick.Index)));
                _refresh.Add(() => { var b = removing.Controls[0]; b.Text = C.Muted ? "🔊 Put audio back" : "🔇 Remove audio"; b.BackColor = C.Muted ? EditorUi.Accent : EditorUi.Field; });
                Note("Extract saves it as a file. Replace takes it away and puts another file there.");
                Slider("Volume", 0, 2, 1, Percent, () => C.Volume, v => Set(C with { Volume = v }, "volume"));
                Slider("Fade in", 0, 5, 0, Sec, () => C.FadeIn, v => Set(C with { FadeIn = v }, "fadein"));
                Slider("Fade out", 0, 5, 0, Sec, () => C.FadeOut, v => Set(C with { FadeOut = v }, "fadeout"));
                Tick("✨ Clear voice (no noise, fuller sound)", () => C.Denoise, v => Set(C with { Denoise = v }));
                Buttons(("Detach audio from picture", () => DetachSound?.Invoke(_pick.Index)));
                Note("Detached audio becomes an own green bar: move, split or delete it without touching the picture.");
                break;
            case 2:
                Heading("Turn and mirror");
                Buttons(("⟲ Left", () => Set(C with { Turn = (C.Turn + 3) % 4 })), ("⟳ Right", () => Set(C with { Turn = (C.Turn + 1) % 4 })),
                    ("↔ Mirror", () => Set(C with { FlipX = !C.FlipX })), ("↕ Flip", () => Set(C with { FlipY = !C.FlipY })));
                Heading("Crop");
                void Crop(string label, Func<RectangleF, double> get, Func<RectangleF, float, RectangleF> set) =>
                    Slider(label, 0, 0.9, 0, Percent, () => get(C.Crop), v => Set(C with { Crop = set(C.Crop, (float)Math.Round(v, 3)) }, "crop"));
                Crop("Left", r => r.X, (r, v) => { v = Math.Min(v, r.Right - 0.1f); return RectangleF.FromLTRB(v, r.Top, r.Right, r.Bottom); });
                Crop("Right", r => 1 - r.Right, (r, v) => { v = Math.Min(v, 1 - r.Left - 0.1f); return RectangleF.FromLTRB(r.Left, r.Top, 1 - v, r.Bottom); });
                Crop("Top", r => r.Y, (r, v) => { v = Math.Min(v, r.Bottom - 0.1f); return RectangleF.FromLTRB(r.Left, v, r.Right, r.Bottom); });
                Crop("Bottom", r => 1 - r.Bottom, (r, v) => { v = Math.Min(v, 1 - r.Top - 0.1f); return RectangleF.FromLTRB(r.Left, r.Top, r.Right, 1 - v); });
                Heading("Size and place");
                Slider("Size", 0.2, 4, 1, Percent, () => C.Zoom, v => Set(C with { Zoom = Math.Round(v, 2) }, "zoom"), factor: true);
                Slider("Left / right", -1, 1, 0, Signed, () => C.PanX, v => Set(C with { PanX = v }, "panx"));
                Slider("Up / down", -1, 1, 0, Signed, () => C.PanY, v => Set(C with { PanY = v }, "pany"));
                Buttons(("Reset picture", () => Set(C with { Turn = 0, FlipX = false, FlipY = false, Crop = new(0, 0, 1, 1), Zoom = 1, PanX = 0, PanY = 0 })));
                break;
            case 3:
                Heading("Filter");
                var filters = ColourLook.Filters.Append(ColourLook.OwnFile).ToArray();
                Choice("Filter", filters, () => Array.IndexOf(filters, C.Look.Filter), i =>
                {
                    if (filters[i] != ColourLook.OwnFile) { Set(C with { Look = C.Look with { Filter = filters[i] } }); return; }
                    using var dialog = new OpenFileDialog { Title = "Choose a colour table", Filter = "Colour table|*.cube" };
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        try { CubeTable.Read(dialog.FileName); Set(C with { Look = C.Look with { Filter = ColourLook.OwnFile, CubeFile = dialog.FileName } }); return; }
                        catch (Exception ex) { MessageBox.Show(this, ex.Message, "ApnaRecorder"); }
                    Fill();
                });
                Slider("Strength", 0, 1, 1, Percent, () => C.Look.Strength, v => Set(C with { Look = C.Look with { Strength = v } }, "strength"));
                Heading("Adjust");
                Slider("Exposure", -1, 1, 0, Signed, () => C.Look.Exposure, v => Set(C with { Look = C.Look with { Exposure = v } }, "exposure"));
                Slider("Brightness", -1, 1, 0, Signed, () => C.Look.Brightness, v => Set(C with { Look = C.Look with { Brightness = v } }, "brightness"));
                Slider("Contrast", -1, 1, 0, Signed, () => C.Look.Contrast, v => Set(C with { Look = C.Look with { Contrast = v } }, "contrast"));
                Slider("Saturation", -1, 1, 0, Signed, () => C.Look.Saturation, v => Set(C with { Look = C.Look with { Saturation = v } }, "saturation"));
                Slider("White balance (cold / warm)", -1, 1, 0, Signed, () => C.Look.Warmth, v => Set(C with { Look = C.Look with { Warmth = v } }, "warmth"));
                Buttons(("Reset colour", () => Set(C with { Look = ColourLook.Neutral })),
                    ("Use for all clips", () => _project.Apply(_project.State with { Clips = _project.Clips.ConvertAll(x => x with { Look = C.Look }) })));
                break;
            default:
                TransitionRows();
                break;
        }
    }

    private void TransitionRows()
    {
        Heading("Transition from the clip before");
        if (_pick.Index == 0) { Note("This is the first clip. Select the second one, or split the video with ✂ Split."); return; }
        var tiles = new FlowLayoutPanel { Width = RowWidth + 6, Height = 4 * 62, Margin = Padding.Empty };
        foreach (var item in LibraryPanel.Transitions)
        {
            var tile = new LibraryTile(item, _tips) { Size = new Size(68, 58), Font = new Font("Segoe UI", 8) };
            tile.Used += i => { Set(C with { Transition = i.Transition }); if (i.Transition != Transition.None) ShowTransition?.Invoke(_pick.Index); };
            _refresh.Add(() => tile.Chosen = C.Transition == item.Transition);
            tiles.Controls.Add(tile);
        }
        _rows.Controls.Add(tiles);
        Slider("Duration", 0.2, 3, 0.8, v => $"{v:0.0} s", () => C.TransitionSeconds, v => Set(C with { TransitionSeconds = Math.Round(v, 1) }, "transition"));
        Buttons(("▶ Show it", () => ShowTransition?.Invoke(_pick.Index)), ("Use between all clips", () => _project.Apply(_project.State with
        { Clips = _project.Clips.Select((x, i) => i == 0 ? x : x with { Transition = C.Transition, TransitionSeconds = C.TransitionSeconds }).ToImmutableList() })));
        Note("It can last at most half of the shorter clip. Both clips run at the same time meanwhile, so the video gets shorter by this time.");
    }

    private readonly ToolTip _tips = new();

    // ------------------------------------------------------------- overlay

    private Overlay O => _project.State.Overlays.Find(o => o.Id == _pick.Id) ?? new Overlay();
    private void Set(Item item, string? key = null) { if (_project.Find(_pick.Id) != null) _project.Set(item, key == null ? null : key + _pick.Id); }

    private void OverlayPage()
    {
        var kind = O.Kind;
        if (kind == OverlayKind.Text)
        {
            Heading("Text");
            var box = new TextBox { Multiline = true, Width = RowWidth, Height = 74, Font = new Font("Segoe UI", 11), AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, BackColor = EditorUi.Field, ForeColor = Color.White, BorderStyle = BorderStyle.FixedSingle };
            box.TextChanged += (_, _) => { if (!_filling) Set(O with { Text = box.Text.Replace("\r\n", "\n") }, "text"); };
            _refresh.Add(() => { var text = O.Text.Replace("\n", "\r\n"); if (box.Text != text) box.Text = text; });
            _rows.Controls.Add(box);
            var fonts = FontNames();
            Choice("Font", fonts, () => Array.IndexOf(fonts, O.Font), i => Set(O with { Font = fonts[i] }));
            Slider("Size", 0.02, 0.4, 0.07, v => $"{v * 100:0.0} %", () => O.Size, v => Set(O with { Size = v }, "size"));
            ColourButton("Text colour", () => O.Colour, c => Set(O with { Colour = c }));
            ColourButton("Background colour", () => O.Box, c => Set(O with { Box = Color.FromArgb(200, c) }));
            Buttons(("No background", () => Set(O with { Box = Color.Transparent })), ("Outline on / off", () => Set(O with { Outline = !O.Outline })), ("Bold on / off", () => Set(O with { Bold = !O.Bold })));
            string[] sides = { "Left", "Middle", "Right" };
            Choice("Lines", sides, () => (int)O.Align, i => Set(O with { Align = (StringAlignment)i }));
            Slider("Line width", 0.1, 1, 0.9, Percent, () => O.Width, v => Set(O with { Width = v }, "width"));
            string[] motions = { "None", "Slide in", "Credits (from bottom to top)" };
            Choice("Movement", motions, () => (int)O.Motion, i => Set(O with { Motion = (TextMotion)i }));
        }
        else if (kind == OverlayKind.Blur)
        {
            Heading("Blurred area");
            Note("Put it over a password, face or number. In the picture: drag it to move it, drag the orange corner to change its size.");
            Slider("Width", 0.01, 1, 0.25, Percent, () => O.Width, v => Set(O with { Width = v }, "width"));
            Slider("Height", 0.01, 1, 0.15, Percent, () => O.Height, v => Set(O with { Height = v }, "height"));
            Slider("Strength", 0, 1, 0.5, Percent, () => O.Strength, v => Set(O with { Strength = v }, "strength"));
            Tick("Squares instead of blur", () => O.Squares, v => Set(O with { Squares = v }));
            Note("It stays in one place. If what you hide moves: split the bar on the time line with ✂ Split and move each part to its place.");
        }
        else
        {
            Heading(kind == OverlayKind.Shape ? "Sticker" : kind == OverlayKind.Image ? "Picture / logo" : "Video on top");
            Slider(O.CanStretch ? "Width" : "Size", 0.02, 1, 0.3, Percent, () => O.Width, v => Set(O with { Width = v }, "width"));
            if (O.CanStretch) Slider("Height", 0.005, 1, 0.2, Percent, () => O.Height, v => Set(O with { Height = v }, "height"));
            if (kind == OverlayKind.Shape)
            {
                var shapes = Enum.GetValues<ShapeKind>().Select(EditorTemplates.NameOf).ToArray();
                Choice("Shape", shapes, () => (int)O.Shape, i => BeginInvoke(() => Set(O with { Shape = (ShapeKind)i, Height = EditorTemplates.Sticker((ShapeKind)i).Height })));
                ColourButton("Colour", () => O.Colour, c => Set(O with { Colour = c }));
            }
            if (kind is OverlayKind.Video or OverlayKind.Image)
            {
                Heading("Shape");
                var tiles = new FlowLayoutPanel { Width = RowWidth + 6, Height = 66, Margin = Padding.Empty };
                foreach (var mask in Enum.GetValues<OverlayMask>())
                {
                    var tile = new MaskTile(mask) { Size = new Size(54, 58), Margin = new Padding(2), Font = new Font("Segoe UI", 7.5f) };
                    tile.Click += (_, _) => Set(O with { Mask = mask });
                    _refresh.Add(() => tile.Chosen = O.Mask == mask);
                    tiles.Controls.Add(tile);
                }
                _rows.Controls.Add(tiles);
                Slider("Border", 0, 0.04, 0, v => v <= 0 ? "off" : $"{v * 100:0.0} %", () => O.Border, v => Set(O with { Border = v < 0.0008 ? 0 : v }, "border"));
                ColourButton("Border colour", () => O.BorderColour, c => Set(O with { BorderColour = c, Border = O.Border > 0 ? O.Border : 0.008 }));
                Tick("Shadow", () => O.Shadow, v => Set(O with { Shadow = v }));
            }
            if (kind == OverlayKind.Video) Slider("Volume", 0, 2, 1, Percent, () => O.Volume, v => Set(O with { Volume = v }, "volume"));
        }
        if (kind != OverlayKind.Blur)
        {
            Slider("Opacity", 0.05, 1, 1, Percent, () => O.Opacity, v => Set(O with { Opacity = v }, "opacity"));
            Slider("Fade in", 0, 3, 0, Sec, () => O.FadeIn, v => Set(O with { FadeIn = v }, "fadein"));
            Slider("Fade out", 0, 3, 0, Sec, () => O.FadeOut, v => Set(O with { FadeOut = v }, "fadeout"));
        }
        Heading("Place");
        var grid = new TableLayoutPanel { ColumnCount = 3, RowCount = 3, Width = 150, Height = 84, Margin = new Padding(3) };
        for (int i = 0; i < 9; i++)
        {
            int column = i % 3, row = i / 3;
            var b = EditorUi.Button("", () =>
            {
                double half = Math.Min(0.5, (O.Kind == OverlayKind.Text ? 0.3 : O.Width) / 2 + 0.02);
                Set(O with { X = column == 0 ? half : column == 1 ? 0.5 : 1 - half, Y = new[] { 0.12, 0.5, 0.88 }[row] });
            }, 44);
            b.Height = 24;
            b.Margin = new Padding(2);
            grid.Controls.Add(b, column, row);
        }
        _rows.Controls.Add(grid);
        Note("Or drag it in the picture; the orange corner changes its size.");
        Buttons(("Show for the whole video", () => Set(O with { Start = 0, Length = Math.Max(0.1, _project.Length) })), ("Delete", () => _project.RemoveItem(_pick.Id)));
    }

    private static string[]? _fonts;
    private static string[] FontNames() => _fonts ??= new System.Drawing.Text.InstalledFontCollection().Families.Select(f => f.Name).Where(n => n.Length > 0).ToArray();

    // --------------------------------------------------------------- sound

    private Sound S => _project.State.Sounds.Find(s => s.Id == _pick.Id) ?? new Sound();

    private void SoundPage()
    {
        Heading(S.Kind == SoundKind.Music ? "Background music" : S.Kind == SoundKind.Voice ? "Voiceover" : S.Kind == SoundKind.Extra ? "Audio file" : "Detached audio");
        Note(Path.GetFileName(S.File));
        Slider("Volume", 0, 2, 1, Percent, () => S.Volume, v => Set(S with { Volume = v }, "volume"));
        Slider("Fade in", 0, 8, 0, Sec, () => S.FadeIn, v => Set(S with { FadeIn = v }, "fadein"));
        Slider("Fade out", 0, 8, 0, Sec, () => S.FadeOut, v => Set(S with { FadeOut = v }, "fadeout"));
        if (S.Kind == SoundKind.Music)
        {
            Tick("Quieter while somebody speaks", () => S.Duck, v => Set(S with { Duck = v }));
            Tick("Repeat until the end of the bar", () => S.Loop, v => Set(S with { Loop = v, Length = v ? S.Length : Math.Min(S.Length, S.FileLength - S.In) }));
            Buttons(("As long as the video", () => Set(S with { Start = 0, Loop = S.Loop || S.FileLength < _project.Length, Length = Math.Max(0.1, _project.Length) })), ("Delete", () => _project.RemoveItem(_pick.Id)));
        }
        else
        {
            Tick("✨ Clear voice (no noise, fuller sound)", () => S.Denoise, v => Set(S with { Denoise = v }));
            Buttons(("Delete", () => _project.RemoveItem(_pick.Id)));
        }
    }
}

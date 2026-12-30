using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// On-screen drawing for tutorials: pen, highlight marker, line, arrow, box,
/// oval, text and eraser. The drawings are part of the recording; the tool
/// bar is not. "Mouse" lets clicks through to the app below while the
/// drawings stay visible. Esc or Exit closes.
/// </summary>
public sealed class DrawOverlay : LayeredSurface
{
    private readonly DrawBoard _board;
    private readonly DrawPalette _palette;
    private bool _drawing, _mouseMode;

    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr window, int index, int value);

    public DrawOverlay()
    {
        var screen = Screen.FromPoint(Cursor.Position);
        Bounds = screen.Bounds;
        Text = "ApnaRecorder drawing";
        CreateSurface(screen.Bounds.Size);
        _board = new DrawBoard(Surface);
        _palette = new DrawPalette(_board)
        {
            Location = new Point(screen.WorkingArea.Left + 16, screen.WorkingArea.Top + 16)
        };
        _palette.ToolChosen += tool => { Present(_board.Finish()); _board.Tool = tool; SetMouseMode(false); };
        _palette.MouseModeChosen += () => SetMouseMode(true);
        _palette.UndoClicked += () => Present(_board.Undo());
        _palette.ClearClicked += () => Present(_board.Clear());
        _palette.ExitClicked += Close;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PresentAll();
        _palette.Show(this); // owned by this window, so it always stays above it
        SetMouseMode(false);
    }

    private void SetMouseMode(bool on)
    {
        _mouseMode = on;
        const int ExStyle = -20, Transparent = 0x20;
        int style = GetWindowLong(Handle, ExStyle);
        SetWindowLong(Handle, ExStyle, on ? style | Transparent : style & ~Transparent);
        Cursor = _board.Tool == DrawTool.Text ? Cursors.IBeam : Cursors.Cross;
        _palette.ShowActive(on ? null : _board.Tool);
        if (!on) Activate(); // needed for typing text and for Esc
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left || _mouseMode) return;
        _drawing = true;
        Present(_board.Begin(e.Location));
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (_drawing) Present(_board.MoveTo(e.Location));
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (!_drawing || e.Button != MouseButtons.Left) return;
        _drawing = false;
        Present(_board.EndStroke());
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            if (_board.IsTyping) Present(_board.Finish());
            else Close();
        }
        else if (e.KeyCode == Keys.Enter && _board.IsTyping)
            Present(e.Shift ? _board.Type('\n') : _board.Finish());
        else if (e.KeyCode == Keys.Z && e.Control) Present(_board.Undo());
        else return;
        e.Handled = e.SuppressKeyPress = true;
    }

    protected override void OnKeyPress(KeyPressEventArgs e) => Present(_board.Type(e.KeyChar));

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _palette.Dispose();
        _board.Dispose();
    }
}

/// <summary>Tool bar for <see cref="DrawOverlay"/>. Not visible in the recording. Drag it by its empty parts.</summary>
public sealed class DrawPalette : Form
{
    private readonly DrawBoard _board;
    private readonly Dictionary<DrawTool, Button> _tools = new();
    private readonly List<Button> _colours = new(), _sizes = new();
    private Button _mouse = null!;

    public event Action<DrawTool>? ToolChosen;
    public event Action? MouseModeChosen, UndoClicked, ClearClicked, ExitClicked;

    private static readonly Color Back = Color.FromArgb(28, 28, 32), Normal = Color.FromArgb(45, 45, 50),
        Active = Color.FromArgb(20, 120, 215);

    [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    public DrawPalette(DrawBoard board)
    {
        _board = board;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Back;
        AutoScaleMode = AutoScaleMode.None;

        int x = 14;
        const int top = 6, height = 32;
        Button Add(string text, int width, Action click)
        {
            var b = new Button
            {
                Text = text, Bounds = new Rectangle(x, top, width, height), FlatStyle = FlatStyle.Flat,
                BackColor = Normal, ForeColor = Color.White, Font = new Font("Segoe UI", 9, FontStyle.Bold),
                TabStop = false
            };
            b.FlatAppearance.BorderSize = 0;
            b.Click += (_, _) => click();
            Controls.Add(b);
            x += width + 3;
            return b;
        }

        _mouse = Add("Mouse", 54, () => MouseModeChosen?.Invoke());
        x += 8;
        foreach (var (tool, width) in new[] { (DrawTool.Pen, 40), (DrawTool.Marker, 58), (DrawTool.Line, 42), (DrawTool.Arrow, 52),
                                              (DrawTool.Box, 40), (DrawTool.Oval, 44), (DrawTool.Text, 44), (DrawTool.Eraser, 56) })
            _tools[tool] = Add(tool.ToString(), width, () => ToolChosen?.Invoke(tool));
        x += 8;
        for (int i = 1; i <= 4; i++)
        {
            int size = i;
            var b = Add("", 30, () => { _board.Thickness = size; ShowChoices(); });
            b.Paint += (_, e) =>
            {
                float d = 3 + size * 4;
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                e.Graphics.FillEllipse(Brushes.White, (b.Width - d) / 2, (b.Height - d) / 2, d, d);
            };
            _sizes.Add(b);
        }
        x += 8;
        foreach (var colour in new[] { Color.Red, Color.Orange, Color.Yellow, Color.LimeGreen, Color.DeepSkyBlue, Color.White, Color.Black })
        {
            var b = Add("", 26, () => { _board.Color = colour; ShowChoices(); });
            b.BackColor = b.FlatAppearance.MouseOverBackColor = b.FlatAppearance.MouseDownBackColor = colour;
            _colours.Add(b);
        }
        x += 8;
        Add("Undo", 48, () => UndoClicked?.Invoke());
        Add("Clear", 48, () => ClearClicked?.Invoke());
        Add("Exit", 44, () => ExitClicked?.Invoke()).BackColor = Color.FromArgb(180, 30, 30);
        ClientSize = new Size(x + 11, top * 2 + height);

        Point dragStart = Point.Empty;
        MouseDown += (_, e) => dragStart = e.Location;
        MouseMove += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) Location = new Point(Left + e.X - dragStart.X, Top + e.Y - dragStart.Y);
        };
        ShowActive(board.Tool);
    }

    /// <summary>Marks the active tool; null = mouse mode.</summary>
    public void ShowActive(DrawTool? active)
    {
        _mouse.BackColor = active == null ? Active : Normal;
        foreach (var (tool, button) in _tools) button.BackColor = tool == active ? Active : Normal;
        ShowChoices();
    }

    private void ShowChoices()
    {
        for (int i = 0; i < _sizes.Count; i++) _sizes[i].BackColor = _board.Thickness == i + 1 ? Active : Normal;
        foreach (var b in _colours)
        {
            b.FlatAppearance.BorderSize = b.BackColor.ToArgb() == _board.Color.ToArgb() ? 3 : 0;
            b.FlatAppearance.BorderColor = b.BackColor.ToArgb() == Color.White.ToArgb() ? Active : Color.White;
        }
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 | 0x80; // WS_EX_NOACTIVATE: typing goes on in the drawing | WS_EX_TOOLWINDOW
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowDisplayAffinity(Handle, 0x11); // visible to the user, not in the recording
    }
}

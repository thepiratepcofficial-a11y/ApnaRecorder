using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>
/// On-screen drawing for tutorials: pen, highlight marker, line, arrow, box,
/// oval, text and eraser. The drawings are part of the recording; the tool
/// bar is not. "Mouse" lets clicks through to the app below while the
/// drawings stay visible. Only Exit (or Draw in the side panel) closes it; Esc changes to "Mouse".
/// It covers all monitors and stays in front of every program.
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
        Bounds = SystemInformation.VirtualScreen;
        Text = "ApnaRecorder drawing";
        CreateSurface(Size);
        _board = new DrawBoard(Surface);
        _palette = new DrawPalette(_board);
        _palette.PlaceOn(screen);
        _palette.ToolChosen += tool => { Present(_board.Finish()); _board.Tool = tool; SetMouseMode(false); };
        _palette.MouseModeChosen += () => SetMouseMode(true);
        _palette.UndoClicked += () => Present(_board.Undo());
        _palette.ClearClicked += () => Present(_board.Clear());
        _palette.ExitClicked += Close;
        _front.Tick += (_, _) => FloatingPanel.KeepInFront();
        _front.Start();
    }

    private readonly System.Windows.Forms.Timer _front = new() { Interval = 800 };

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x2E0) return; // WM_DPICHANGED: the size is that of the monitors, whatever their scaling
        base.WndProc(ref m);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PresentAll();
        SetMouseMode(false);
        _palette.Show(this); // owned by this window, so it always stays above it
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
            else SetMouseMode(true); // closing by accident would take the tools and the drawing away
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
        _front.Dispose();
        _palette.Dispose();
        _board.Dispose();
    }
}

/// <summary>Tool bar for <see cref="DrawOverlay"/>. Not visible in the recording. Drag it by its empty parts.</summary>
public sealed class DrawPalette : FloatingPanel
{
    private readonly DrawBoard _board;
    private DrawTool? _active;
    private readonly float _width;
    private const float Top100 = 6, Height100 = 34;

    public event Action<DrawTool>? ToolChosen;
    public event Action? MouseModeChosen, UndoClicked, ClearClicked, ExitClicked;

    protected override SizeF DesignSize => new(_width, Top100 * 2 + Height100);
    protected override Point Home(Rectangle area, Size size, int margin) => new(area.Left + margin, area.Top + margin);

    public DrawPalette(DrawBoard board)
    {
        _board = board;
        _active = board.Tool;
        float x = 16; // free space on the left to drag it

        PanelButton Add(string text, float width, Action click, Func<Color>? back = null)
        {
            var b = new PanelButton
            {
                Bounds = new RectangleF(x, Top100, width, Height100), Click = click,
                Draw = (g, r) => { if (text.Length > 0) DrawText(g, text, r, 12.5f, Color.White); }
            };
            if (back != null) b.Back = back;
            Buttons.Add(b);
            x += width + 3;
            return b;
        }

        Add("Mouse", 54, () => MouseModeChosen?.Invoke(), () => _active == null ? Active : Normal);
        x += 8;
        foreach (var (tool, width) in new[] { (DrawTool.Pen, 40f), (DrawTool.Marker, 58f), (DrawTool.Line, 42f), (DrawTool.Arrow, 52f),
                                              (DrawTool.Box, 40f), (DrawTool.Oval, 44f), (DrawTool.Text, 44f), (DrawTool.Eraser, 56f) })
            Add(tool.ToString(), width, () => ToolChosen?.Invoke(tool), () => _active == tool ? Active : Normal);
        x += 8;
        for (int i = 1; i <= 4; i++)
        {
            int size = i;
            var b = Add("", 30, () => { _board.Thickness = size; Invalidate(); }, () => _board.Thickness == size ? Active : Normal);
            b.Draw = (g, r) =>
            {
                float d = 3 + size * 4;
                g.FillEllipse(Brushes.White, r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            };
        }
        x += 8;
        foreach (var colour in new[] { Color.Red, Color.Orange, Color.Yellow, Color.LimeGreen, Color.DeepSkyBlue, Color.White, Color.Black })
        {
            var b = Add("", 26, () => { _board.Color = colour; Invalidate(); }, () => colour);
            b.Border = () => _board.Color.ToArgb() != colour.ToArgb() ? null : colour == Color.White ? Active : Color.White;
        }
        x += 8;
        Add("Undo", 48, () => UndoClicked?.Invoke());
        Add("Clear", 48, () => ClearClicked?.Invoke());
        Add("Exit", 44, () => ExitClicked?.Invoke(), () => Danger);
        _width = x + 13;
    }

    /// <summary>Marks the active tool; null = mouse mode.</summary>
    public void ShowActive(DrawTool? active)
    {
        _active = active;
        Invalidate();
    }
}

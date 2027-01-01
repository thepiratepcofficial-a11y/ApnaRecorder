namespace ApnaRecorder;

/// <summary>
/// A short message while recording. Windows notifications appear in the bottom right corner, behind
/// the live webcam picture, and end up in the video. This one is at the top and is not recorded.
/// </summary>
public sealed class NotePanel : FloatingPanel
{
    private const float TextWidth = 380, Pixels = 13;
    private readonly string _text;
    private readonly SizeF _size;
    private readonly System.Windows.Forms.Timer _close = new();

    protected override SizeF DesignSize => _size;
    protected override bool MayBeSeen => false;
    protected override Point Home(Rectangle area, Size size, int margin) => new(area.Left + (area.Width - size.Width) / 2, area.Top + margin);

    public NotePanel(string text, int milliseconds = 7000)
    {
        _text = text;
        using (var bitmap = new Bitmap(1, 1))
        using (var g = Graphics.FromImage(bitmap))
        using (var font = MakeFont())
            _size = new SizeF(TextWidth + 58, Math.Max(34, g.MeasureString(text, font, (int)TextWidth).Height + 18));
        Buttons.Add(new PanelButton
        {
            Bounds = new RectangleF(_size.Width - 32, 6, 24, 22), Click = Close,
            Draw = (g, r) => DrawText(g, "x", r, 13, Color.White)
        });
        _close.Interval = milliseconds;
        _close.Tick += (_, _) => Close();
        _close.Start();
    }

    private static Font MakeFont() => new("Segoe UI", Pixels, GraphicsUnit.Pixel);

    protected override void DrawBackground(Graphics g)
    {
        using var font = MakeFont();
        g.DrawString(_text, font, Brushes.White, new RectangleF(12, 9, TextWidth, _size.Height));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _close.Dispose();
        base.Dispose(disposing);
    }
}

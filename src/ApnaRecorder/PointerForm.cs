using System.Drawing.Drawing2D;

namespace ApnaRecorder;

/// <summary>Choose shape, colour and size of the mouse pointer in the video, with a picture of the result.</summary>
public sealed class PointerForm : Form
{
    private static readonly (PointerShape Shape, string Name)[] Shapes =
    {
        (PointerShape.Windows, "Windows"), (PointerShape.Arrow, "Arrow"), (PointerShape.Hand, "Hand"), (PointerShape.Spotlight, "Arrow + light"), (PointerShape.Dot, "Dot"),
        (PointerShape.Ring, "Ring"), (PointerShape.Cross, "Cross"), (PointerShape.Target, "Target"), (PointerShape.OwnPicture, "Own picture...")
    };
    private static readonly Color[] Colours =
        { Color.White, Color.Black, Color.FromArgb(230, 40, 40), Color.FromArgb(255, 140, 0), Color.Gold, Color.LimeGreen, Color.FromArgb(30, 144, 255), Color.FromArgb(160, 70, 220), Color.HotPink };

    private readonly List<Tile> _tiles = new();
    private readonly List<Button> _colours = new();
    private readonly TrackBar _size = new() { Minimum = 50, Maximum = 400, TickFrequency = 50, SmallChange = 10, LargeChange = 50, Width = 330 };
    private readonly Label _sizeText = new() { AutoSize = true };
    private readonly CheckBox _middle = new() { Text = "The middle of my picture is the mouse point", AutoSize = true, Visible = false };
    private readonly Panel _preview;

    public PointerLook Look { get; private set; }

    public PointerForm(PointerLook look)
    {
        Look = look;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Mouse pointer in the video";
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(245, 246, 248);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(620, 500);

        Label Heading(string text, int y) { var l = new Label { Text = text, Font = new Font("Segoe UI", 11, FontStyle.Bold), AutoSize = true, Location = new Point(16, y) }; Controls.Add(l); return l; }
        Heading("Shape", 12);
        for (int i = 0; i < Shapes.Length; i++)
        {
            var (shape, name) = Shapes[i];
            var tile = new Tile(shape, name) { Location = new Point(16 + i % 5 * 118, 40 + i / 5 * 86), Size = new Size(112, 80) };
            tile.Click += (_, _) => Choose(shape);
            _tiles.Add(tile);
            Controls.Add(tile);
        }
        Heading("Colour", 216);
        for (int i = 0; i <= Colours.Length; i++)
        {
            bool other = i == Colours.Length;
            var b = new Button { Location = new Point(16 + i * 34, 244), Size = new Size(other ? 84 : 30, 30), FlatStyle = FlatStyle.Flat, Text = other ? "Other..." : "", BackColor = other ? Color.White : Colours[i], AccessibleName = other ? "Other colour" : Colours[i].Name };
            int index = i;
            b.Click += (_, _) =>
            {
                if (index < Colours.Length) { Change(Look with { Colour = Colours[index] }); return; }
                using var dialog = new ColorDialog { Color = Look.Colour, FullOpen = true };
                if (dialog.ShowDialog(this) == DialogResult.OK) Change(Look with { Colour = dialog.Color });
            };
            _colours.Add(b);
            Controls.Add(b);
        }
        Heading("Size", 290);
        _size.Location = new Point(12, 318);
        _sizeText.Location = new Point(350, 322);
        _size.Scroll += (_, _) => Change(Look with { Percent = _size.Value / 10 * 10 });
        _middle.Location = new Point(16, 366);
        _middle.CheckedChanged += (_, _) => Change(Look with { PointInMiddle = _middle.Checked });
        Controls.AddRange(new Control[] { _size, _sizeText, _middle });

        _preview = new DoubleBufferedPanel { Location = new Point(424, 216), Size = new Size(180, 176) };
        _preview.Paint += PaintPreview;
        Controls.Add(_preview);
        Controls.Add(new Label
        {
            Text = "The pointer looks like this in the whole video, also when you cut, crop or split it later. On the screen your normal pointer stays.",
            Location = new Point(16, 400), Size = new Size(590, 42), ForeColor = Color.FromArgb(90, 92, 100), Font = new Font("Segoe UI", 9)
        });
        var ok = new Button { Text = "Use this pointer", DialogResult = DialogResult.OK, Location = new Point(360, 452), Size = new Size(140, 34), FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(20, 140, 70), ForeColor = Color.White };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(510, 452), Size = new Size(94, 34), FlatStyle = FlatStyle.Flat, BackColor = Color.White };
        Controls.AddRange(new Control[] { ok, cancel });
        AcceptButton = ok;
        CancelButton = cancel;
        Change(look);
    }

    private void Choose(PointerShape shape)
    {
        if (shape != PointerShape.OwnPicture) { Change(Look with { Shape = shape }); return; }
        using var dialog = new OpenFileDialog { Title = "Picture for the mouse pointer (PNG with transparent background is best)", Filter = "Pictures|*.png;*.gif;*.bmp;*.jpg;*.jpeg;*.ico" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try { using var test = Pointers.Render(new PointerLook(PointerShape.OwnPicture, Color.Red, 100, dialog.FileName), 32).Picture; }
        catch { MessageBox.Show(this, "This picture could not be opened.", "ApnaRecorder"); return; }
        Change(Look with { Shape = shape, File = dialog.FileName });
    }

    private void Change(PointerLook look)
    {
        Look = look;
        foreach (var t in _tiles) t.Set(t.Shape == look.Shape, look);
        bool coloured = look.Shape is not (PointerShape.Windows or PointerShape.OwnPicture);
        for (int i = 0; i < _colours.Count; i++)
        {
            _colours[i].Enabled = coloured;
            bool chosen = coloured && i < Colours.Length && Colours[i].ToArgb() == look.Colour.ToArgb();
            _colours[i].FlatAppearance.BorderColor = chosen ? Color.FromArgb(24, 24, 28) : Color.FromArgb(200, 203, 210);
            _colours[i].FlatAppearance.BorderSize = chosen ? 3 : 1;
        }
        _size.Value = Math.Clamp(look.Percent, _size.Minimum, _size.Maximum);
        _sizeText.Text = look.Percent + " %";
        _middle.Visible = look.Shape == PointerShape.OwnPicture;
        _middle.Checked = look.PointInMiddle;
        _preview.Invalidate();
    }

    private void PaintPreview(object? sender, PaintEventArgs e)
    {
        var g = e.Graphics;
        int w = _preview.Width, h = _preview.Height;
        g.Clear(Color.White);
        using (var half = new SolidBrush(Color.FromArgb(45, 50, 60))) g.FillRectangle(half, w / 2, 0, w / 2 + 1, h);
        using (var grey = new Pen(Color.FromArgb(200, 203, 210))) g.DrawRectangle(grey, 0, 0, w - 1, h - 1);
        DrawPointer(g, Look, new Point(w / 2, h / 2), 32 * DeviceDpi / 96.0 * Look.Percent / 100);
    }

    /// <param name="at">Place of the mouse point.</param>
    private static void DrawPointer(Graphics g, PointerLook look, Point at, double size)
    {
        if (look.Shape == PointerShape.Windows)
        {
            Cursors.Default.DrawStretched(g, new Rectangle(at.X - (int)size / 4, at.Y - (int)size / 4, (int)size, (int)size));
            return;
        }
        try
        {
            var (picture, point) = Pointers.Render(look, size);
            using (picture) g.DrawImage(picture, new Rectangle(at.X - point.X, at.Y - point.Y, picture.Width, picture.Height));
        }
        catch { TextRenderer.DrawText(g, "picture not found", SystemFonts.DefaultFont, new Point(4, 4), Color.Red); }
    }

    private sealed class DoubleBufferedPanel : Panel { public DoubleBufferedPanel() => DoubleBuffered = true; }

    private sealed class Tile : Control
    {
        private readonly string _name;
        private bool _chosen;
        private PointerLook _look = PointerLook.Windows;
        public PointerShape Shape { get; }

        public Tile(PointerShape shape, string name)
        {
            (Shape, _name) = (shape, name);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Cursor = Cursors.Hand;
            AccessibleName = name;
        }

        public void Set(bool chosen, PointerLook look) { (_chosen, _look) = (chosen, look with { Shape = Shape }); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(_chosen ? Color.FromArgb(220, 235, 252) : Color.FromArgb(226, 228, 233));
            float dpi = DeviceDpi / 96f;
            double size = 34 * dpi;
            int text = (int)(22 * dpi);
            var middle = new Point(Width / 2, (Height - text) / 2);
            if (Shape is PointerShape.Arrow or PointerShape.Hand) middle.Offset((int)(-size / 3.4), (int)(-size / 2));
            else if (Shape == PointerShape.Windows) middle.Offset((int)(-size / 8), (int)(-size / 5));
            else if (Shape == PointerShape.Spotlight) size *= 0.8;
            if (Shape == PointerShape.OwnPicture && _look.File.Length == 0)
                using (var plus = new Pen(Color.FromArgb(110, 112, 120), 3 * dpi))
                {
                    g.DrawLine(plus, middle.X - 12 * dpi, middle.Y, middle.X + 12 * dpi, middle.Y);
                    g.DrawLine(plus, middle.X, middle.Y - 12 * dpi, middle.X, middle.Y + 12 * dpi);
                }
            else
            {
                if (Shape == PointerShape.OwnPicture && !_look.PointInMiddle) middle.Offset((int)(-size / 1.6), (int)(-size / 1.6));
                DrawPointer(g, _look, middle, size);
            }
            TextRenderer.DrawText(g, _name, Font, new Rectangle(0, Height - text, Width, text), Color.FromArgb(24, 24, 28), TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            using var pen = new Pen(_chosen ? Color.FromArgb(40, 130, 220) : Color.FromArgb(200, 203, 210), _chosen ? 3 : 1);
            g.DrawRectangle(pen, 1, 1, Width - 3, Height - 3);
        }
    }
}

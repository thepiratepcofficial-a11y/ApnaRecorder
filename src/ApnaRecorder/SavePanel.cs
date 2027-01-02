using System.Diagnostics;

namespace ApnaRecorder;

/// <summary>
/// Lies over the window while a video is saved: percent, a bar and the time that is left. Afterwards it says where the video is, with the buttons
/// for what comes next.
/// </summary>
public sealed class SavePanel : Panel
{
    private readonly FlatButton _play, _edit, _folder, _close, _goOn;
    private readonly bool _dark;
    private string _title = "", _line = "", _small = "";
    private double _part;
    private bool _done;
    public string File { get; private set; } = "";
    public bool IsDone => _done && Visible;
    public event Action? PlayClicked, EditClicked, Closed;

    /// <param name="inEditor">In the colours of the editor, and without "Edit this video".</param>
    public SavePanel(bool inEditor = false)
    {
        _dark = inEditor;
        Visible = false;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        FlatButton Button(string text, string icon, bool main, Action click)
        {
            var b = new FlatButton { Text = text, Icon = icon, Look = inEditor ? main ? ButtonLook.DarkGo : ButtonLook.Dark : main ? ButtonLook.Main : ButtonLook.Normal, Font = new Font("Segoe UI", 10.5f), Visible = false };
            b.Click += (_, _) => click();
            Controls.Add(b);
            return b;
        }
        _play = Button("Play", "play", true, () => PlayClicked?.Invoke());
        _folder = Button("Open video folder", "folder", false, () => ShowInFolder(File));
        _edit = Button("Edit this video", "edit", false, () => EditClicked?.Invoke());
        _close = Button("Close", "", false, () => { Visible = false; Closed?.Invoke(); });
        _goOn = Button("Go on editing", "edit", false, () => { Visible = false; Closed?.Invoke(); });
    }

    /// <summary>Opens the folder with this file chosen in it.</summary>
    public static void ShowInFolder(string file)
    {
        try
        {
            if (System.IO.File.Exists(file)) Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            else Process.Start(new ProcessStartInfo(Path.GetDirectoryName(file) ?? file) { UseShellExecute = true });
        }
        catch { /* the folder is gone */ }
    }

    public void Begin(string title = "Saving your video")
    {
        (_title, _line, _small, _part, _done) = (title, "", _dark ? "" : "Finishing the recording", 0, false);
        PerformLayout();
        foreach (var b in new[] { _play, _edit, _folder, _close }) b.Visible = false;
        _goOn.Visible = _dark;
        Visible = true;
        BringToFront();
        Invalidate();
    }

    public void Progress(SaveState state)
    {
        if (_done) return;
        _part = Math.Max(_part, state.Part);
        _line = state.SecondsLeft < 0 ? "" : TimeLeft(state.SecondsLeft);
        if (state.Step.Length > 0) _small = state.Step;
        Invalidate();
    }

    public static string TimeLeft(double seconds) => seconds < 4 ? "Nearly done" : seconds < 55 ? $"About {Math.Ceiling(seconds / 5) * 5:0} seconds left"
        : seconds < 100 ? "About 1 and a half minutes left" : $"About {Math.Ceiling(seconds / 60):0} minutes left";

    public int Percent => (int)(_part * 100);

    public void Done(string file, string details)
    {
        (File, _title, _line, _small, _part, _done) = (file, "Video saved", Path.GetFileName(file), details, 1, true);
        _play.Visible = _folder.Visible = _close.Visible = true;
        _edit.Visible = !_dark;
        _goOn.Visible = false;
        Visible = true;
        BringToFront();
        PerformLayout();
        Invalidate();
        _play.Focus();
    }

    private Rectangle Card
    {
        get
        {
            int w = Math.Min(Width - this.Dpi(32), this.Dpi(660)), h = Math.Min(Height - this.Dpi(24), this.Dpi(360));
            return new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
        }
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_goOn == null || Width < 50) return;
        // In one row, or in two when the window is small. The text of a button is never cut.
        var card = Card;
        var buttons = new[] { _play, _edit, _folder, _close }.Where(b => b != _edit || !_dark).ToList();
        if (!_done) buttons = new List<FlatButton> { _goOn };
        int gap = this.Dpi(10), high = this.Dpi(42), room = card.Width - this.Dpi(32);
        var rows = new List<List<FlatButton>> { new() };
        foreach (var b in buttons)
        {
            if (rows[^1].Count > 0 && rows[^1].Sum(x => x.Wanted() + gap) + b.Wanted() > room) rows.Add(new());
            rows[^1].Add(b);
        }
        int y = card.Bottom - this.Dpi(24) - rows.Count * (high + gap) + gap;
        foreach (var row in rows)
        {
            int x = card.X + (card.Width - row.Sum(b => b.Wanted()) - gap * (row.Count - 1)) / 2;
            foreach (var b in row) { b.SetBounds(x, y, b.Wanted(), high); x += b.Width + gap; }
            y += high + gap;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var (back, card, ink, soft, edge, on, track) = _dark ? (EditorUi.Back, EditorUi.Card, EditorUi.Text, EditorUi.Dim, EditorUi.Field, EditorUi.Accent, EditorUi.Field)
            : (Ui.Back, Ui.Card, Ui.Ink, Ui.Soft, Ui.Edge, Ui.On, Ui.Edge);
        g.Clear(back);
        var r = Card;
        Ui.Box(g, r, this.Dpi(10), card, edge);
        using var title = new Font("Segoe UI", 16, FontStyle.Bold);
        using var big = new Font("Segoe UI", 44, FontStyle.Bold);
        using var normal = new Font("Segoe UI", 11);
        using var small = new Font("Segoe UI", 10);
        const TextFormatFlags Middle = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
        int x = r.X + this.Dpi(24), w = r.Width - this.Dpi(48), y = r.Y + this.Dpi(20);
        if (!_done)
        {
            TextRenderer.DrawText(g, _title, title, new Rectangle(x, y, w, this.Dpi(34)), ink, Middle | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, Percent + " %", big, new Rectangle(x, y + this.Dpi(44), w, this.Dpi(88)), on, Middle | TextFormatFlags.SingleLine);
            var bar = new Rectangle(x, y + this.Dpi(146), w, this.Dpi(14));
            Ui.Box(g, bar, this.Dpi(7), track, Color.Transparent);
            if (_part > 0.005) Ui.Box(g, new Rectangle(bar.X, bar.Y, Math.Max(bar.Height, (int)(bar.Width * _part)), bar.Height), this.Dpi(7), on, Color.Transparent);
            TextRenderer.DrawText(g, _line, normal, new Rectangle(x, y + this.Dpi(172), w, this.Dpi(28)), ink, Middle | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, _small, small, new Rectangle(x, y + this.Dpi(200), w, this.Dpi(24)), soft, Middle | TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, _dark ? "You can go on editing. Saving continues at the bottom of the window." : "You can use other programs meanwhile. Please leave ApnaRecorder open.", small, new Rectangle(x, y + this.Dpi(_dark ? 226 : 238), w, this.Dpi(46)), soft, Middle | TextFormatFlags.WordBreak);
            return;
        }
        int size = this.Dpi(56);
        var ring = new Rectangle(r.X + (r.Width - size) / 2, y + this.Dpi(4), size, size);
        Ui.Box(g, ring, size / 2f, on, Color.Transparent);
        Icons.Draw(g, "check", new RectangleF(ring.X + size * 0.2f, ring.Y + size * 0.2f, size * 0.6f, size * 0.6f), _dark ? EditorUi.GoInk : Ui.OnInk, 2.6f);
        TextRenderer.DrawText(g, _title, title, new Rectangle(x, y + this.Dpi(66), w, this.Dpi(34)), ink, Middle | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(g, _line, normal, new Rectangle(x, y + this.Dpi(102), w, this.Dpi(28)), ink, Middle | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        int until = _play.Top < r.Bottom && _play.Top > r.Y ? _play.Top : r.Bottom;
        TextRenderer.DrawText(g, _small, small, new Rectangle(x, y + this.Dpi(132), w, Math.Max(this.Dpi(20), until - y - this.Dpi(140))), soft, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }
}

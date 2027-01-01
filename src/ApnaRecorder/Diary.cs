namespace ApnaRecorder;

/// <summary>
/// Notes what went wrong while the app runs: a window that did not answer, a preview that had to be stopped, a webcam that was started again.
/// The notes stand at the end of "Last recording report". They contain no file names and never leave the PC.
/// </summary>
public static class Diary
{
    private const int MostLines = 200;
    private static readonly List<string> Lines = new();
    private static readonly object Writing = new();

    public static void Add(string text)
    {
        string line = $"{DateTime.Now:HH:mm:ss}  {NoPaths(text)}";
        lock (Lines)
        {
            if (Lines.Count >= MostLines) return;
            Lines.Add(line);
        }
        _ = Task.Run(() => Append(line)); // never lets the window wait for the disk
    }

    /// <summary>At once, because the program is about to end.</summary>
    public static void AddLast(string text) => Append($"{DateTime.Now:HH:mm:ss}  {NoPaths(text)}");

    /// <summary>FFmpeg names files in its messages; those are nobody's business.</summary>
    private static string NoPaths(string text) => System.Text.RegularExpressions.Regex.Replace(text, @"[A-Za-z]:\\[^'""\r\n]*", "(file)");

    private static void Append(string line)
    {
        try
        {
            lock (Writing)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(RecorderEngine.ReportPath)!);
                File.AppendAllText(RecorderEngine.ReportPath, line + Environment.NewLine);
            }
        }
        catch { /* only information */ }
    }

    /// <summary>Everything noted since the app was opened, for a new report.</summary>
    public static string All()
    {
        lock (Lines) return Lines.Count == 0 ? "" : "Notes since the app was opened:" + Environment.NewLine + string.Join(Environment.NewLine, Lines) + Environment.NewLine;
    }

    // ------------------------------------------------ does the window answer?

    private static long _beat;
    private static volatile string _doing = "";
    private static System.Windows.Forms.Timer? _heart;

    /// <summary>What the window is working on, for the note when it stands still.</summary>
    public static string Doing { set => _doing = value; }

    /// <summary>
    /// A timer of the window is the last thing Windows serves, after all clicks. If it does not come for some time, clicks do not
    /// come either, and that is noted with what was being done. Call on the thread of the windows.
    /// </summary>
    public static void WatchWindows()
    {
        if (_heart != null) return;
        _beat = Environment.TickCount64;
        _heart = new System.Windows.Forms.Timer { Interval = 200 };
        _heart.Tick += (_, _) => { Interlocked.Exchange(ref _beat, Environment.TickCount64); _doing = ""; };
        _heart.Start();
        new Thread(() =>
        {
            long last = Environment.TickCount64, since = 0;
            string doing = "";
            bool noted = false;
            while (true)
            {
                Thread.Sleep(250);
                long now = Environment.TickCount64, beat = Interlocked.Read(ref _beat);
                bool slept = now - last > 2000; // the whole PC stood still, for example standby
                last = now;
                if (slept) { Interlocked.Exchange(ref _beat, now); since = 0; noted = false; continue; }
                if (since > 0 && beat > since)
                {
                    Add($"The window did not answer for {(beat - since) / 1000.0:0.0} s{(doing.Length > 0 ? " (" + doing + ")" : "")}");
                    since = 0;
                    noted = false;
                }
                if (now - beat < 1500) continue;
                if (since == 0) (since, doing) = (beat, _doing);
                // Written now: perhaps the user ends the program before it answers again.
                if (!noted && now - beat > 8000) { noted = true; Add($"The window does not answer since {(now - beat) / 1000} s{(doing.Length > 0 ? " (" + doing + ")" : "")}"); }
            }
        }) { IsBackground = true, Name = "Window watch", Priority = ThreadPriority.AboveNormal }.Start();
    }
}

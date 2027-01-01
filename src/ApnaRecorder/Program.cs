namespace ApnaRecorder;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The installer asks with this if Windows lets the program run at all (Smart App Control).
        if (args.Contains("--check"))
        {
            // The build passes a file name too and reads there if the Store package works (docs/MICROSOFT-STORE.md).
            if (args.Length > 1)
            {
                Directory.CreateDirectory(StorePackage.DataFolder);
                File.WriteAllText(Path.Combine(StorePackage.DataFolder, "check.txt"), "ok");
                File.WriteAllLines(args[1], new[] { StorePackage.FamilyName ?? "", StorePackage.DataFolder, Ffmpeg.Locate() ?? "" });
            }
            return 0;
        }

        // Per-monitor DPI awareness: without it, capture rectangles are wrong
        // on scaled displays (125% / 150%) and multi-monitor setups.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        // Clicks come first: the preview and the saving of the editor use every processor core.
        Thread.CurrentThread.Priority = ThreadPriority.AboveNormal;
        // Every running FFmpeg keeps two shared threads waiting for its messages. Without this a 4 core PC has none left while recording
        // with a webcam, gets new ones only every half second, and everything that waits for one pauses.
        ThreadPool.GetMinThreads(out int threads, out int ports);
        ThreadPool.SetMinThreads(Math.Max(threads, 32), ports);
        WatchErrors();
        Diary.WatchWindows();
        Application.Run(new MainForm());
        return 0;
    }

    /// <summary>An unexpected error ends neither a recording nor an edit: it is noted, and the work goes on.</summary>
    private static void WatchErrors()
    {
        bool shown = false;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) =>
        {
            Diary.Add("Error: " + Short(e.Exception));
            // One window is enough, and none while recording: it would be in the video.
            if (shown || Application.OpenForms.OfType<OverlayBar>().Any()) return;
            shown = true;
            MessageBox.Show("Something did not work: " + e.Exception.Message + "\n\nYou can go on working. Details are in \"Last recording report\".",
                "ApnaRecorder", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Diary.AddLast("The app ended: " + (e.ExceptionObject is Exception ex ? Short(ex) : "unknown"));
    }

    private static string Short(Exception ex)
    {
        var text = $"{ex.GetType().Name}: {ex.Message} {ex.StackTrace}".ReplaceLineEndings(" ");
        return text.Length > 900 ? text[..900] : text;
    }
}

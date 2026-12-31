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
        Application.Run(new MainForm());
        return 0;
    }
}

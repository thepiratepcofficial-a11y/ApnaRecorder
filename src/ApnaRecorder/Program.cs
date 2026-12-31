namespace ApnaRecorder;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The installer asks with this if Windows lets the program run at all (Smart App Control).
        if (args.Contains("--check")) return 0;

        // Per-monitor DPI awareness: without it, capture rectangles are wrong
        // on scaled displays (125% / 150%) and multi-monitor setups.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
        return 0;
    }
}

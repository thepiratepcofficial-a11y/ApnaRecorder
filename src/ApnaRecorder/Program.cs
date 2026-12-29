namespace ApnaRecorder;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Per-monitor DPI awareness: without it, capture rectangles are wrong
        // on scaled displays (125% / 150%) and multi-monitor setups.
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}

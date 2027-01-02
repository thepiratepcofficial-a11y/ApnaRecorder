using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace ApnaRecorder;

public enum PcState { Good, Warning, Bad, Info }

public sealed record CheckLine(PcState State, string Name, string Text);

/// <summary>
/// "Check my PC": looks at everything that decides whether recording will be
/// smooth, measures it with a short test recording, and says plainly
/// whether this PC is supported and which settings to use on it.
/// </summary>
public static class SystemCheck
{
    public sealed record Result(PcState Verdict, string Headline, List<CheckLine> Lines,
        int QualityIndex, int FpsIndex, int ResolutionIndex, CaptureMethod BestMethod)
    {
        public string ToText()
        {
            var sb = new StringBuilder("ApnaRecorder " + MainForm.Version + (StorePackage.IsStore ? " (Microsoft Store)" : "") + " - PC check\r\n" + Headline + "\r\n\r\n");
            foreach (var line in Lines) sb.Append($"[{line.State}] {line.Name}: {line.Text}\r\n");
            return sb.ToString();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    /// <param name="settings">Current choices of the user; monitor, folder and encoder are taken from here.</param>
    public static async Task<Result> RunAsync(string? ffmpegPath, RecordingSettings settings,
        int micCount, int speakerCount, int webcamCount, Action<string> status)
    {
        var lines = new List<CheckLine>();
        void Add(PcState state, string name, string text) => lines.Add(new CheckLine(state, name, text));

        // ---- Windows
        status("Checking Windows and hardware...");
        var os = Environment.OSVersion.Version;
        bool windowsOk = os.Major >= 10 && os.Build >= 17763 && Environment.Is64BitOperatingSystem;
        string windows = $"Windows {(os.Build >= 22000 ? "11" : "10")} (build {os.Build}{(Environment.Is64BitOperatingSystem ? "" : ", 32-bit")})";
        Add(windowsOk ? PcState.Good : PcState.Bad, "Windows",
            windowsOk ? windows : windows + " - needs 64-bit Windows 10 version 1809 or newer");
        if (!File.Exists(Path.Combine(Environment.SystemDirectory, "mfplat.dll")))
            Add(PcState.Warning, "Media Feature Pack", "missing (Windows N). Add it in Settings > Optional features.");
        if (ReadLocal(@"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState") is 1)
            Add(PcState.Warning, "Smart App Control", "is on and may block apps that are not signed yet.");

        // ---- processor, memory, load from other programs
        var cpu = (ReadLocal(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString") as string)?.Trim() ?? "unknown";
        int cores = Environment.ProcessorCount;
        Add(cores >= 4 ? PcState.Good : PcState.Warning, "Processor", $"{cpu}, {cores} threads");
        double load = await CpuLoadAsync();
        Add(load < 40 ? PcState.Good : PcState.Warning, "Work by other programs now",
            $"{load:0}% of the processor" + (load < 40 ? "" : " - close browsers, updates and antivirus scans before recording"));
        var memory = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        double ram = 0, free = 0;
        if (GlobalMemoryStatusEx(ref memory)) { ram = memory.TotalPhys / 1073741824.0; free = memory.AvailPhys / 1073741824.0; }
        Add(ram < 3.5 ? PcState.Bad : free < 1 ? PcState.Warning : PcState.Good, "Memory",
            $"{ram:0.#} GB, {free:0.#} GB free" + (free < 1 ? " - close some programs, or Windows will use the slow disk" : ""));

        // ---- graphics
        var cards = SystemInterop.GraphicsCards();
        Add(cards.Count > 0 ? PcState.Good : PcState.Warning, "Graphics",
            cards.Count > 0 ? string.Join(", ", cards) + " (shared memory is fine, a separate card is not needed)" : "only the basic Windows driver - install the Intel/AMD/NVIDIA driver");
        foreach (var driver in GraphicsDrivers()) Add(PcState.Info, "Graphics driver", driver);
        foreach (var screen in Screen.AllScreens)
        {
            int hz = SystemInterop.RefreshRate(screen.DeviceName);
            Add(PcState.Info, screen.Primary ? "Main monitor" : "Monitor",
                $"{screen.Bounds.Width} x {screen.Bounds.Height}" + (hz > 1 ? $", {hz} Hz" : ""));
        }

        // ---- power and disk
        var power = SystemInformation.PowerStatus;
        if (power.PowerLineStatus == PowerLineStatus.Offline)
            Add(PcState.Warning, "Power", "running on battery - connect the charger for smooth recording");
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(settings.OutputFolder))!);
            double gb = drive.AvailableFreeSpace / 1073741824.0;
            Add(gb < 2 ? PcState.Bad : gb < 10 ? PcState.Warning : PcState.Good, "Free space for recordings",
                $"{gb:0} GB on {drive.Name}" + (drive.DriveFormat == "FAT32" ? " (FAT32: files are limited to 4 GB)" : ""));
        }
        catch { Add(PcState.Warning, "Free space for recordings", "the folder could not be checked"); }

        // ---- devices
        Add(speakerCount > 0 ? PcState.Good : PcState.Warning, "System sound",
            speakerCount > 0 ? $"{speakerCount} output(s)" : "no speaker or headphone output found");
        var mic = DeviceHelp.Microphone();
        Add(mic == null && micCount > 0 ? PcState.Good : PcState.Info, "Microphone",
            mic?.Text ?? (micCount > 0 ? $"{micCount} found" : "found, press Detect devices"));
        Add(webcamCount > 0 ? PcState.Good : PcState.Info, "Webcam",
            webcamCount > 0 ? $"{webcamCount} found" : DeviceHelp.Webcam().Text);

        // ---- encoder and a real test recording
        bool hardware = Ffmpeg.IsHardwareEncoder(settings.Encoder);
        if (ffmpegPath == null)
            Add(PcState.Bad, "FFmpeg", "ffmpeg.exe is missing or blocked - install ApnaRecorder again");
        else if (settings.Encoder == null)
            Add(PcState.Bad, "Video encoder", "none works - update the graphics driver");
        else
            Add(hardware ? PcState.Good : PcState.Warning, "Video encoder",
                Ffmpeg.FriendlyEncoderName(settings.Encoder) + (hardware ? "" : " - the processor does the work"));

        var best = CaptureMethod.Auto;
        double at30 = 0, at60 = 0, at720 = 0, cpu60 = 0;
        if (ffmpegPath != null && settings.Encoder != null)
        {
            var test = settings.Clone();
            test.Kind = CaptureKind.Monitor;
            test.Area = test.MonitorBounds;
            test.SourceSize = test.Area.Size;
            test.Quality = QualityPreset.Balanced;
            test.MaxHeight = 1080;
            test.Fps = 30;
            Ffmpeg.ForgetCaptureMethods(all: true);
            PcFit.Forget();
            var results = await SmoothnessTest.RunAsync(ffmpegPath, test, status);
            foreach (var r in results)
                Add(r.UniquePercent >= 90 ? PcState.Good : r.UniquePercent >= 70 ? PcState.Warning : PcState.Bad, "Test 1080p 30 fps", r.ToString());
            if (SmoothnessTest.Best(results) is { } winner)
            {
                best = winner.Method;
                at30 = winner.UniquePercent;
                async Task<double> Again(int fps, int height, string name)
                {
                    test.Fps = fps; test.MaxHeight = height; test.PreferredMethod = best;
                    var r = await SmoothnessTest.RunOneAsync(ffmpegPath, test, best, status);
                    if (r == null) return 0;
                    if (fps == 60) cpu60 = r.CpuPercent;
                    bool room = fps < 60 || r.CpuPercent <= MostCpu;
                    Add(r.UniquePercent >= 88 && room ? PcState.Good : PcState.Warning, name, r + (room ? "" : " - works for a moment, but leaves nothing for your other programs"));
                    return r.UniquePercent;
                }
                if (at30 >= 90)
                {
                    at60 = await Again(60, 1080, "Test 1080p 60 fps");
                    // A recording looks here before it starts.
                    PcFit.Learn(test, best, at60 >= 88 && cpu60 <= MostCpu ? 60 : 30);
                }
                else at720 = await Again(30, 720, "Test 720p 30 fps");
            }
            else Add(PcState.Bad, "Test recording", "no capture method worked - update the graphics driver");
        }

        // ---- verdict from what was measured, not from the name of the processor
        // Combo box positions: quality 0 High 1 Balanced 2 Small; fps 0=15 1=24 2=30 3=60; size 0 native 1=1080 2=720 3=480.
        if (!windowsOk || ffmpegPath == null || settings.Encoder == null || best == CaptureMethod.Auto || ram < 3.5)
            return new Result(PcState.Bad, "This PC is NOT supported yet. See the red lines below.", lines, 2, 1, 2, best);
        if (at60 >= 88 && cpu60 <= MostCpu)
            return new Result(PcState.Good, "Supported. This PC records smoothly at 1080p, 30 and 60 fps.", lines, 1, 2, 1, best);
        if (at30 >= 90)
            return new Result(PcState.Good, "Supported. Best at 1080p and 30 fps. 60 fps is too much for this PC.", lines, 1, 2, 1, best);
        if (at720 >= 85)
            return new Result(PcState.Warning, "Supported with limits. Use 720p and 30 fps for smooth video.", lines, 1, 2, 2, best);
        return new Result(PcState.Warning, "Weak PC: recording works, but not fully smooth. Use Small file, 24 fps, 720p " +
            "and close other programs.", lines, 2, 1, 2, best);
    }

    /// <summary>
    /// The test lasts 4 seconds on a PC that does nothing else. A class with a browser, a presentation and a warm processor is harder, so about
    /// half of the processor has to stay free, or a recording that is fine at first falls behind after some minutes.
    /// </summary>
    private const double MostCpu = 45;

    private static object? ReadLocal(string path, string name)
    {
        try { using var key = Registry.LocalMachine.OpenSubKey(path); return key?.GetValue(name); }
        catch { return null; }
    }

    private static List<string> GraphicsDrivers()
    {
        var list = new List<string>();
        const string path = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}\";
        for (int i = 0; i < 4; i++)
            if (ReadLocal(path + i.ToString("0000"), "DriverDesc") is string name)
                list.Add($"{name}, version {ReadLocal(path + i.ToString("0000"), "DriverVersion")}, dated {ReadLocal(path + i.ToString("0000"), "DriverDate")}");
        return list;
    }

    /// <summary>Work of the whole processor during one second, in percent.</summary>
    internal static async Task<double> CpuLoadAsync()
    {
        try
        {
            if (!GetSystemTimes(out var idle1, out var kernel1, out var user1)) return 0;
            await Task.Delay(1000);
            if (!GetSystemTimes(out var idle2, out var kernel2, out var user2)) return 0;
            double total = kernel2 - kernel1 + (user2 - user1); // kernel time includes idle time
            return total <= 0 ? 0 : Math.Clamp(100 * (total - (idle2 - idle1)) / total, 0, 100);
        }
        catch { return 0; }
    }
}

/// <summary>Shows the result as a readable list with one clear answer on top.</summary>
public sealed class SystemCheckForm : Form
{
    public SystemCheckForm(SystemCheck.Result result)
    {
        Text = "Check my PC";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(760, 560);
        MinimumSize = new Size(560, 400);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        ShowInTaskbar = false;
        MinimizeBox = MaximizeBox = false;

        var headline = new Label
        {
            Text = Sign(result.Verdict) + "  " + result.Headline, Dock = DockStyle.Top, Height = 64,
            Font = new Font("Segoe UI", 12, FontStyle.Bold), ForeColor = Color.White,
            BackColor = ColorOf(result.Verdict), Padding = new Padding(16, 0, 16, 0), TextAlign = ContentAlignment.MiddleLeft
        };
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, ColumnCount = 3, Padding = new Padding(12, 10, 24, 10)
        };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 32));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 200));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var line in result.Lines)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.Controls.Add(Cell(Sign(line.State), ColorOf(line.State), true), 0, row);
            table.Controls.Add(Cell(line.Name, Color.FromArgb(24, 24, 28), true), 1, row);
            table.Controls.Add(Cell(line.Text, Color.FromArgb(60, 60, 66), false), 2, row);
        }

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(10) };
        var close = new Button { Text = "Close", Size = new Size(90, 34), DialogResult = DialogResult.Cancel };
        var apply = new Button
        {
            Text = "Use recommended settings", Size = new Size(210, 34), DialogResult = DialogResult.OK,
            FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(20, 140, 70), ForeColor = Color.White
        };
        var copy = new Button { Text = "Copy report", Size = new Size(120, 34) };
        copy.Click += (_, _) => { try { Clipboard.SetText(result.ToText()); copy.Text = "Copied"; } catch { copy.Text = "Try again"; } };
        buttons.Controls.AddRange(new Control[] { close, apply, copy });
        AcceptButton = apply;
        CancelButton = close;
        Controls.Add(table);
        Controls.Add(buttons);
        Controls.Add(headline);
    }

    private static Label Cell(string text, Color color, bool bold) => new()
    {
        Text = text, AutoSize = true, Margin = new Padding(3, 5, 3, 5), ForeColor = color, UseMnemonic = false,
        Font = new Font("Segoe UI", 10, bold ? FontStyle.Bold : FontStyle.Regular)
    };

    private static string Sign(PcState state) => state switch
    { PcState.Good => "✔", PcState.Warning => "!", PcState.Bad => "✘", _ => "•" };

    private static Color ColorOf(PcState state) => state switch
    {
        PcState.Good => Color.FromArgb(20, 120, 60), PcState.Warning => Color.FromArgb(180, 100, 0),
        PcState.Bad => Color.FromArgb(180, 30, 30), _ => Color.FromArgb(90, 90, 100)
    };
}

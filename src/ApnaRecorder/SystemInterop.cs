using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ApnaRecorder;

/// <summary>Small Windows helpers that .NET does not offer directly.</summary>
public static class SystemInterop
{
    // ------------------------------------------------------ process speed

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, int size);

    /// <summary>
    /// Windows 11 slows down programs without a visible window ("Efficiency mode")
    /// and makes their timers coarse. FFmpeg has no window and our own window is
    /// minimized while recording, so both must opt out or frames come unevenly.
    /// </summary>
    public static void DisablePowerThrottling(Process process)
    {
        try
        {
            const int ProcessPowerThrottling = 4;
            const uint ExecutionSpeed = 1, IgnoreTimerResolution = 4;
            var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed | IgnoreTimerResolution, StateMask = 0 };
            if (!SetProcessInformation(process.Handle, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>()))
            {
                state.ControlMask = ExecutionSpeed; // Windows 10 does not know the timer flag
                SetProcessInformation(process.Handle, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
            }
        }
        catch { /* only a speed hint */ }
    }

    // ------------------------------------------- no program is left behind

    [StructLayout(LayoutKind.Sequential)]
    private struct JobLimits // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
    {
        public long ProcessTime, JobTime;
        public uint Flags;
        public UIntPtr SmallestMemory, LargestMemory;
        public uint ActiveProcesses;
        public UIntPtr Affinity;
        public uint Priority, Scheduling;
        public ulong Reads, Writes, Others, ReadBytes, WriteBytes, OtherBytes;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateJobObjectW(IntPtr security, string? name);
    [DllImport("kernel32.dll")] private static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref JobLimits info, int size);
    [DllImport("kernel32.dll")] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

    private static readonly Lazy<IntPtr> Job = new(() =>
    {
        var job = CreateJobObjectW(IntPtr.Zero, null); // stays open as long as the app runs; then Windows ends what is in it
        var limits = new JobLimits { Flags = 0x2000 }; // KILL_ON_JOB_CLOSE
        return job != IntPtr.Zero && SetInformationJobObject(job, 9, ref limits, Marshal.SizeOf<JobLimits>()) ? job : IntPtr.Zero;
    });

    /// <summary>
    /// For the FFmpeg programs of the editor: they end together with the app, however it ends. Not for a recording, which needs
    /// a moment to finish its file.
    /// </summary>
    public static void EndWithApp(Process process)
    {
        try { if (Job.Value != IntPtr.Zero) AssignProcessToJobObject(Job.Value, process.Handle); }
        catch { /* it ends anyway when nobody reads its pictures */ }
    }

    [DllImport("ntdll.dll")] private static extern int NtSuspendProcess(IntPtr process);
    [DllImport("ntdll.dll")] private static extern int NtResumeProcess(IntPtr process);

    /// <summary>Lets an own helper program stand still, or go on.</summary>
    public static void Suspend(Process process, bool stop) => _ = stop ? NtSuspendProcess(process.Handle) : NtResumeProcess(process.Handle);

    [DllImport("user32.dll")] private static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] private static extern bool CloseDesktop(IntPtr desktop);

    /// <summary>The lock screen or an administrator prompt is shown: no program can capture the screen now.</summary>
    public static bool IsScreenLocked()
    {
        try
        {
            var desktop = OpenInputDesktop(0, false, 1);
            if (desktop == IntPtr.Zero) return true;
            CloseDesktop(desktop);
        }
        catch { /* then we do not know */ }
        return false;
    }

    // ------------------------------------------------------------ monitors

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref NativeRect rect, uint flags);

    public static IntPtr MonitorHandle(Rectangle bounds)
    {
        var r = new NativeRect { Left = bounds.Left, Top = bounds.Top, Right = bounds.Right, Bottom = bounds.Bottom };
        return MonitorFromRect(ref r, 2); // nearest
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public ushort SpecVersion, DriverVersion, Size, DriverExtra;
        public uint Fields;
        public int PositionX, PositionY;
        public uint DisplayOrientation, DisplayFixedOutput;
        public short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string FormName;
        public ushort LogPixels;
        public uint BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        public uint IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string deviceName, int mode, ref DevMode devMode);

    /// <summary>Monitor refresh rate in Hz, 0 when unknown.</summary>
    public static int RefreshRate(string deviceName)
    {
        try
        {
            var mode = new DevMode { Size = (ushort)Marshal.SizeOf<DevMode>() };
            return EnumDisplaySettings(deviceName, -1, ref mode) ? (int)mode.DisplayFrequency : 0;
        }
        catch { return 0; }
    }

    // ---------------------------------------------------------------- DXGI
    // Desktop Duplication counts monitors in graphics-card order, which can
    // differ from the order Windows Forms uses. Match them by device name.

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumAdapters(uint index, out IDXGIAdapter adapter);
    }

    [ComImport, Guid("2411e7e1-12ac-4ccf-bd14-9798e8534dc0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index, out IDXGIOutput output);
        [PreserveSig] int GetDesc(out AdapterDesc desc);
    }

    [ComImport, Guid("ae02eedb-c735-4690-8d52-5a8dc20213aa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIOutput
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int GetDesc(out OutputDesc desc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long Luid;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OutputDesc
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        public NativeRect DesktopCoordinates;
        public int AttachedToDesktop, Rotation;
        public IntPtr Monitor;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1 factory);

    /// <summary>
    /// Graphics card (-1 = the PC has only one) and Desktop Duplication number of this monitor. On laptops
    /// with two cards the screen can only be captured quickly by the card it is connected to.
    /// </summary>
    public static (int Adapter, int Output) FindOutput(Screen screen, int fallback)
    {
        // Asking can wake up the second graphics card of a laptop, so it is done only once for each monitor.
        lock (Outputs) if (Outputs.TryGetValue(screen.DeviceName, out var known)) return known;
        var found = SearchOutput(screen, fallback);
        lock (Outputs) Outputs[screen.DeviceName] = found;
        return found;
    }

    private static readonly Dictionary<string, (int, int)> Outputs = new();
    private static List<string>? _cards;

    /// <summary>The monitors or graphics cards changed.</summary>
    public static void ForgetOutputs() { lock (Outputs) { Outputs.Clear(); _cards = null; } }

    private static (int Adapter, int Output) SearchOutput(Screen screen, int fallback)
    {
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factory) < 0) return (-1, fallback);
            int cards = 0;
            (int Adapter, int Output)? found = null;
            for (uint a = 0; factory.EnumAdapters(a, out var adapter) >= 0; a++)
            {
                if (adapter.GetDesc(out var card) >= 0 && card.VendorId == 0x1414) continue; // Microsoft software renderer
                cards++;
                for (uint i = 0; adapter.EnumOutputs(i, out var output) >= 0; i++)
                    if (output.GetDesc(out var desc) >= 0 && desc.DeviceName == screen.DeviceName) found ??= ((int)a, (int)i);
            }
            if (found is not { } place) return (-1, -1);
            return (cards > 1 ? place.Adapter : -1, place.Output);
        }
        catch { return (-1, fallback); }
    }

    /// <summary>Names of the real graphics cards in this PC.</summary>
    public static List<string> GraphicsCards() => _cards ??= ReadGraphicsCards();

    private static List<string> ReadGraphicsCards()
    {
        var names = new List<string>();
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out var factory) < 0) return names;
            for (uint i = 0; factory.EnumAdapters(i, out var adapter) >= 0; i++)
                if (adapter.GetDesc(out var desc) >= 0 && desc.VendorId != 0x1414) // 0x1414 = Microsoft software renderer
                    names.Add(desc.Description.Trim());
        }
        catch { /* list stays short */ }
        return names;
    }
}

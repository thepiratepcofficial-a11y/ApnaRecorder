using System.Runtime.InteropServices;
using System.Text;

namespace ApnaRecorder;

/// <summary>
/// The same program is also delivered as a Microsoft Store package (MSIX). There Windows keeps new files in AppData in a
/// private place that Notepad or Explorer cannot see, the program folder cannot be written, and the camera and
/// microphone are switched for this app alone. Everything that differs is asked here.
/// </summary>
public static class StorePackage
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);

    /// <summary>For example "IsaacPC.ApnaRecorder..._abc123", or null for the normal installer and the zip.</summary>
    public static string? FamilyName { get; } = ReadFamilyName();

    public static bool IsStore => FamilyName != null;

    /// <summary>Settings, last recording report and pointer picture.</summary>
    public static string DataFolder { get; } = FindDataFolder();

    private static string? ReadFamilyName()
    {
        try
        {
            int length = 0;
            if (GetCurrentPackageFamilyName(ref length, null) != 122 || length <= 1) return null; // 15700 = not a package
            var name = new StringBuilder(length);
            return GetCurrentPackageFamilyName(ref length, name) == 0 ? name.ToString() : null;
        }
        catch { return null; }
    }

    private static string FindDataFolder()
    {
        string normal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ApnaRecorder");
        if (FamilyName == null) return normal;
        // The real folder of the package: other programs see the same files, and Windows removes it with the app.
        string own = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", FamilyName, "LocalState");
        try
        {
            Directory.CreateDirectory(own);
            string settings = Path.Combine(own, "settings.json"), old = Path.Combine(normal, "settings.json");
            if (!File.Exists(settings) && File.Exists(old)) File.Copy(old, settings); // was used with the normal installer before
        }
        catch { /* starts with the default settings */ }
        return own;
    }

    [DllImport("combase.dll")] private static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, int length, out IntPtr handle);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(IntPtr handle);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(IntPtr className, ref Guid iid, out IntPtr factory);

    /// <summary>
    /// Windows Graphics Capture draws a yellow border around the recorded screen. A package has to ask before it may
    /// switch the border off (GraphicsCaptureAccess.RequestAccessAsync, capability graphicsCaptureWithoutBorder).
    /// The answer counts for the whole package, so also for ffmpeg.exe. The border would never be in the video.
    /// </summary>
    public static unsafe void AskForCaptureWithoutBorder()
    {
        if (!IsStore || Environment.OSVersion.Version.Build < 20348) return;
        try
        {
            const string name = "Windows.Graphics.Capture.GraphicsCaptureAccess";
            var statics = new Guid("743ed370-06ec-5040-a58a-901f0f757095"); // IGraphicsCaptureAccessStatics
            if (WindowsCreateString(name, name.Length, out var text) < 0) return;
            int result = RoGetActivationFactory(text, ref statics, out var factory);
            WindowsDeleteString(text);
            if (result < 0) return;
            // 3 methods of IUnknown and 3 of IInspectable come first
            var request = (delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr*, int>)(*(void***)factory)[6];
            IntPtr operation;
            request(factory, 0 /* Borderless */, &operation);
            // The operation goes on in the background. It is not released, that would be too early.
        }
        catch { /* then the border stays */ }
    }
}

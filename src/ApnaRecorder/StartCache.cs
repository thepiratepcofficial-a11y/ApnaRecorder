namespace ApnaRecorder;

/// <summary>
/// What the tests before a recording found out on this PC: encoder, capture method, pointer filter, webcam mode. Kept on disk,
/// so a recording starts at once, also after a restart of the app. It counts only for the same app version, Windows,
/// graphics cards and monitors; when a recording does not start with it, everything is tested again.
/// </summary>
public static class StartCache
{
    private static readonly object Lock = new();
    private static readonly Dictionary<(string Kind, string Key), string> Known = new();
    private static readonly HashSet<string> Checked = new(); // second-best answers that were tested again since the app was started
    private static string _file = "", _setup = "";

    /// <summary>Everything that makes an old answer worthless when it changes.</summary>
    private static string Setup(string ffmpeg)
    {
        long size = 0;
        try { size = new FileInfo(ffmpeg).Length; } catch { /* only a mark */ }
        var screens = string.Join(" ", Screen.AllScreens.Select(s => $"{s.DeviceName}{s.Bounds}"));
        return $"{MainForm.Version}|{Environment.OSVersion.Version}|{size}|{string.Join(",", SystemInterop.GraphicsCards())}|{screens}".Replace('\t', ' ').Replace('\n', ' ');
    }

    /// <summary>Reads what is known. Call at the start and when the monitors changed.</summary>
    public static void Load(string ffmpeg)
    {
        var setup = Setup(ffmpeg);
        lock (Lock)
        {
            if (setup == _setup) return;
            _setup = setup;
            _file = Path.Combine(StorePackage.DataFolder, "prepared.txt");
            Known.Clear();
            Checked.Clear();
            try
            {
                if (!File.Exists(_file)) return;
                var lines = File.ReadAllLines(_file);
                if (lines.Length == 0) return;
                bool same = lines[0] == setup;
                foreach (var line in lines.Skip(1))
                    if (line.Split('\t') is { Length: 3 } p && (same || p[0] is "camera" or "cameras")) Known[(p[0], p[1])] = p[2]; // a camera does not depend on the monitor
            }
            catch { Known.Clear(); }
        }
    }

    public static string? Get(string kind, string key) { lock (Lock) return Known.TryGetValue((kind, key), out var value) ? value : null; }

    public static void Set(string kind, string key, string value)
    {
        key = Clean(key);
        value = Clean(value);
        lock (Lock)
        {
            if (Known.TryGetValue((kind, key), out var old) && old == value) return;
            if (Known.Count > 300) foreach (var k in Known.Keys.Where(k => k.Kind is "method" or "pointer").ToList()) Known.Remove(k);
            Known[(kind, key)] = value;
            if (_file.Length == 0) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
                File.WriteAllLines(_file, Known.Select(k => $"{k.Key.Kind}\t{k.Key.Key}\t{k.Value}").Prepend(_setup));
            }
            catch { /* then it is tested again next time */ }
        }
    }

    private static string Clean(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');

    /// <summary>True only the first time since the app was started.</summary>
    public static bool FirstCheck(string key) { lock (Lock) return Checked.Add(key); }

    public static void Forget(string kind, Func<string, bool> value)
    {
        lock (Lock) foreach (var k in Known.Where(k => k.Key.Kind == kind && value(k.Value)).Select(k => k.Key).ToList()) Known.Remove(k);
    }

    public static void Forget(params string[] kinds)
    {
        lock (Lock) foreach (var k in Known.Keys.Where(k => kinds.Contains(k.Kind)).ToList()) Known.Remove(k);
    }
}

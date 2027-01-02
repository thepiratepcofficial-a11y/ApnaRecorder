using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ApnaRecorder;

/// <summary>
/// Finds and runs the bundled FFmpeg (LGPL build, shipped as a separate program
/// in the "ffmpeg" folder next to ApnaRecorder.exe) and probes which H.264
/// encoder this PC can actually use.
/// </summary>
public static class Ffmpeg
{
    public static string? Locate()
    {
        var baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, "ffmpeg", "ffmpeg.exe"),
            Path.Combine(baseDir, "ffmpeg.exe")
        };

        foreach (var c in candidates)
            if (File.Exists(c)) return c;
        if (StorePackage.IsStore) return null; // only the ffmpeg.exe that Microsoft has checked and signed

        var own = Path.Combine(StorePackage.DataFolder, "ffmpeg", "ffmpeg.exe");
        if (File.Exists(own)) return own;

        // Last resort: ffmpeg on PATH.
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var c = Path.Combine(dir.Trim(), "ffmpeg.exe");
            if (File.Exists(c)) return c;
        }
        return null;
    }

    /// <summary>
    /// Hardware first (NVENC, Quick Sync, AMF, Media Foundation), then software.
    /// libx264 only exists in GPL FFmpeg builds; the bundled LGPL build uses
    /// libopenh264 as the software fallback, so both are probed.
    /// </summary>
    private static readonly string[] EncoderCandidates =
    {
        "h264_nvenc", "h264_qsv", "h264_amf", "h264_mf", "libx264", "libopenh264", "h264_mf_sw"
    };

    public static bool IsHardwareEncoder(string? encoder) =>
        encoder is "h264_nvenc" or "h264_qsv" or "h264_amf" or "h264_mf";

    public static string FriendlyEncoderName(string encoder) => encoder switch
    {
        "h264_nvenc" => "NVIDIA NVENC (hardware)",
        "h264_qsv" => "Intel Quick Sync (hardware)",
        "h264_amf" => "AMD AMF (hardware)",
        "h264_mf" => "Windows Media Foundation (hardware)",
        "libx264" => "x264 (software)",
        "libopenh264" => "OpenH264 (software)",
        "h264_mf_sw" => "Windows Media Foundation (software)",
        _ => encoder
    };

    private static readonly StringBuilder Tests = new();
    private static void Note(string line) { lock (Tests) { if (Tests.Length > 4000) Tests.Clear(); Tests.AppendLine("  " + line); } }

    /// <summary>All different lines of FFmpeg in one: the real reason is mostly not in the last one.</summary>
    private static string Short(string log)
    {
        var text = string.Join(" | ", log.Split('\n').Select(l => Regex.Replace(l.Trim(), @" @ [0-9a-fx]+", "")).Where(l => l.Length > 0).Distinct());
        return text.Length <= 500 ? text : text[..350] + " ... " + text[^140..];
    }

    /// <summary>Adds a line about the start to the next recording report.</summary>
    public static void NoteText(string line) => Note(line);

    /// <summary>What was tried since the last report, and how it went.</summary>
    public static string TakeTestNotes() { lock (Tests) { var text = Tests.ToString(); Tests.Clear(); return text; } }

    /// <summary>
    /// Test-encodes half a second of black video with each candidate. Returns the first that works. A busy graphics chip can
    /// refuse once (right after Windows started, or while another program encodes), and that must not mean the slow software
    /// encoder for the whole day. So hardware gets a second chance.
    /// </summary>
    public static async Task<string?> ProbeEncoderAsync(string ffmpegPath, CancellationToken ct = default)
    {
        var first = await ProbeEncodersAsync(ffmpegPath, EncoderCandidates, ct);
        if (first == null || IsHardwareEncoder(first)) return first;
        await Task.Delay(1000, ct);
        return await ProbeEncodersAsync(ffmpegPath, EncoderCandidates.Where(IsHardwareEncoder), ct) ?? first;
    }

    private static async Task<string?> ProbeEncodersAsync(string ffmpegPath, IEnumerable<string> candidates, CancellationToken ct)
    {
        foreach (var encoder in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var watch = Stopwatch.StartNew();
            var args = $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r=30 " +
                       $"-t 0.5 -vf format={InputPixelFormat(encoder)} {CodecArgs(encoder)} -f null -";
            var (exitCode, _) = await RunAsync(ffmpegPath, args, TimeSpan.FromSeconds(15), ct);
            Note($"encoder {encoder}: {(exitCode == 0 ? "works" : "not here")}, {watch.Elapsed.TotalSeconds:0.0} s");
            if (exitCode == 0) return encoder;
        }
        return null;
    }

    /// <summary>
    /// Bitrate from picture size, frame rate and quality preset, so a 720p
    /// recording is not given a 4K bitrate (small files) and 4K is not starved.
    /// Balanced 1080p30 works out to about 5 Mbps.
    /// </summary>
    public static int BitrateKbps(int width, int height, int fps, QualityPreset quality)
    {
        double bitsPerPixel = quality switch
        {
            QualityPreset.High => 0.22,       // ~13.7 Mbps at 1080p30
            QualityPreset.SmallFile => 0.032, // ~2.0 Mbps at 1080p30
            _ => 0.08                        // ~5.0 Mbps at 1080p30
        };
        double kbps = width * (double)height * fps * bitsPerPixel / 1000.0;
        return (int)Math.Clamp(kbps, 400, 40000);
    }

    /// <summary>
    /// Encoder name plus its speed options. No B-frames: less delay and memory
    /// on small graphics chips, and parts can be cut and joined without trouble.
    /// </summary>
    public static string CodecArgs(string encoder) => encoder switch
    {
        "h264_nvenc" => "-c:v h264_nvenc -preset p4 -bf 0",
        "h264_qsv" => "-c:v h264_qsv -preset veryfast -async_depth 4 -bf 0",
        "h264_amf" => "-c:v h264_amf -quality speed",
        // Without -hw_encoding 1 Media Foundation silently uses its slow software encoder.
        "h264_mf" => "-c:v h264_mf -hw_encoding 1",
        "h264_mf_sw" => "-c:v h264_mf",
        "libx264" => "-c:v libx264 -preset veryfast -bf 0",
        _ => "-c:v " + encoder
    };

    /// <summary>
    /// Picture format the encoder reads directly. Quick Sync only takes NV12:
    /// handing it yuv420p makes FFmpeg convert every frame a second time on the CPU.
    /// </summary>
    public static string InputPixelFormat(string encoder) =>
        encoder is "libx264" or "libopenh264" ? "yuv420p" : "nv12";

    /// <summary>Can the encoder read pictures straight from graphics memory (D3D11)?
    /// Quick Sync is not listed on purpose, see ARCHITECTURE.md.</summary>
    public static bool AcceptsGpuFrames(string encoder) => encoder is "h264_nvenc" or "h264_amf" or "h264_mf";

    public static ProcessStartInfo StartInfo(string ffmpegPath, string arguments, bool redirectInput = false) =>
        new()
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = redirectInput,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8 // device names in any language
        };

    /// <summary>Runs FFmpeg to completion, returns exit code and combined output (for error messages).</summary>
    /// <param name="progress">Gets the finished video time in seconds; needs "-progress pipe:1" in the arguments.</param>
    /// <param name="background">Work of the editor: every window and a running recording go first, and it ends together with the app.
    /// If the video time does not move for two minutes (an encoder that hangs) it counts as failed.</param>
    public static async Task<(int ExitCode, string Output)> RunAsync(
        string ffmpegPath, string arguments, TimeSpan timeout, CancellationToken ct = default, Action<double>? progress = null, string? folder = null, bool background = false)
    {
        using var process = new Process { StartInfo = StartInfo(ffmpegPath, arguments) };
        if (folder != null && Directory.Exists(folder)) process.StartInfo.WorkingDirectory = folder;
        var output = new StringBuilder();
        double reached = -1;
        long movedAt = Environment.TickCount64;
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null) return;
            if (progress != null)
            {
                if (ProgressSeconds(e.Data) is not { } seconds) return;
                if (seconds > reached) { reached = seconds; Interlocked.Exchange(ref movedAt, Environment.TickCount64); }
                progress(seconds);
            }
            else lock (output) output.AppendLine(e.Data);
        };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };

        if (background && progress != null) while (HoldExports) await Task.Delay(250, ct);
        await Task.Run(process.Start, ct); // the virus scanner looks at the program first, and the window must not wait for that
        SystemInterop.DisablePowerThrottling(process);
        if (background)
        {
            PcFit.Jobs[process.Id] = "editor (saving a video)";
            SystemInterop.EndWithApp(process);
            try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* finished already */ }
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);
        // A recording needs the processor and the video encoder more: saving in the editor waits, and goes on afterwards.
        bool held = false;
        void Hold(bool hold)
        {
            lock (output)
            {
                if (held == hold) return;
                try { SystemInterop.Suspend(process, hold); held = hold; } catch { /* finished already */ }
                Interlocked.Exchange(ref movedAt, Environment.TickCount64);
            }
        }
        using var holding = background && progress != null ? new System.Threading.Timer(_ => Hold(HoldExports && !timeoutCts.IsCancellationRequested), null, 250, 250) : null;
        using var hanging = background && progress != null ? new System.Threading.Timer(_ =>
        {
            if (held) return;
            if (Environment.TickCount64 - Interlocked.Read(ref movedAt) < HangingSeconds * 1000) return;
            try { timeoutCts.Cancel(); } catch (ObjectDisposedException) { /* just finished */ }
        }, null, 5000, 5000) : null;
        try
        {
            await process.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(); } catch { /* already gone */ }
            // Until then its files cannot be deleted.
            using (var gone = new CancellationTokenSource(3000)) try { await process.WaitForExitAsync(gone.Token); } catch (OperationCanceledException) { /* stuck in a driver */ }
            if (ct.IsCancellationRequested) throw;
            if (background) Diary.Add($"Editor: FFmpeg stood still at {Math.Max(0, reached):0.0} s and was stopped");
            lock (output) return (-1, "FFmpeg timed out.\n" + output);
        }
        lock (output) return (process.ExitCode, output.ToString());
    }

    /// <summary>While true, videos that are being saved by the editor wait.</summary>
    public static bool HoldExports
    {
        get => _holdExports;
        set { if (_holdExports == value) return; _holdExports = value; HoldChanged?.Invoke(value); }
    }
    private static volatile bool _holdExports;
    /// <summary>Comes on any thread.</summary>
    public static event Action<bool>? HoldChanged;

    public static int HangingSeconds { get; set; } = 120;

    /// <summary>"out_time_us=1234567" -> 1.234567, anything else -> null.</summary>
    public static double? ProgressSeconds(string line) =>
        line.StartsWith("out_time_us=", StringComparison.Ordinal)
        && long.TryParse(line.AsSpan(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) ? us / 1e6 : null;

    /// <summary>Records a handful of frames with exactly the settings of the real recording.</summary>
    public static async Task<(bool Works, string Log)> ProbeCaptureAsync(string ffmpegPath, RecordingSettings settings, CaptureMethod method, CancellationToken ct = default, bool patient = false)
    {
        var file = Path.Combine(Path.GetTempPath(), $"apna-probe-{Guid.NewGuid():N}.mp4");
        try
        {
            var s = settings.Clone();
            // With a webcam the real thing is tested: the screen and a stream of (invisible) webcam pictures, mixed into a file. Before v0.8.0 only
            // the screen was tested, and on some PCs a recording with a webcam then never got a picture.
            DateTime? begun = null;
            using var pipe = s.WebcamEnabled ? new CameraPipe(CaptureCommand.WebcamBox(s).Size, s.Fps, _ => null, () => begun ??= DateTime.UtcNow) : null;
            s.WebcamPipeName = pipe?.Name;
            double length = pipe != null ? 1.0 : 0.4;
            var (exit, log) = await RunAsync(ffmpegPath, CaptureCommand.Build(s, method, file, seconds: length),
                TimeSpan.FromSeconds(patient ? 12 : 5), ct, _ => { }, folder: Pointers.Folder);
            bool ok = exit == 0 && File.Exists(file) && new FileInfo(file).Length > 1000;
            // The graphics chip only does it in a way for which it was not made (seen: Intel HD 520). That works for a moment and then stops.
            if (ok && log.Contains("Could not create the texture", StringComparison.Ordinal)) return (false, "only works for a moment: " + log);
            return (ok, log);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { return (false, ex.Message); }
        finally { try { File.Delete(file); } catch { /* temp file */ } }
    }

    /// <summary>The pointer filter depends on the look, not on the place of the recorded area.</summary>
    private static string PointerKey(RecordingSettings s) => $"{s.Fps}|{s.Pointer.Shape}|{(s.Kind == CaptureKind.Window ? "window" : "screen")}|{s.Pointer.File}";

    /// <summary>Does our pointer filter run with these options? (It is missing in other FFmpeg builds.)</summary>
    private static async Task<bool> PointerWorksAsync(string ffmpegPath, RecordingSettings s, bool again, CancellationToken ct)
    {
        if (StartCache.Get("pointer", PointerKey(s)) is { } known && (known == "yes" || !again)) return known == "yes";
        var watch = Stopwatch.StartNew();
        try
        {
            string filter = Pointers.Filter(s, CaptureMethod.GpuCopy);
            int exit = -1;
            string log = "";
            // The very first start of FFmpeg can take long, while Windows looks at the program. That says nothing about the filter.
            for (int attempt = 1; attempt <= 2 && exit != 0; attempt++)
                (exit, log) = await RunAsync(ffmpegPath, $"-hide_banner -loglevel error -f lavfi -i color=c=black:s=320x240:r={s.Fps} -t 0.2 -vf \"format=nv12,{filter}\" -f null -",
                    TimeSpan.FromSeconds(10), ct, folder: Pointers.Folder);
            Note($"even pointer: {(exit == 0 ? "works" : "FAILED")}, {watch.Elapsed.TotalSeconds:0.0} s");
            if (exit != 0 && log.StartsWith("FFmpeg timed out", StringComparison.Ordinal)) return true; // it is our own FFmpeg; only the PC was busy
            StartCache.Set("pointer", PointerKey(s), exit == 0 ? "yes" : "no");
            return exit == 0;
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Note("even pointer: " + ex.Message); return false; }
    }

    /// <summary>Switches back to the pointer of the capture when our filter does not work.</summary>
    public static async Task CheckPointerAsync(string ffmpegPath, RecordingSettings s, bool again = false, CancellationToken ct = default)
    {
        if (s.RecordCursor && s.EvenPointer) s.EvenPointer = await PointerWorksAsync(ffmpegPath, s, again, ct);
    }

    /// <summary>Everything that decides which capture method works. The exact place of an area does not.</summary>
    private static string MethodKey(RecordingSettings s)
    {
        var (w, h) = CaptureCommand.TargetSize(s);
        string size = s.Kind == CaptureKind.Window ? "" : $"{w}x{h}";
        return $"{s.Encoder}|{s.Kind}|{s.MonitorAdapter}|{s.MonitorIndex}|{size}|{s.WebcamEnabled}|{s.PreferredMethod}|{s.RecordCursor}|{s.RecordCursor && s.EvenPointer}|{CaptureCommand.PointerInPicture}";
    }

    private static List<CaptureMethod> Candidates(RecordingSettings s)
    {
        var candidates = CaptureCommand.Candidates(s);
        // Winner of the smoothness test goes first, but only among the light methods.
        if (s.PreferredMethod is CaptureMethod.GpuDirect or CaptureMethod.GpuCopy or CaptureMethod.WgcCopy && candidates.Remove(s.PreferredMethod))
            candidates.Insert(0, s.PreferredMethod);
        return candidates;
    }

    /// <summary>The way to capture that was found before for these settings, null = not tested yet. Notes in <paramref name="s"/> if the pointer filter works.</summary>
    public static CaptureMethod? KnownMethod(RecordingSettings s)
    {
        if (s.RecordCursor && s.EvenPointer)
        {
            if (StartCache.Get("pointer", PointerKey(s)) is not { } pointer) return null;
            s.EvenPointer = pointer == "yes";
        }
        var known = StartCache.Get("method", MethodKey(s));
        s.PlainInputs = known?.EndsWith(Plain, StringComparison.Ordinal) == true;
        return Enum.TryParse<CaptureMethod>(known?.Replace(Plain, ""), out var method) ? method : null;
    }

    private const string Plain = "+plain";

    // ---- ways to capture that do not work on this PC

    private const int BadDays = 30; // a new driver may repair it

    private static string BadKey(RecordingSettings s, CaptureMethod method) => $"{method}|{s.MonitorAdapter}|{(s.WebcamEnabled ? "webcam" + (s.PlainInputs ? Plain : "") : "")}";
    private static int Today => (int)(DateTime.UtcNow - DateTime.UnixEpoch).TotalDays;

    /// <summary>Remembers that this way did not work, so no start of a recording waits for it again. "Check my PC" tries everything again.</summary>
    public static void MarkBad(RecordingSettings s, CaptureMethod method)
    {
        if (method == CaptureMethod.Gdi) return; // the last one has to stay
        StartCache.Set("bad", BadKey(s, method), Today.ToString());
        StartCache.Forget("method", chosen => chosen.Replace(Plain, "") == method.ToString()); // other settings may have chosen it
    }

    // ---- ways that only took too long. That can be the fault of a PC that is busy: once this put a PC on GDI, the heaviest way, for 30 days.

    private const int MostLate = 4;
    private static readonly HashSet<string> Late = new(); // left out until the next test

    /// <summary>It gave no picture in time. Left out for the moment; only when that happens again and again it counts as a way that does not work.</summary>
    public static void MarkLate(RecordingSettings s, CaptureMethod method)
    {
        if (method == CaptureMethod.Gdi) return;
        string key = BadKey(s, method);
        int times = (int.TryParse(StartCache.Get("late", key), out var before) ? before : 0) + 1;
        StartCache.Set("late", key, times.ToString());
        if (times >= MostLate) { MarkBad(s, method); return; }
        lock (Late) Late.Add(key);
        StartCache.Forget("method", chosen => chosen.Replace(Plain, "") == method.ToString());
    }

    private static bool IsLate(RecordingSettings s, CaptureMethod method) { lock (Late) return Late.Contains(BadKey(s, method)); }

    private static readonly Dictionary<string, (long At, int Tries)> Unsure = new(); // tested while the PC was busy, so it is tested again soon

    private static bool IsTimeToTryAgain(string key)
    {
        lock (Late) return Unsure.TryGetValue(key, out var u) && u.Tries < MostLate && Environment.TickCount64 - u.At > 45000;
    }

    /// <summary>
    /// The smallest thing FFmpeg can do. If even that takes seconds, the PC is busy (Windows checks a new program, something is being installed,
    /// ...), and a test of the capture would say nothing.
    /// </summary>
    private static async Task<bool> IsCalmAsync(string ffmpeg, bool patient, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            var watch = Stopwatch.StartNew();
            var (exit, _) = await RunAsync(ffmpeg, "-hide_banner -loglevel error -f lavfi -i color=c=black:s=64x64:r=10 -t 0.1 -f null -", TimeSpan.FromSeconds(20), ct);
            double took = watch.Elapsed.TotalSeconds;
            if (exit == 0 && took < 2) { if (attempt > 1) Note($"the PC is calm again after {attempt} looks"); return true; }
            if (attempt is 1 or 10) Note($"the PC is very busy: FFmpeg needed {took:0.0} s for nothing");
            if (attempt >= (patient ? 20 : 2)) return false;
            await Task.Delay(patient ? 4000 : 300, ct);
        }
    }

    public static bool IsBad(RecordingSettings s, CaptureMethod method) => int.TryParse(StartCache.Get("bad", BadKey(s, method)), out var day) && Today - day <= BadDays;

    /// <summary>The ways to record that are left, the best first. With a webcam the last light one comes a second time with plain inputs.</summary>
    public static List<(CaptureMethod Method, bool Plain)> Ways(RecordingSettings settings)
    {
        var s = settings.Clone();
        var all = Candidates(s);
        var ways = all.Where(m => m != CaptureMethod.Gdi).Select(m => (Method: m, Plain: false)).ToList();
        if (s.WebcamEnabled && all.Contains(CaptureMethod.CpuConvert)) ways.Add((CaptureMethod.CpuConvert, true));
        ways = ways.Where(w => { s.PlainInputs = w.Plain; return !IsBad(s, w.Method) && !IsLate(s, w.Method); }).ToList();
        ways.Add((CaptureMethod.Gdi, false));
        return ways;
    }

    private static readonly SemaphoreSlim Testing = new(1, 1);

    /// <summary>True when a recording with these settings can start without any test.</summary>
    public static bool IsPrepared(RecordingSettings settings) => KnownMethod(settings.Clone()) != null;

    /// <summary>
    /// For the time in which the user does nothing: tests what is not known yet. A second-best answer is tested again once after each
    /// start of the app, because a fast method can fail once (another program is just using it, or Windows shows an administrator prompt).
    /// </summary>
    public static async Task PrepareAsync(string ffmpegPath, RecordingSettings settings, CancellationToken ct)
    {
        var s = settings.Clone();
        bool again = s.RecordCursor && s.EvenPointer && StartCache.Get("pointer", PointerKey(s)) == "no" && StartCache.FirstCheck("pointer " + PointerKey(s));
        again |= KnownMethod(s) is { } known && (known, s.PlainInputs) != Ways(s)[0] && StartCache.FirstCheck(MethodKey(s));
        bool soon = IsTimeToTryAgain(MethodKey(s));
        again |= soon;
        if (again || !IsPrepared(settings) && StartCache.FirstCheck("test " + MethodKey(s))) await FindCaptureMethodAsync(ffmpegPath, settings.Clone(), again, ct, patient: true);
    }

    /// <summary>First capture method that works for these settings. The answer is remembered, also for the next start of the app.</summary>
    public static async Task<CaptureMethod> FindCaptureMethodAsync(string ffmpegPath, RecordingSettings s, bool again = false, CancellationToken ct = default, bool patient = false)
    {
        if (!again && KnownMethod(s) is { } known) return known;
        await Testing.WaitAsync(ct); // two tests at the same time would disturb each other
        try
        {
            if (!again && KnownMethod(s) is { } now) return now;
            bool calm = await IsCalmAsync(ffmpegPath, patient, ct), unsure = !calm;
            if (again && calm) lock (Late) Late.Clear();
            await CheckPointerAsync(ffmpegPath, s, again, ct);
            var found = CaptureMethod.Gdi;
            bool slow = false;
            bool foundPlain = false;
            foreach (var (method, plain) in Ways(s))
            {
                if (method == CaptureMethod.Gdi || slow && found == CaptureMethod.WgcCopy && method is CaptureMethod.CpuConvert or CaptureMethod.WgcConvert) break;
                bool works = false, hung = false, late = false;
                double took = 0;
                s.PlainInputs = plain;
                for (int attempt = 1; attempt <= 2 && !works && !hung; attempt++)
                {
                    if (attempt == 2) await Task.Delay(400, ct);
                    var watch = Stopwatch.StartNew();
                    (works, var log) = await ProbeCaptureAsync(ffmpegPath, s, method, ct, patient);
                    late = !works && log.StartsWith("FFmpeg timed out", StringComparison.Ordinal);
                    took = watch.Elapsed.TotalSeconds;
                    Note($"{CaptureCommand.FriendlyName(method)}{(s.WebcamEnabled ? " with webcam" : "")}{(plain ? ", plain inputs" : "")}: {(works ? "works" : "failed, " + Short(log))}, {took:0.0} s");
                    hung = !works && took > 3; // the second time would only take as long again
                }
                if (!works)
                {
                    if (!late) { MarkBad(s, method); continue; }
                    unsure = true;
                    // On a busy PC it does not even count as a failure.
                    if (calm) MarkLate(s, method); else lock (Late) Late.Add(BadKey(s, method));
                    continue;
                }
                if (found == CaptureMethod.Gdi || slow) (found, foundPlain) = (method, plain);
                // On an old PC Windows needs seconds before it gives the first picture, and that again after each pause. Another way
                // that also leaves the work to the graphics chip is better then.
                slow = !slow && method is CaptureMethod.WgcCopy or CaptureMethod.WgcConvert && took > 3;
                if (!slow) break;
            }
            s.PlainInputs = foundPlain;
            string key = MethodKey(s);
            StartCache.Set("method", key, found + (foundPlain ? Plain : ""));
            lock (Late)
                if (unsure && found is not (CaptureMethod.WgcCopy or CaptureMethod.GpuCopy or CaptureMethod.GpuDirect))
                    Unsure[key] = (Environment.TickCount64, Unsure.TryGetValue(key, out var u) ? u.Tries + 1 : 1);
                else Unsure.Remove(key);
            if (unsure) Note($"chosen for now: {CaptureCommand.FriendlyName(found)}; tested again when the PC has time");
            return found;
        }
        finally { Testing.Release(); }
    }

    /// <summary>GDI was only chosen because nothing else is known yet.</summary>
    public static bool MayBeBetter(RecordingSettings s) => BetterWays(s).Count > 0;

    private static List<(CaptureMethod Method, bool Plain)> BetterWays(RecordingSettings settings)
    {
        var s = settings.Clone();
        var ways = Candidates(s).Where(m => m != CaptureMethod.Gdi).Select(m => (Method: m, Plain: false)).ToList();
        if (s.WebcamEnabled && ways.Contains((CaptureMethod.CpuConvert, false))) ways.Add((CaptureMethod.CpuConvert, true));
        return ways.Where(w => { s.PlainInputs = w.Plain; return !IsBad(s, w.Method); }).ToList();
    }

    /// <summary>
    /// For a recording that had to begin with GDI at once: looks for a lighter way while it runs. What takes too long now says nothing,
    /// the PC is recording; only an error counts.
    /// </summary>
    public static async Task<(CaptureMethod Method, bool Plain)?> FindBetterAsync(string ffmpegPath, RecordingSettings settings, Action<string> report, CancellationToken ct)
    {
        await Testing.WaitAsync(ct);
        try
        {
            var s = settings.Clone();
            foreach (var (method, plain) in BetterWays(s))
            {
                s.PlainInputs = plain;
                var (works, log) = await ProbeCaptureAsync(ffmpegPath, s, method, ct, patient: true);
                if (works) return (method, plain);
                bool late = log.StartsWith("FFmpeg timed out", StringComparison.Ordinal);
                report($"  a lighter way to capture is looked for: {CaptureCommand.FriendlyName(method)}{(plain ? ", plain inputs" : "")} {(late ? "took too long" : "does not work here, " + Short(log))}");
                if (!late) MarkBad(s, method);
            }
            return null;
        }
        finally { Testing.Release(); }
    }

    /// <summary>There was no time for the tests. The next recording does not wait for them again; they are made in between, or while it runs.</summary>
    public static void BeginWithGdi(RecordingSettings s)
    {
        Remember(s, CaptureMethod.Gdi, s.Fps);
        lock (Late) Unsure[MethodKey(s)] = (Environment.TickCount64 - 40000, 1);
    }

    /// <summary>This way records well with these settings.</summary>
    /// <param name="fps">The pictures per second the user chose; the recording may use fewer.</param>
    public static void Remember(RecordingSettings s, CaptureMethod method, int fps)
    {
        // The pointer filter ran in this recording too, or it was found missing at its beginning.
        var chosen = s.Clone();
        chosen.Fps = fps;
        if (s.RecordCursor) StartCache.Set("pointer", PointerKey(chosen), s.EvenPointer ? "yes" : "no");
        string key = MethodKey(s);
        StartCache.Set("method", key, method + (s.PlainInputs ? Plain : ""));
        lock (Late) Unsure.Remove(key);
    }

    /// <param name="all">Also what did not work: everything is tried again.</param>
    public static void ForgetCaptureMethods(bool all = false)
    {
        StartCache.Forget(all ? new[] { "method", "pointer", "bad", "late" } : new[] { "method", "pointer" });
        if (all) lock (Late) { Late.Clear(); Unsure.Clear(); }
    }

    public static string Quote(string path) => "\"" + path.Replace("\"", "\\\"") + "\"";
}

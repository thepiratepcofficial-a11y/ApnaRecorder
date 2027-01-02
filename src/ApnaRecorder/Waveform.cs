using System.Collections.Concurrent;
using System.Diagnostics;

namespace ApnaRecorder;

/// <summary>
/// The sound of a file as a small picture for the time line: how loud it is, 50 times a second. It is read once per file, one file after the
/// other and with the lowest priority, so playing and recording never wait for it. Without it the time line only lacks this picture.
/// </summary>
public static class Waveform
{
    public const int PerSecond = 50;
    private const int Rate = 4000;
    private static readonly ConcurrentDictionary<string, byte[]?> Known = new(StringComparer.OrdinalIgnoreCase);
    private static readonly SemaphoreSlim OneByOne = new(1, 1);

    /// <summary>A new one is ready. Comes from another thread.</summary>
    public static event Action? Ready;

    /// <summary>Null while it is not known (yet).</summary>
    public static byte[]? Of(string file) => Known.TryGetValue(file, out var wave) ? wave : null;

    public static void Want(string ffmpeg, IEnumerable<string> files)
    {
        foreach (var file in files) if (file.Length > 0 && Known.TryAdd(file, null)) _ = Task.Run(() => ReadAsync(ffmpeg, file));
    }

    private static async Task ReadAsync(string ffmpeg, string file)
    {
        await OneByOne.WaitAsync();
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(ffmpeg, $"-hide_banner -loglevel quiet -nostdin -threads 1 -i {Ffmpeg.Quote(file)} -vn -ac 1 -ar {Rate} -c:a pcm_s16le -f s16le pipe:1")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }
            };
            process.Start();
            SystemInterop.EndWithApp(process);
            try { process.PriorityClass = ProcessPriorityClass.Idle; } catch { /* already finished */ }
            var wave = new List<byte>();
            var buffer = new byte[Rate / PerSecond * 2 * 64];
            int have = 0, loudest = 0, samples = 0;
            while (await process.StandardOutput.BaseStream.ReadAsync(buffer, have, buffer.Length - have) is > 0 and var read)
            {
                have += read;
                int whole = have / 2 * 2;
                for (int i = 0; i < whole; i += 2)
                {
                    loudest = Math.Max(loudest, Math.Abs((int)(short)(buffer[i] | buffer[i + 1] << 8)));
                    if (++samples < Rate / PerSecond) continue;
                    wave.Add((byte)(Math.Sqrt(loudest / 32768.0) * 255)); // quiet speech is visible too
                    (loudest, samples) = (0, 0);
                }
                if (have > whole) buffer[0] = buffer[whole];
                have -= whole;
            }
            if (wave.Count == 0) return;
            Known[file] = wave.ToArray();
            Ready?.Invoke();
        }
        catch { /* only a picture is missing */ }
        finally { OneByOne.Release(); }
    }
}

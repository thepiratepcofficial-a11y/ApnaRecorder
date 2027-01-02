namespace ApnaRecorder;

/// <summary>
/// "Clear voice": removes noise (fan, street, hum) with the small network of RNNoise, makes the voice
/// fuller and evens the volume. Everything happens on this PC.
///
/// Order: deep rumble away, noise away, pauses quiet, a little more body (170 Hz) and clearness (3 kHz), then
/// quiet and loud sentences to the same level. The body is raised on purpose: noise removal alone makes a voice thin.
/// </summary>
public static class VoiceCleaner
{
    private const string ModelFile = "voice.rnnn";

    /// <summary>Writes the network into the folder in which FFmpeg will be started, and returns the filters.</summary>
    public static string Prepare(string folder)
    {
        var path = Path.Combine(folder, ModelFile);
        if (!File.Exists(path))
        {
            using var from = typeof(VoiceCleaner).Assembly.GetManifestResourceStream(ModelFile)
                ?? throw new InvalidOperationException("The voice model is missing in the program.");
            using var to = File.Create(path);
            from.CopyTo(to);
        }
        return Filters;
    }

    /// <summary>
    /// The noise network is the slow step and uses one processor core. So a long voice is cut into pieces that are cleaned side by side. Each piece
    /// begins some seconds early, because the network has to get used to the noise; that beginning is thrown away. The pieces fit to the sample.
    /// </summary>
    /// <returns>The input for FFmpeg with the cleaned voice, for <see cref="Shape"/>. Empty: too short, or it did not work.</returns>
    public static async Task<string> CleanAsync(string ffmpeg, string wav, double seconds, string folder, Action<double> progress)
    {
        const int Rate = 48000, Block = 480, Early = 8 * Rate;
        try
        {
            int pieces = Math.Clamp(Environment.ProcessorCount, 1, 4);
            if (pieces < 2 || seconds < 60) return "";
            Prepare(folder);
            long each = (long)(seconds * Rate / pieces) / Block * Block;
            var done = new double[pieces];
            var name = Path.GetFileNameWithoutExtension(wav);
            var files = Enumerable.Range(0, pieces).Select(i => Path.Combine(folder, $"{name}-clean{i}.wav")).ToArray();
            var results = await Task.WhenAll(files.Select((file, i) =>
            {
                long from = i * each, early = Math.Max(0, from - Early), first = from - early + Delay;
                string end = i == pieces - 1 ? "" : $":end_sample={from + each + Delay + Block}", until = i == pieces - 1 ? "" : $":end_sample={first + each}";
                return Ffmpeg.RunAsync(ffmpeg, $"-hide_banner -loglevel error -nostats -progress pipe:1 -y -i {Ffmpeg.Quote(wav)} -af \"aformat=sample_fmts=fltp:channel_layouts=mono,aresample={Rate}," +
                    $"atrim=start_sample={early}{end},asetpts=PTS-STARTPTS,{Noise}atrim=start_sample={first}{until},asetpts=PTS-STARTPTS\" -c:a pcm_s16le -ar {Rate} -ac 1 -rf64 auto {Ffmpeg.Quote(file)}",
                    TimeSpan.FromHours(3), default, sec => { done[i] = Math.Min(sec, each / (double)Rate); progress(Math.Min(1, done.Sum() / seconds)); }, folder);
            }));
            if (results.Any(r => r.ExitCode != 0) || files.Any(f => !File.Exists(f))) return "";
            var list = Path.Combine(folder, name + "-clean.txt");
            await File.WriteAllLinesAsync(list, files.Select(f => $"file '{f.Replace("'", "'\\''")}'").Prepend("ffconcat version 1.0"));
            return $"-f concat -safe 0 -i {Ffmpeg.Quote(list)} ";
        }
        catch { return ""; } // then it is cleaned in one piece, as always
    }

    // asetnsamples: the noise filter works in blocks of 480 values and reads random memory when the last one is shorter,
    // heard as a loud crack at the very end. The first 12 ms are its own delay.
    private const int Delay = 576;
    private const string Noise = "highpass=f=65,asetnsamples=n=480:p=1,arnndn=m=" + ModelFile + ":mix=0.96,";

    /// <summary>What comes after the noise is gone.</summary>
    public const string Shape =
        "agate=threshold=0.006:ratio=3:range=0.15:attack=8:release=300:knee=3:detection=rms," +
        "equalizer=f=170:t=q:w=0.9:g=2.5,equalizer=f=3200:t=q:w=1:g=2,dynaudnorm=f=400:g=21:p=0.85:m=8:t=0.01," +
        "acompressor=threshold=0.2:ratio=2.5:attack=8:release=160:knee=4,alimiter=limit=0.89:level=0,pan=stereo|c0=c0|c1=c0";

    private const string Filters = "aformat=sample_fmts=fltp:channel_layouts=mono,aresample=48000," + Noise + "atrim=start=0.012,asetpts=PTS-STARTPTS," + Shape;
}

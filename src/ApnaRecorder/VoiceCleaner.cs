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

    // asetnsamples: the noise filter works in blocks of 480 values and reads random memory when the last one is shorter,
    // heard as a loud crack at the very end. The first 12 ms are its own delay.
    private const string Filters = "aformat=sample_fmts=fltp:channel_layouts=mono,aresample=48000,highpass=f=65,asetnsamples=n=480:p=1," +
        "arnndn=m=" + ModelFile + ":mix=0.96,atrim=start=0.012,asetpts=PTS-STARTPTS," +
        "agate=threshold=0.006:ratio=3:range=0.15:attack=8:release=300:knee=3:detection=rms," +
        "equalizer=f=170:t=q:w=0.9:g=2.5,equalizer=f=3200:t=q:w=1:g=2,dynaudnorm=f=400:g=21:p=0.85:m=8:t=0.01," +
        "acompressor=threshold=0.2:ratio=2.5:attack=8:release=160:knee=4,alimiter=limit=0.89:level=0,pan=stereo|c0=c0|c1=c0";
}

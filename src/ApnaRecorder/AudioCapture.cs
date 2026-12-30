using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ApnaRecorder;

/// <summary>Lists microphones and speakers/headphones through WASAPI.</summary>
public static class AudioDevices
{
    public static List<AudioDeviceInfo> Microphones() => List(DataFlow.Capture);
    public static List<AudioDeviceInfo> Speakers() => List(DataFlow.Render);

    private static List<AudioDeviceInfo> List(DataFlow flow)
    {
        var result = new List<AudioDeviceInfo>();
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                // One device with a broken driver must not hide all the others.
                try
                {
                    string name;
                    try { name = device.FriendlyName; } catch { name = flow == DataFlow.Capture ? "Microphone" : "Speaker"; }
                    result.Add(new AudioDeviceInfo(device.ID, name));
                }
                catch { /* skip this one */ }
            }
        }
        catch
        {
            // No audio service / no devices: the UI simply shows an empty list.
        }
        return result;
    }

    internal static MMDevice Resolve(string? deviceId, DataFlow flow)
    {
        var enumerator = new MMDeviceEnumerator();
        if (!string.IsNullOrEmpty(deviceId))
        {
            foreach (var device in enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
                if (device.ID == deviceId) return device;
        }
        // Headsets are often only the default for calls, and some PCs have no default at all.
        foreach (var role in new[] { Role.Multimedia, Role.Console, Role.Communications })
        {
            try { return enumerator.GetDefaultAudioEndpoint(flow, role); } catch { /* not set */ }
        }
        return enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active).FirstOrDefault()
            ?? throw new InvalidOperationException(flow == DataFlow.Capture ? "no microphone is connected" : "no speaker is connected");
    }
}

/// <summary>Plays a short sound file, for the microphone test.</summary>
public static class AudioPlayer
{
    /// <param name="speakerId">Null = the Windows default speakers.</param>
    public static async Task PlayAsync(string path, string? speakerId, float volume)
    {
        using var speaker = AudioDevices.Resolve(speakerId, DataFlow.Render);
        using var reader = new WaveFileReader(path);
        using var output = new WasapiOut(speaker, AudioClientShareMode.Shared, true, 200);
        var done = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, e) => done.TrySetResult(e.Exception);
        output.Init(new SampleToWaveProvider(new VolumeSampleProvider(reader.ToSampleProvider()) { Volume = volume }));
        output.Play();
        // A speaker that was just unplugged may never report the end.
        if (await Task.WhenAny(done.Task, Task.Delay(reader.TotalTime + TimeSpan.FromSeconds(3))) == done.Task && await done.Task is { } problem)
            throw problem;
    }
}

/// <summary>
/// Records one audio track (microphone, or system sound via WASAPI loopback)
/// to a WAV file. Loopback delivers no data while nothing is playing, so
/// silence is padded in from the clock; without that, audio would drift out
/// of sync with the video during quiet parts.
/// </summary>
public sealed class AudioTrackRecorder : IDisposable
{
    private WasapiCapture _capture;
    private readonly DataFlow _flow;
    private readonly string? _deviceId;
    private WaveFileWriter _writer = null!;
    private readonly Stopwatch _clock = new();
    private readonly object _lock = new();
    private WaveFormat _fileFormat = null!;
    private bool _floatInput;
    private byte[] _converted = Array.Empty<byte>();
    private long _bytesWritten;

    // Sound arrives in uneven lumps. Only a hole bigger than this is real silence;
    // filling smaller ones would put clicks into the voice.
    private const double GapToleranceSeconds = 0.12;
    private volatile bool _stopped;

    public string FilePath { get; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Recent peak level 0..1 (decays), for the animated level bars.</summary>
    public float PeakLevel { get; private set; }

    private AudioTrackRecorder(DataFlow flow, string? deviceId, string filePath)
    {
        _flow = flow;
        _deviceId = deviceId;
        FilePath = filePath;
        _capture = Open(flow, deviceId, null, OnDataAvailable, OnRecordingStopped, prepare: capture =>
        {
            _floatInput = capture.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat && capture.WaveFormat.BitsPerSample == 32;
            // 16-bit instead of 32-bit float: half the disk writing, and the 4 GB WAV limit is twice as far away.
            _fileFormat = _floatInput ? new WaveFormat(capture.WaveFormat.SampleRate, 16, capture.WaveFormat.Channels) : capture.WaveFormat;
            _writer?.Dispose(); // from a format that did not start
            _writer = new WaveFileWriter(filePath, _fileFormat);
            _bytesWritten = 0;
            StartedAtUtc = DateTime.UtcNow;
            _clock.Restart();
        });
    }

    public static AudioTrackRecorder StartMicrophone(string? deviceId, string filePath) => new(DataFlow.Capture, deviceId, filePath);
    public static AudioTrackRecorder StartSystemAudio(string? deviceId, string filePath) => new(DataFlow.Render, deviceId, filePath);

    /// <summary>
    /// Opens a device in its own format. Some Bluetooth and USB devices refuse that; then
    /// Windows is asked to convert to a common format. The chosen device is tried first, then the default one.
    /// </summary>
    /// <param name="only">Accept just this format (used to continue a file that has already begun).</param>
    internal static WasapiCapture Open(DataFlow flow, string? deviceId, WaveFormat? only,
        EventHandler<WaveInEventArgs> data, EventHandler<StoppedEventArgs>? stopped, Action<WasapiCapture>? prepare = null)
    {
        Exception? problem = null;
        var formats = only != null ? new WaveFormat?[] { only } : new WaveFormat?[] { null, new WaveFormat(48000, 16, 2), new WaveFormat(16000, 16, 1) };
        foreach (var id in deviceId == null ? new string?[] { null } : new[] { deviceId, null })
        foreach (var format in formats)
        {
            WasapiCapture? capture = null;
            try
            {
                var device = AudioDevices.Resolve(id, flow);
                capture = flow == DataFlow.Capture ? new WasapiCapture(device) : new WasapiLoopbackCapture(device);
                if (format != null) capture.WaveFormat = format;
                prepare?.Invoke(capture);
                capture.DataAvailable += data;
                capture.StartRecording();
                if (stopped != null) capture.RecordingStopped += stopped;
                return capture;
            }
            catch (Exception ex)
            {
                problem ??= ex; // the first reason is the interesting one
                try { capture?.Dispose(); } catch { /* never started */ }
            }
        }
        throw problem!;
    }

    /// <summary>Headset switched off or cable pulled during the recording: go on with whatever microphone is there.</summary>
    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        if (_stopped) return;
        PeakLevel = 0;
        _ = Task.Run(async () =>
        {
            while (!_stopped)
            {
                await Task.Delay(1000);
                try
                {
                    var next = Open(_flow, _deviceId, _floatInput ? WaveFormat.CreateIeeeFloatWaveFormat(_fileFormat.SampleRate, _fileFormat.Channels) : _fileFormat,
                        OnDataAvailable, OnRecordingStopped);
                    WasapiCapture unused;
                    lock (_lock)
                    {
                        unused = _stopped ? next : _capture;
                        if (!_stopped) _capture = next; // the gap is filled with silence by the clock
                    }
                    try { unused.Dispose(); } catch { /* device is gone */ }
                    return;
                }
                catch { /* nothing connected yet */ }
            }
        });
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (_stopped) return;
            if (e.BytesRecorded == 0) return;
            var (data, count, peak) = Convert(e.Buffer, e.BytesRecorded);
            PeakLevel = Math.Min(1f, Math.Max(peak, PeakLevel * 0.85f));

            // This block was heard during the time just before now, so silence is only
            // missing up to the moment where the block begins.
            double blockSeconds = count / (double)_fileFormat.AverageBytesPerSecond;
            double blockStart = _clock.Elapsed.TotalSeconds - blockSeconds;
            double written = _bytesWritten / (double)_fileFormat.AverageBytesPerSecond;
            if (blockStart - written > GapToleranceSeconds) PadSilenceTo(TimeSpan.FromSeconds(blockStart));
            _writer.Write(data, 0, count);
            _bytesWritten += count;
        }
    }

    private (byte[] Data, int Count, float Peak) Convert(byte[] buffer, int bytes)
    {
        if (!_floatInput)
        {
            float top = 0;
            if (_fileFormat.BitsPerSample == 16)
                foreach (short v in MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, bytes)))
                    top = Math.Max(top, Math.Abs(v / 32768f));
            return (buffer, bytes, top);
        }
        var input = MemoryMarshal.Cast<byte, float>(buffer.AsSpan(0, bytes));
        if (_converted.Length < input.Length * 2) _converted = new byte[input.Length * 2];
        var output = MemoryMarshal.Cast<byte, short>(_converted.AsSpan());
        float peak = 0;
        for (int i = 0; i < input.Length; i++)
        {
            float v = Math.Clamp(input[i], -1f, 1f);
            peak = Math.Max(peak, Math.Abs(v));
            output[i] = (short)(v * 32767f);
        }
        return (_converted, input.Length * 2, peak);
    }

    /// <summary>Writes silence so the WAV length matches real elapsed time.</summary>
    private void PadSilenceTo(TimeSpan elapsed)
    {
        var format = _fileFormat;
        long expected = (long)(elapsed.TotalSeconds * format.AverageBytesPerSecond);
        expected -= expected % format.BlockAlign;
        long missing = expected - _bytesWritten;
        if (missing <= 0) return;

        var silence = new byte[Math.Min(missing, format.AverageBytesPerSecond)]; // max 1s per write
        while (missing > 0)
        {
            int chunk = (int)Math.Min(missing, silence.Length);
            chunk -= chunk % format.BlockAlign;
            if (chunk <= 0) break;
            _writer.Write(silence, 0, chunk);
            _bytesWritten += chunk;
            missing -= chunk;
        }
    }

    /// <summary>Stops capture and pads the tail so the track is exactly <paramref name="duration"/> long.</summary>
    public void Stop(TimeSpan duration)
    {
        lock (_lock)
        {
            if (_stopped) return;
            _stopped = true;
        }
        PeakLevel = 0;
        lock (_lock)
        {
            try { _capture.StopRecording(); } catch { /* device may already be gone */ }
            PadSilenceTo(duration);
            _writer.Flush();
        }
    }

    public void Dispose()
    {
        try { _capture.Dispose(); } catch { /* ignore */ }
        try { _writer.Dispose(); } catch { /* ignore */ }
    }
}

using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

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
                result.Add(new AudioDeviceInfo(device.ID, device.FriendlyName));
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
        return enumerator.GetDefaultAudioEndpoint(flow, Role.Multimedia);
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
    private readonly WasapiCapture _capture;
    private readonly WaveFileWriter _writer;
    private readonly Stopwatch _clock = new();
    private readonly object _lock = new();
    private readonly WaveFormat _fileFormat;
    private readonly bool _floatInput;
    private byte[] _converted = Array.Empty<byte>();
    private long _bytesWritten;

    // Sound arrives in uneven lumps. Only a hole bigger than this is real silence;
    // filling smaller ones would put clicks into the voice.
    private const double GapToleranceSeconds = 0.12;
    private bool _stopped;

    public string FilePath { get; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Recent peak level 0..1 (decays), for the animated level bars.</summary>
    public float PeakLevel { get; private set; }

    private AudioTrackRecorder(WasapiCapture capture, string filePath)
    {
        _capture = capture;
        FilePath = filePath;
        var format = capture.WaveFormat;
        _floatInput = format.Encoding == WaveFormatEncoding.IeeeFloat && format.BitsPerSample == 32;
        // 16-bit instead of 32-bit float: half the disk writing, and the 4 GB WAV limit is twice as far away.
        _fileFormat = _floatInput ? new WaveFormat(format.SampleRate, 16, format.Channels) : format;
        _writer = new WaveFileWriter(filePath, _fileFormat);
        _capture.DataAvailable += OnDataAvailable;
    }

    public static AudioTrackRecorder StartMicrophone(string? deviceId, string filePath) =>
        Start(new WasapiCapture(AudioDevices.Resolve(deviceId, DataFlow.Capture)), filePath);

    public static AudioTrackRecorder StartSystemAudio(string? deviceId, string filePath) =>
        Start(new WasapiLoopbackCapture(AudioDevices.Resolve(deviceId, DataFlow.Render)), filePath);

    private static AudioTrackRecorder Start(WasapiCapture capture, string filePath)
    {
        var recorder = new AudioTrackRecorder(capture, filePath);
        recorder.StartedAtUtc = DateTime.UtcNow;
        recorder._clock.Start();
        capture.StartRecording();
        return recorder;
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
        try { _capture.StopRecording(); } catch { /* device may already be gone */ }
        lock (_lock)
        {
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

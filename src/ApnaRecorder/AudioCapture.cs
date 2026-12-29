using System.Diagnostics;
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
    private long _bytesWritten;
    private bool _stopped;

    public string FilePath { get; }
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>Recent peak level 0..1 (decays), for the animated level bars.</summary>
    public float PeakLevel { get; private set; }

    private AudioTrackRecorder(WasapiCapture capture, string filePath)
    {
        _capture = capture;
        FilePath = filePath;
        _writer = new WaveFileWriter(filePath, capture.WaveFormat);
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
            PadSilenceTo(_clock.Elapsed);
            float peak = PeakLevel * 0.85f;
            for (int i = 0; i + 3 < e.BytesRecorded; i += 16)
            {
                float sample = Math.Abs(BitConverter.ToSingle(e.Buffer, i));
                if (sample > peak) peak = sample;
            }
            PeakLevel = Math.Min(1f, peak);
            _writer.Write(e.Buffer, 0, e.BytesRecorded);
            _bytesWritten += e.BytesRecorded;
        }
    }

    /// <summary>Writes silence so the WAV length matches real elapsed time.</summary>
    private void PadSilenceTo(TimeSpan elapsed)
    {
        var format = _capture.WaveFormat;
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

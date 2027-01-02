using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace ApnaRecorder;

/// <summary>
/// Listens how loud the microphone and the PC are, for the bars on the page "Sound". Nothing is stored. It runs only while that page can be seen
/// and nothing is recorded; then the microphone is free again.
/// </summary>
public sealed class SoundLevels : IDisposable
{
    private readonly ManualResetEventSlim _stop = new();
    private float _mic, _pc;

    /// <summary>Loudest value since the last call, 0 to 1.</summary>
    public float TakeMic() => Interlocked.Exchange(ref _mic, 0);
    public float TakePc() => Interlocked.Exchange(ref _pc, 0);

    /// <summary>Why no microphone can be heard; empty while all is well.</summary>
    public volatile string Problem = "";

    /// <param name="mic">Null = not wanted.</param>
    public SoundLevels(AudioDeviceInfo? mic, AudioDeviceInfo? speaker)
    {
        // Opening a device can take seconds (Bluetooth), so the window does not wait for it.
        if (mic != null) new Thread(() => ListenToMic(mic.Id.Length > 0 ? mic.Id : null)) { IsBackground = true, Name = "Level microphone" }.Start();
        if (speaker != null) new Thread(() => ListenToPc(speaker.Id.Length > 0 ? speaker.Id : null)) { IsBackground = true, Name = "Level PC" }.Start();
    }

    private static void Raise(ref float value, float to) { if (to > Volatile.Read(ref value)) Volatile.Write(ref value, to); }

    private void ListenToMic(string? id)
    {
        while (!_stop.IsSet)
        {
            WasapiCapture? capture = null;
            try
            {
                using var ended = new ManualResetEventSlim();
                capture = AudioTrackRecorder.Open(DataFlow.Capture, id, null, (sender, e) =>
                {
                    var format = ((WasapiCapture)sender!).WaveFormat;
                    Raise(ref _mic, Peak(e.Buffer, e.BytesRecorded, format.BitsPerSample));
                }, (_, _) => ended.Set());
                Problem = "";
                WaitHandle.WaitAny(new[] { _stop.WaitHandle, ended.WaitHandle });
            }
            catch (Exception ex) { Problem = ex.Message; }
            finally { try { capture?.Dispose(); } catch { /* device is gone */ } }
            _stop.Wait(1500); // the device was pulled out: perhaps it comes back
        }
    }

    private static float Peak(byte[] buffer, int bytes, int bits)
    {
        float top = 0;
        if (bits == 32) { for (int i = 0; i + 4 <= bytes; i += 4) top = Math.Max(top, Math.Abs(BitConverter.ToSingle(buffer, i))); }
        else if (bits == 16) { for (int i = 0; i + 2 <= bytes; i += 2) top = Math.Max(top, Math.Abs(BitConverter.ToInt16(buffer, i) / 32768f)); }
        return float.IsFinite(top) ? Math.Min(1, top) : 0;
    }

    /// <summary>Windows knows the level of what it plays, so nothing has to be recorded for it.</summary>
    private void ListenToPc(string? id)
    {
        while (!_stop.IsSet)
        {
            try
            {
                using var speaker = AudioDevices.Resolve(id, DataFlow.Render);
                while (!_stop.Wait(40)) Raise(ref _pc, speaker.AudioMeterInformation.MasterPeakValue);
            }
            catch { /* unplugged: look again */ }
            _stop.Wait(1500);
        }
    }

    public void Dispose() => _stop.Set(); // both threads let their device go by themselves
}

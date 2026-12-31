using System.Runtime.InteropServices;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace ApnaRecorder;

/// <summary>What is wrong with the microphone or webcam, in words, and which Windows page fixes it.</summary>
public sealed record DeviceProblem(string Text, string? SettingsPage);

/// <summary>Finds out WHY no microphone or webcam shows up, instead of only saying "not detected".</summary>
public static class DeviceHelp
{
    private const string MicPrivacyPage = "ms-settings:privacy-microphone";
    private const string CameraPrivacyPage = "ms-settings:privacy-webcam";
    private const string RecordingDevicesPage = "mmsys.cpl"; // classic sound window, shows disabled devices

    /// <summary>Null when a microphone is ready to use.</summary>
    public static DeviceProblem? Microphone()
    {
        if (IsBlocked("microphone"))
            return new("Windows is blocking the microphone. Turn on \"Microphone access\" and " + Switch("microphone") + ".", MicPrivacyPage);
        int active = 0, disabled = 0, unplugged = 0;
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            foreach (var device in enumerator.EnumerateAudioEndPoints(DataFlow.Capture,
                         DeviceState.Active | DeviceState.Disabled | DeviceState.Unplugged))
            {
                if (device.State == DeviceState.Active) active++;
                else if (device.State == DeviceState.Disabled) disabled++;
                else unplugged++;
            }
        }
        catch (Exception ex)
        {
            return new("Windows Audio did not answer (" + ex.Message + "). Restart the PC, then try again.", null);
        }
        if (active > 0) return null;
        if (disabled > 0)
            return new("A microphone is there but switched off in Windows. Open the Recording tab, right-click the " +
                       "microphone and choose Enable.", RecordingDevicesPage);
        if (unplugged > 0)
            return new("This PC has a microphone socket, but nothing is plugged in. Connect a mic or headset " +
                       "(pink socket, or USB). It will appear here by itself.", null);
        return new("Windows sees no microphone at all. Connect a USB mic, a headset, or use a phone as a mic. " +
                   "It will appear here by itself.", null);
    }

    public static DeviceProblem Webcam() => IsBlocked("webcam")
        ? new("Windows is blocking the camera. Turn on \"Camera access\" and " + Switch("camera") + ".", CameraPrivacyPage)
        : new("Windows sees no camera. Connect a USB webcam; it will appear here by itself. If one is already connected, " +
              "try another USB port and check that Device Manager lists it under Cameras.", null);

    /// <summary>An app from the Store has its own switch, all other programs share one.</summary>
    public static string Switch(string device) => StorePackage.IsStore
        ? "the switch of ApnaRecorder in the list below it"
        : $"\"Let desktop apps access your {device}\"";

    /// <summary>Privacy switches: for the whole PC, for this user, and for this app or for normal desktop programs.</summary>
    public static bool IsBlocked(string capability)
    {
        const string store = @"SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
        return Denied(Registry.LocalMachine, store + capability)
            || Denied(Registry.CurrentUser, store + capability)
            || Denied(Registry.CurrentUser, store + capability + @"\" + (StorePackage.FamilyName ?? "NonPackaged"));
    }

    private static bool Denied(RegistryKey root, string path)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            return key?.GetValue("Value") as string == "Deny";
        }
        catch { return false; }
    }
}

/// <summary>Calls back when a microphone, headset or speaker is connected, removed, enabled or disabled.</summary>
public sealed class AudioDeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator? _enumerator;
    private readonly Action _changed;

    public AudioDeviceWatcher(Action changed)
    {
        _changed = changed;
        try
        {
            _enumerator = new MMDeviceEnumerator();
            _enumerator.RegisterEndpointNotificationCallback(this);
        }
        catch { _enumerator = null; /* the Detect button still works */ }
    }

    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => _changed();
    public void OnDeviceAdded(string deviceId) => _changed();
    public void OnDeviceRemoved(string deviceId) => _changed();
    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => _changed();
    public void OnPropertyValueChanged(string deviceId, PropertyKey key) { }

    public void Dispose()
    {
        try { _enumerator?.UnregisterEndpointNotificationCallback(this); _enumerator?.Dispose(); } catch { /* closing */ }
    }
}

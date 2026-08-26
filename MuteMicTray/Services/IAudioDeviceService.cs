using MuteMicTray.Models;

namespace MuteMicTray.Services;

internal interface IAudioDeviceService
{
    event EventHandler? DevicesChanged;

    event EventHandler<AudioMuteChangedEventArgs>? DeviceMuteChanged;

    IReadOnlyList<CaptureDeviceInfo> GetCaptureDevices();

    AudioMuteState GetMuteState();

    void RefreshDevices();

    bool SetAllDevicesMuted(bool muted, Guid eventContext);

    bool SetDeviceMuted(string deviceId, bool muted, Guid eventContext);
}

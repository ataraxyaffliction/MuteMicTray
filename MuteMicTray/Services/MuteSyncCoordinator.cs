using MuteMicTray.Models;

namespace MuteMicTray.Services;

public sealed class MuteSyncCoordinator : IDisposable
{
    private readonly AudioDeviceService _audioDeviceService;
    private bool _isApplying;
    private bool _isEnabled = true;

    public MuteSyncCoordinator(AudioDeviceService audioDeviceService)
    {
        _audioDeviceService = audioDeviceService;
        _audioDeviceService.DeviceMuteChanged += OnDeviceMuteChanged;
        _audioDeviceService.DevicesChanged += OnDevicesChanged;
    }

    public void Dispose()
    {
        _audioDeviceService.DeviceMuteChanged -= OnDeviceMuteChanged;
        _audioDeviceService.DevicesChanged -= OnDevicesChanged;
    }

    public void SetEnabled(bool enabled)
    {
        _isEnabled = enabled;
    }

    private void OnDevicesChanged(object? sender, EventArgs e)
    {
        if (!_isEnabled)
        {
            return;
        }

        ApplySynchronization();
    }

    private void OnDeviceMuteChanged(object? sender, AudioMuteChangedEventArgs e)
    {
        if (!_isEnabled
            || _isApplying
            || e.EventContext == AudioEventContexts.SyncCoordinator
            || e.EventContext == AudioEventContexts.HotkeyToggle)
        {
            return;
        }

        ApplySynchronization();
    }

    private void ApplySynchronization()
    {
        if (_isApplying)
        {
            return;
        }

        var targetMuted = _audioDeviceService.AnyDeviceMuted();

        try
        {
            _isApplying = true;
            _audioDeviceService.SetAllDevicesMuted(targetMuted, AudioEventContexts.SyncCoordinator);
        }
        catch
        {
            // Swallow callback-path errors to avoid terminating the tray process from COM notifications.
        }
        finally
        {
            _isApplying = false;
        }
    }
}

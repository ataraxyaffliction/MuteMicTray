using MuteMicTray.Models;

namespace MuteMicTray.Services;

internal sealed class MuteSyncCoordinator : IDisposable
{
    private readonly IAudioDeviceService _audioDeviceService;
    private readonly Action<Action> _queueOwnerAction;
    private bool? _desiredMuted;
    private bool _isEnabled;
    private bool _synchronizationQueued;
    private bool _disposed;

    public MuteSyncCoordinator(
        IAudioDeviceService audioDeviceService,
        Action<Action> queueOwnerAction)
    {
        ArgumentNullException.ThrowIfNull(audioDeviceService);
        ArgumentNullException.ThrowIfNull(queueOwnerAction);

        _audioDeviceService = audioDeviceService;
        _queueOwnerAction = queueOwnerAction;
        _audioDeviceService.DeviceMuteChanged += OnDeviceMuteChanged;
        _audioDeviceService.DevicesChanged += OnDevicesChanged;
    }

    public void SetEnabled(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_isEnabled == enabled)
        {
            return;
        }

        _isEnabled = enabled;
        _desiredMuted = null;

        if (enabled)
        {
            SynchronizeDevices();
        }
    }

    public bool SetMuted(bool muted)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_isEnabled)
        {
            return false;
        }

        _desiredMuted = muted;
        return _audioDeviceService.SetAllDevicesMuted(muted, AudioEventContexts.UserAction);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _isEnabled = false;
        _desiredMuted = null;
        _audioDeviceService.DeviceMuteChanged -= OnDeviceMuteChanged;
        _audioDeviceService.DevicesChanged -= OnDevicesChanged;
    }

    private void OnDevicesChanged(object? sender, EventArgs eventArgs)
    {
        if (_disposed || !_isEnabled)
        {
            return;
        }

        RequestSynchronization();
    }

    private void OnDeviceMuteChanged(object? sender, AudioMuteChangedEventArgs eventArgs)
    {
        if (_disposed
            || !_isEnabled
            || eventArgs.EventContext == AudioEventContexts.SyncCoordinator)
        {
            return;
        }

        _desiredMuted = eventArgs.IsMuted;
        if (eventArgs.EventContext != AudioEventContexts.UserAction)
        {
            RequestSynchronization();
        }
    }

    private void RequestSynchronization()
    {
        if (_synchronizationQueued)
        {
            return;
        }

        _synchronizationQueued = true;
        try
        {
            _queueOwnerAction(ProcessQueuedSynchronization);
        }
        catch
        {
            _synchronizationQueued = false;
            throw;
        }
    }

    private void ProcessQueuedSynchronization()
    {
        _synchronizationQueued = false;
        if (_disposed || !_isEnabled)
        {
            return;
        }

        SynchronizeDevices();
    }

    private void SynchronizeDevices()
    {
        bool? targetMuted = _desiredMuted ?? GetInitialTarget();
        if (!targetMuted.HasValue)
        {
            return;
        }

        _desiredMuted = targetMuted.Value;
        ApplyDesiredState(targetMuted.Value);
    }

    private bool? GetInitialTarget()
    {
        AudioMuteState state = _audioDeviceService.GetMuteState();
        return state switch
        {
            AudioMuteState.AllMuted => true,
            AudioMuteState.AllUnmuted => false,
            AudioMuteState.Mixed => true,
            AudioMuteState.Incomplete => true,
            _ => null
        };
    }

    private void ApplyDesiredState(bool muted)
    {
        AudioMuteState state = _audioDeviceService.GetMuteState();
        if ((muted && state == AudioMuteState.AllMuted)
            || (!muted && state == AudioMuteState.AllUnmuted)
            || state == AudioMuteState.NoDevices)
        {
            return;
        }

        bool succeeded = _audioDeviceService.SetAllDevicesMuted(
            muted,
            AudioEventContexts.SyncCoordinator);
        if (!succeeded)
        {
            Logger.Error("Failed to synchronize all microphones.");
        }
    }

}

using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray.Tests.Services;

public sealed class MuteSyncCoordinatorTests
{
    [Fact]
    public void Constructor_LeavesSynchronizationDisabled()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.Mixed };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);

        audioService.RaiseMuteChanged(true, Guid.NewGuid());
        audioService.RaiseDevicesChanged();

        Assert.Empty(audioService.SetAllCalls);
    }

    [Fact]
    public void SetEnabled_WhenStateIsMixed_UsesMutedSafetyTarget()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.Mixed };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);

        coordinator.SetEnabled(true);

        MuteCall call = Assert.Single(audioService.SetAllCalls);
        Assert.True(call.Muted);
        Assert.Equal(AudioEventContexts.SyncCoordinator, call.EventContext);
    }

    [Fact]
    public void ExternalMuteChange_PropagatesLatestState()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.AllUnmuted };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);
        coordinator.SetEnabled(true);
        audioService.SetAllCalls.Clear();
        audioService.MuteState = AudioMuteState.Mixed;

        audioService.RaiseMuteChanged(true, Guid.NewGuid());

        MuteCall call = Assert.Single(audioService.SetAllCalls);
        Assert.True(call.Muted);
        Assert.Equal(AudioEventContexts.SyncCoordinator, call.EventContext);
    }

    [Fact]
    public void OwnMuteChange_DoesNotRecurse()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.AllMuted };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);
        coordinator.SetEnabled(true);
        audioService.SetAllCalls.Clear();
        audioService.MuteState = AudioMuteState.Mixed;

        audioService.RaiseMuteChanged(false, AudioEventContexts.SyncCoordinator);

        Assert.Empty(audioService.SetAllCalls);
    }

    [Fact]
    public void DevicesChanged_ReappliesRememberedTarget()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.AllUnmuted };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);
        coordinator.SetEnabled(true);
        audioService.SetAllCalls.Clear();
        audioService.MuteState = AudioMuteState.Mixed;

        audioService.RaiseDevicesChanged();

        MuteCall call = Assert.Single(audioService.SetAllCalls);
        Assert.False(call.Muted);
        Assert.Equal(AudioEventContexts.SyncCoordinator, call.EventContext);
    }

    [Fact]
    public void SetMuted_WhenEnabled_TracksUserTarget()
    {
        FakeAudioDeviceService audioService = new() { MuteState = AudioMuteState.AllUnmuted };
        using MuteSyncCoordinator coordinator = new(audioService, InvokeImmediately);
        coordinator.SetEnabled(true);
        audioService.SetAllCalls.Clear();

        bool result = coordinator.SetMuted(true);

        Assert.True(result);
        MuteCall call = Assert.Single(audioService.SetAllCalls);
        Assert.True(call.Muted);
        Assert.Equal(AudioEventContexts.UserAction, call.EventContext);
    }

    [Fact]
    public void DevicesChanged_WhenRefreshReenters_CoalescesWithoutRecursion()
    {
        Queue<Action> queuedActions = new();
        FakeAudioDeviceService audioService = new()
        {
            MuteState = AudioMuteState.AllUnmuted,
            RaiseDevicesChangedOnSet = true
        };
        using MuteSyncCoordinator coordinator = new(
            audioService,
            action => queuedActions.Enqueue(action));
        coordinator.SetEnabled(true);
        audioService.MuteState = AudioMuteState.Mixed;

        audioService.RaiseDevicesChanged();
        audioService.RaiseDevicesChanged();

        Action firstPass = Assert.Single(queuedActions);
        Assert.Same(firstPass, queuedActions.Dequeue());
        firstPass();
        Assert.Single(audioService.SetAllCalls);

        Action secondPass = Assert.Single(queuedActions);
        Assert.Same(secondPass, queuedActions.Dequeue());
        secondPass();
        Assert.Single(audioService.SetAllCalls);
        Assert.Empty(queuedActions);
    }

    private sealed class FakeAudioDeviceService : IAudioDeviceService
    {
        public event EventHandler? DevicesChanged;

        public event EventHandler<AudioMuteChangedEventArgs>? DeviceMuteChanged;

        public AudioMuteState MuteState { get; set; }

        public List<MuteCall> SetAllCalls { get; } = [];

        public bool RaiseDevicesChangedOnSet { get; set; }

        public IReadOnlyList<CaptureDeviceInfo> GetCaptureDevices()
        {
            return Array.Empty<CaptureDeviceInfo>();
        }

        public AudioMuteState GetMuteState()
        {
            return MuteState;
        }

        public void RefreshDevices()
        {
        }

        public bool SetAllDevicesMuted(bool muted, Guid eventContext)
        {
            SetAllCalls.Add(new MuteCall(muted, eventContext));
            MuteState = muted ? AudioMuteState.AllMuted : AudioMuteState.AllUnmuted;
            if (RaiseDevicesChangedOnSet)
            {
                RaiseDevicesChanged();
            }

            return true;
        }

        public bool SetDeviceMuted(string deviceId, bool muted, Guid eventContext)
        {
            return true;
        }

        public void RaiseDevicesChanged()
        {
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }

        public void RaiseMuteChanged(bool muted, Guid eventContext)
        {
            DeviceMuteChanged?.Invoke(
                this,
                new AudioMuteChangedEventArgs("device", muted, eventContext));
        }
    }

    private sealed record MuteCall(bool Muted, Guid EventContext);

    private static void InvokeImmediately(Action action)
    {
        action();
    }
}

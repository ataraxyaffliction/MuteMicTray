namespace MuteMicTray.Models;

internal sealed class AudioMuteChangedEventArgs : EventArgs
{
    public AudioMuteChangedEventArgs(string deviceId, bool isMuted, Guid eventContext)
    {
        DeviceId = deviceId;
        IsMuted = isMuted;
        EventContext = eventContext;
    }

    public string DeviceId { get; }

    public bool IsMuted { get; }

    public Guid EventContext { get; }
}

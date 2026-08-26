namespace MuteMicTray.Services;

internal static class AudioEventContexts
{
    public static readonly Guid UserAction = Guid.NewGuid();
    public static readonly Guid SyncCoordinator = Guid.NewGuid();
}

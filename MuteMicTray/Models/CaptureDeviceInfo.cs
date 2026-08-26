namespace MuteMicTray.Models;

internal sealed record CaptureDeviceInfo(string Id, string DisplayName, bool IsMuted, bool IsDefault);

namespace MuteMicTray.Models;

public sealed record AppSettings(
    string? SelectedDeviceId,
    HotkeyGesture ToggleHotkey,
    HotkeyGesture MuteHotkey,
    HotkeyGesture UnmuteHotkey,
    MuteTargetMode MuteTargetMode);

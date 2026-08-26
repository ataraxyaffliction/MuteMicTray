namespace MuteMicTray.Models;

internal enum HotkeySlot
{
    Toggle = 1,
    Mute = 2,
    Unmute = 3
}

internal sealed class HotkeyPressedEventArgs : EventArgs
{
    public HotkeyPressedEventArgs(HotkeySlot slot)
    {
        Slot = slot;
    }

    public HotkeySlot Slot { get; }
}

internal sealed record HotkeyBindings(
    HotkeyGesture Toggle,
    HotkeyGesture Mute,
    HotkeyGesture Unmute)
{
    public static HotkeyBindings Empty { get; } = new(
        HotkeyGesture.Empty,
        HotkeyGesture.Empty,
        HotkeyGesture.Empty);

    public HotkeyGesture Get(HotkeySlot slot)
    {
        return slot switch
        {
            HotkeySlot.Toggle => Toggle,
            HotkeySlot.Mute => Mute,
            HotkeySlot.Unmute => Unmute,
            _ => throw new ArgumentOutOfRangeException(nameof(slot))
        };
    }
}

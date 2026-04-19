using MuteMicTray.Services;

namespace MuteMicTray.Models;

public sealed record HotkeyGesture(KeyModifiers Modifiers, Keys Key)
{
    public static HotkeyGesture Empty { get; } = new(KeyModifiers.None, Keys.None);

    public override string ToString()
    {
        if (Modifiers == KeyModifiers.None || Key == Keys.None)
        {
            return string.Empty;
        }

        var parts = new List<string>();

        if (Modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(KeyModifiers.Win))
        {
            parts.Add("Win");
        }

        parts.Add(Key.ToString());
        return string.Join("+", parts);
    }

    public bool IsEmpty => Modifiers == KeyModifiers.None || Key == Keys.None;
}

using System.Windows.Forms;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray.Tests.Models;

public sealed class HotkeyGestureTests
{
    [Fact]
    public void ToString_WhenGestureHasModifiers_FormatsInStableOrder()
    {
        HotkeyGesture gesture = new(
            KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Win,
            Keys.M);

        Assert.Equal("Ctrl+Alt+Shift+Win+M", gesture.ToString());
    }

    [Theory]
    [InlineData(0u, Keys.M)]
    [InlineData(2u, Keys.None)]
    public void IsEmpty_WhenModifierOrKeyIsMissing_ReturnsTrue(
        uint modifiers,
        Keys key)
    {
        HotkeyGesture gesture = new((KeyModifiers)modifiers, key);

        Assert.True(gesture.IsEmpty);
    }

    [Fact]
    public void Empty_ReturnsEmptyText()
    {
        Assert.Equal(string.Empty, HotkeyGesture.Empty.ToString());
    }
}

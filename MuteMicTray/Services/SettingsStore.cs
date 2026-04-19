using System.Text.Json;
using MuteMicTray.Models;

namespace MuteMicTray.Services;

public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public SettingsStore()
    {
        var appDataPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MuteMicTray");

        Directory.CreateDirectory(appDataPath);
        _settingsPath = Path.Combine(appDataPath, "settings.json");
    }

    public AppSettings Load()
    {
        if (!File.Exists(_settingsPath))
        {
            return CreateDefaultSettings();
        }

        try
        {
            var json = File.ReadAllText(_settingsPath);
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;

            var selectedDeviceId = root.TryGetProperty("SelectedDeviceId", out var selectedDeviceElement)
                ? selectedDeviceElement.GetString()
                : null;

            var mode = root.TryGetProperty("MuteTargetMode", out var modeElement)
                && modeElement.TryGetInt32(out var modeValue)
                && Enum.IsDefined(typeof(MuteTargetMode), modeValue)
                ? (MuteTargetMode)modeValue
                : MuteTargetMode.AllDevices;

            var legacyHotkey = ReadHotkey(root, "Hotkey");
            var toggleHotkey = ReadHotkey(root, "ToggleHotkey") ?? legacyHotkey ?? HotkeyGesture.Empty;
            var muteHotkey = ReadHotkey(root, "MuteHotkey") ?? HotkeyGesture.Empty;
            var unmuteHotkey = ReadHotkey(root, "UnmuteHotkey") ?? HotkeyGesture.Empty;

            return new AppSettings(selectedDeviceId, toggleHotkey, muteHotkey, unmuteHotkey, mode);
        }
        catch
        {
            return CreateDefaultSettings();
        }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, SerializerOptions);
        File.WriteAllText(_settingsPath, json);
    }

    private static AppSettings CreateDefaultSettings()
    {
        return new AppSettings(
            null,
            HotkeyGesture.Empty,
            HotkeyGesture.Empty,
            HotkeyGesture.Empty,
            MuteTargetMode.AllDevices);
    }

    private static HotkeyGesture? ReadHotkey(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out var hotkeyElement) || hotkeyElement.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!hotkeyElement.TryGetProperty("Modifiers", out var modifiersElement)
            || !hotkeyElement.TryGetProperty("Key", out var keyElement))
        {
            return null;
        }

        var modifiers = (KeyModifiers)modifiersElement.GetUInt32();
        var key = (Keys)keyElement.GetInt32();
        return new HotkeyGesture(modifiers, key);
    }
}

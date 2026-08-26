using System.Text;
using System.Text.Json;
using MuteMicTray.Models;

namespace MuteMicTray.Services;

internal enum SettingsLoadStatus
{
    Loaded = 0,
    Missing = 1,
    Migrated = 2,
    LegacyLoadedWithoutMigration = 3,
    RecoveredFromBackup = 4,
    ResetInvalid = 5
}

internal sealed record SettingsLoadResult(
    AppSettings Settings,
    SettingsLoadStatus Status,
    string? PreservedInvalidFilePath,
    string? WarningMessage);

internal sealed class SettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private readonly object _sync = new();
    private readonly string _settingsPath;
    private readonly string? _legacySettingsPath;

    public SettingsStore()
        : this(
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MuteMicTray",
                "settings.json"),
            Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "MuteMicTray",
                "settings.json"))
    {
    }

    internal SettingsStore(string settingsPath, string? legacySettingsPath = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsPath);
        _settingsPath = Path.GetFullPath(settingsPath);
        _legacySettingsPath = string.IsNullOrWhiteSpace(legacySettingsPath)
            ? null
            : Path.GetFullPath(legacySettingsPath);
    }

    public AppSettings Load()
    {
        return LoadWithResult().Settings;
    }

    public SettingsLoadResult LoadWithResult()
    {
        lock (_sync)
        {
            if (File.Exists(_settingsPath))
            {
                return LoadCurrentSettings();
            }

            if (_legacySettingsPath is not null && File.Exists(_legacySettingsPath))
            {
                AppSettings migratedSettings;
                try
                {
                    migratedSettings = ReadSettings(_legacySettingsPath);
                }
                catch (Exception exception) when (IsInvalidSettingsException(exception))
                {
                    Logger.Error(exception, "Legacy settings file is invalid.");
                    return new SettingsLoadResult(
                        CreateDefaultSettings(),
                        SettingsLoadStatus.ResetInvalid,
                        _legacySettingsPath,
                        "Legacy settings were invalid and defaults were loaded.");
                }

                try
                {
                    SaveCore(migratedSettings);
                    return new SettingsLoadResult(
                        migratedSettings,
                        SettingsLoadStatus.Migrated,
                        null,
                        null);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    Logger.Error(exception, "Failed to migrate settings to LocalApplicationData.");
                    return new SettingsLoadResult(
                        migratedSettings,
                        SettingsLoadStatus.LegacyLoadedWithoutMigration,
                        null,
                        $"Legacy settings were loaded but could not be migrated: {exception.Message}");
                }
            }

            return new SettingsLoadResult(
                CreateDefaultSettings(),
                SettingsLoadStatus.Missing,
                null,
                null);
        }
    }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateSettings(settings);

        lock (_sync)
        {
            SaveCore(settings);
        }
    }

    internal static AppSettings CreateDefaultSettings()
    {
        return new AppSettings(
            null,
            HotkeyGesture.Empty,
            HotkeyGesture.Empty,
            HotkeyGesture.Empty,
            MuteTargetMode.AllDevices);
    }

    internal static void ValidateSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        if (!Enum.IsDefined(settings.MuteTargetMode))
        {
            throw new ArgumentOutOfRangeException(nameof(settings), "Unknown mute target mode.");
        }

        if (settings.SelectedDeviceId is not null
            && string.IsNullOrWhiteSpace(settings.SelectedDeviceId))
        {
            throw new ArgumentException("Selected device ID cannot be empty.", nameof(settings));
        }

        ValidateHotkey(settings.ToggleHotkey, nameof(settings.ToggleHotkey));
        ValidateHotkey(settings.MuteHotkey, nameof(settings.MuteHotkey));
        ValidateHotkey(settings.UnmuteHotkey, nameof(settings.UnmuteHotkey));

        HashSet<HotkeyGesture> uniqueHotkeys = [];
        foreach (HotkeyGesture hotkey in new[]
                 {
                     settings.ToggleHotkey,
                     settings.MuteHotkey,
                     settings.UnmuteHotkey
                 })
        {
            if (!hotkey.IsEmpty && !uniqueHotkeys.Add(hotkey))
            {
                throw new ArgumentException("Hotkeys must be unique.", nameof(settings));
            }
        }
    }

    private SettingsLoadResult LoadCurrentSettings()
    {
        try
        {
            return new SettingsLoadResult(
                ReadSettings(_settingsPath),
                SettingsLoadStatus.Loaded,
                null,
                null);
        }
        catch (Exception exception) when (exception is JsonException
                                          or InvalidOperationException
                                          or FormatException
                                          or OverflowException
                                          or ArgumentException)
        {
            Logger.Error(exception, "Settings file is invalid.");
            string? preservedPath = PreserveInvalidSettings();
            string backupPath = _settingsPath + ".bak";

            if (File.Exists(backupPath))
            {
                try
                {
                    AppSettings backupSettings = ReadSettings(backupPath);
                    SaveCore(backupSettings);
                    return new SettingsLoadResult(
                        backupSettings,
                        SettingsLoadStatus.RecoveredFromBackup,
                        preservedPath,
                        "Invalid settings were replaced with the last valid backup.");
                }
                catch (Exception backupException) when (backupException is JsonException
                                                        or InvalidOperationException
                                                        or FormatException
                                                        or OverflowException
                                                        or ArgumentException
                                                        or IOException
                                                        or UnauthorizedAccessException)
                {
                    Logger.Error(backupException, "Settings backup could not be recovered.");
                }
            }

            if (preservedPath is not null)
            {
                Logger.Error($"Invalid settings were preserved at '{preservedPath}'.");
            }

            return new SettingsLoadResult(
                CreateDefaultSettings(),
                SettingsLoadStatus.ResetInvalid,
                preservedPath,
                "Settings were invalid and defaults were loaded.");
        }
    }

    private static AppSettings ReadSettings(string path)
    {
        string json = File.ReadAllText(path);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Settings root must be a JSON object.");
        }

        string? selectedDeviceId = ReadSelectedDeviceId(root);

        MuteTargetMode mode = ReadMuteTargetMode(root);

        HotkeyGesture? legacyHotkey = ReadHotkey(root, "Hotkey");
        HotkeyGesture toggleHotkey = ReadHotkey(root, "ToggleHotkey")
                                        ?? legacyHotkey
                                        ?? HotkeyGesture.Empty;
        HotkeyGesture muteHotkey = ReadHotkey(root, "MuteHotkey") ?? HotkeyGesture.Empty;
        HotkeyGesture unmuteHotkey = ReadHotkey(root, "UnmuteHotkey") ?? HotkeyGesture.Empty;

        AppSettings settings = new(
            selectedDeviceId,
            toggleHotkey,
            muteHotkey,
            unmuteHotkey,
            mode);
        ValidateSettings(settings);
        return settings;
    }

    private void SaveCore(AppSettings settings)
    {
        string? settingsDirectory = Path.GetDirectoryName(_settingsPath);
        if (string.IsNullOrWhiteSpace(settingsDirectory))
        {
            throw new InvalidOperationException("Settings path has no parent directory.");
        }

        Directory.CreateDirectory(settingsDirectory);
        string temporaryPath = Path.Combine(
            settingsDirectory,
            $"settings.{Guid.NewGuid():N}.tmp");
        string backupPath = _settingsPath + ".bak";
        string json = JsonSerializer.Serialize(settings, SerializerOptions);

        try
        {
            using (FileStream stream = new(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       4096,
                       FileOptions.WriteThrough))
            using (StreamWriter writer = new(stream, new UTF8Encoding(false)))
            {
                writer.Write(json);
                writer.Flush();
                stream.Flush(true);
            }

            if (File.Exists(_settingsPath))
            {
                File.Replace(temporaryPath, _settingsPath, backupPath, true);
            }
            else
            {
                File.Move(temporaryPath, _settingsPath);
            }
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Logger.Error(exception, "Failed to remove a temporary settings file.");
            }
        }
    }

    private string? PreserveInvalidSettings()
    {
        if (!File.Exists(_settingsPath))
        {
            return null;
        }

        string? directory = Path.GetDirectoryName(_settingsPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            return null;
        }

        string preservedPath = Path.Combine(
            directory,
            $"settings.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}-{Guid.NewGuid():N}.json");

        try
        {
            File.Move(_settingsPath, preservedPath);
            return preservedPath;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Logger.Error(exception, "Failed to preserve invalid settings.");
            return null;
        }
    }

    private static HotkeyGesture? ReadHotkey(JsonElement root, string propertyName)
    {
        if (!root.TryGetProperty(propertyName, out JsonElement hotkeyElement))
        {
            return null;
        }

        if (hotkeyElement.ValueKind != JsonValueKind.Object
            || !hotkeyElement.TryGetProperty("Modifiers", out JsonElement modifiersElement)
            || !hotkeyElement.TryGetProperty("Key", out JsonElement keyElement)
            || !modifiersElement.TryGetUInt32(out uint modifiersValue)
            || !keyElement.TryGetInt32(out int keyValue))
        {
            throw new JsonException($"Hotkey '{propertyName}' is malformed.");
        }

        HotkeyGesture gesture = new((KeyModifiers)modifiersValue, (Keys)keyValue);
        ValidateHotkey(gesture, propertyName);
        return gesture;
    }

    private static string? ReadSelectedDeviceId(JsonElement root)
    {
        if (!root.TryGetProperty("SelectedDeviceId", out JsonElement element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("SelectedDeviceId must be a string or null.");
        }

        return element.GetString();
    }

    private static MuteTargetMode ReadMuteTargetMode(JsonElement root)
    {
        if (!root.TryGetProperty("MuteTargetMode", out JsonElement element))
        {
            return MuteTargetMode.AllDevices;
        }

        if (!element.TryGetInt32(out int value)
            || !Enum.IsDefined(typeof(MuteTargetMode), value))
        {
            throw new JsonException("MuteTargetMode is invalid.");
        }

        return (MuteTargetMode)value;
    }

    private static void ValidateHotkey(HotkeyGesture hotkey, string parameterName)
    {
        const KeyModifiers allowedModifiers = KeyModifiers.Alt
                                              | KeyModifiers.Control
                                              | KeyModifiers.Shift
                                              | KeyModifiers.Win;
        if ((hotkey.Modifiers & ~allowedModifiers) != 0)
        {
            throw new ArgumentException("Hotkey contains unknown modifiers.", parameterName);
        }

        if (hotkey.Modifiers == KeyModifiers.None && hotkey.Key == Keys.None)
        {
            return;
        }

        Keys keyCode = hotkey.Key & Keys.KeyCode;
        int keyValue = (int)keyCode;
        if (hotkey.Modifiers == KeyModifiers.None
            || hotkey.Key != keyCode
            || keyValue <= 0
            || keyValue > byte.MaxValue
            || keyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.F12)
        {
            throw new ArgumentException("Hotkey is invalid.", parameterName);
        }
    }

    private static bool IsInvalidSettingsException(Exception exception)
    {
        return exception is JsonException
            or InvalidOperationException
            or FormatException
            or OverflowException
            or ArgumentException;
    }
}

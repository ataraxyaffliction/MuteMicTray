using System.Windows.Forms;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray.Tests.Services;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly string _rootPath = Path.Combine(
        Path.GetTempPath(),
        $"MuteMicTray.Tests.{Guid.NewGuid():N}");

    [Fact]
    public void Load_WhenSettingsAreMissing_ReturnsDefaultsWithoutCreatingDirectory()
    {
        string settingsPath = Path.Combine(_rootPath, "current", "settings.json");
        SettingsStore store = new(settingsPath);

        SettingsLoadResult result = store.LoadWithResult();
        AppSettings settings = result.Settings;

        Assert.Equal(SettingsLoadStatus.Missing, result.Status);
        Assert.Equal(MuteTargetMode.AllDevices, settings.MuteTargetMode);
        Assert.Null(settings.SelectedDeviceId);
        Assert.True(settings.ToggleHotkey.IsEmpty);
        Assert.False(Directory.Exists(Path.GetDirectoryName(settingsPath)));
    }

    [Fact]
    public void SaveAndLoad_RoundTripsSettingsAndLeavesNoTemporaryFile()
    {
        string settingsPath = Path.Combine(_rootPath, "current", "settings.json");
        SettingsStore store = new(settingsPath);
        AppSettings expected = CreateSettings("device-one", Keys.M);

        store.Save(expected);
        AppSettings actual = store.Load();

        Assert.Equal(expected, actual);
        string directory = Path.GetDirectoryName(settingsPath)!;
        Assert.Empty(Directory.GetFiles(directory, "*.tmp"));
    }

    [Fact]
    public void Load_WhenCurrentFileIsCorrupt_RecoversBackupAndPreservesCorruptFile()
    {
        string settingsPath = Path.Combine(_rootPath, "current", "settings.json");
        SettingsStore store = new(settingsPath);
        AppSettings backupSettings = CreateSettings("first-device", Keys.M);
        AppSettings replacedSettings = CreateSettings("second-device", Keys.N);
        store.Save(backupSettings);
        store.Save(replacedSettings);
        File.WriteAllText(settingsPath, "{not-json");

        SettingsLoadResult result = store.LoadWithResult();
        AppSettings recovered = result.Settings;

        Assert.Equal(SettingsLoadStatus.RecoveredFromBackup, result.Status);
        Assert.Equal(backupSettings, recovered);
        string directory = Path.GetDirectoryName(settingsPath)!;
        Assert.Single(Directory.GetFiles(directory, "settings.corrupt-*.json"));
    }

    [Fact]
    public void Load_WhenLegacySettingsExist_MigratesWithoutDeletingLegacyFile()
    {
        string currentPath = Path.Combine(_rootPath, "current", "settings.json");
        string legacyPath = Path.Combine(_rootPath, "legacy", "settings.json");
        AppSettings expected = CreateSettings("legacy-device", Keys.T);
        SettingsStore legacyStore = new(legacyPath);
        legacyStore.Save(expected);
        SettingsStore store = new(currentPath, legacyPath);

        SettingsLoadResult result = store.LoadWithResult();
        AppSettings actual = result.Settings;

        Assert.Equal(SettingsLoadStatus.Migrated, result.Status);
        Assert.Equal(expected, actual);
        Assert.True(File.Exists(currentPath));
        Assert.True(File.Exists(legacyPath));
    }

    [Fact]
    public void Save_WhenHotkeysAreDuplicated_RejectsSettings()
    {
        string settingsPath = Path.Combine(_rootPath, "current", "settings.json");
        SettingsStore store = new(settingsPath);
        HotkeyGesture duplicate = new(KeyModifiers.Control, Keys.M);
        AppSettings settings = new(
            null,
            duplicate,
            duplicate,
            HotkeyGesture.Empty,
            MuteTargetMode.AllDevices);

        Assert.Throws<ArgumentException>(() => store.Save(settings));
        Assert.False(File.Exists(settingsPath));
    }

    [Fact]
    public void Load_WhenAHotkeyPropertyIsMalformed_UsesDefaultsAndPreservesFile()
    {
        string settingsPath = Path.Combine(_rootPath, "current", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settingsPath)!);
        File.WriteAllText(
            settingsPath,
            """
            {
              "SelectedDeviceId": null,
              "ToggleHotkey": "invalid",
              "MuteTargetMode": 1
            }
            """);
        SettingsStore store = new(settingsPath);

        SettingsLoadResult result = store.LoadWithResult();

        Assert.Equal(SettingsLoadStatus.ResetInvalid, result.Status);
        Assert.Equal(MuteTargetMode.AllDevices, result.Settings.MuteTargetMode);
        Assert.NotNull(result.PreservedInvalidFilePath);
        Assert.True(File.Exists(result.PreservedInvalidFilePath));
        Assert.False(File.Exists(settingsPath));
    }

    [Fact]
    public void Load_WhenLegacySettingsAreInvalid_UsesDefaultsWithoutDeletingLegacyFile()
    {
        string currentPath = Path.Combine(_rootPath, "current", "settings.json");
        string legacyPath = Path.Combine(_rootPath, "legacy", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyPath)!);
        File.WriteAllText(legacyPath, "invalid");
        SettingsStore store = new(currentPath, legacyPath);

        SettingsLoadResult result = store.LoadWithResult();

        Assert.Equal(SettingsLoadStatus.ResetInvalid, result.Status);
        Assert.Equal(MuteTargetMode.AllDevices, result.Settings.MuteTargetMode);
        Assert.Equal(legacyPath, result.PreservedInvalidFilePath);
        Assert.True(File.Exists(legacyPath));
        Assert.False(File.Exists(currentPath));
    }

    public void Dispose()
    {
        if (Directory.Exists(_rootPath))
        {
            Directory.Delete(_rootPath, true);
        }
    }

    private static AppSettings CreateSettings(string deviceId, Keys key)
    {
        return new AppSettings(
            deviceId,
            new HotkeyGesture(KeyModifiers.Control, key),
            HotkeyGesture.Empty,
            HotkeyGesture.Empty,
            MuteTargetMode.SelectedDevice);
    }
}

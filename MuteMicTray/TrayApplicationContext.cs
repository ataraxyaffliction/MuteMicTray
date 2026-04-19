using System.Drawing;
using System.ComponentModel;
using System.Reflection;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray;

public sealed class TrayApplicationContext : ApplicationContext
{
    private const int ToggleHotkeyId = 1;
    private const int MuteHotkeyId = 2;
    private const int UnmuteHotkeyId = 3;
    private const string MutedIconResourceName = "MuteMicTray.Assets.Icons.tray-muted.ico";
    private const string UnmutedIconResourceName = "MuteMicTray.Assets.Icons.tray-unmuted.ico";

    private readonly Control _uiDispatcher;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly SettingsStore _settingsStore;
    private readonly AudioDeviceService _audioDeviceService;
    private readonly HotkeyService _hotkeyService;
    private readonly MuteSyncCoordinator _muteSyncCoordinator;
    private readonly Icon _fallbackIcon;
    private readonly Icon? _mutedIcon;
    private readonly Icon? _unmutedIcon;
    private AppSettings _settings;

    public TrayApplicationContext()
    {
        Logger.Info("TrayApplicationContext starting.");
        _uiDispatcher = new Control();
        _uiDispatcher.CreateControl();

        _settingsStore = new SettingsStore();
        _settings = _settingsStore.Load();
        _audioDeviceService = new AudioDeviceService();
        _hotkeyService = new HotkeyService();
        _muteSyncCoordinator = new MuteSyncCoordinator(_audioDeviceService);
        _fallbackIcon = SystemIcons.Application;
        _mutedIcon = TryLoadTrayIcon(MutedIconResourceName);
        _unmutedIcon = TryLoadTrayIcon(UnmutedIconResourceName);

        _contextMenu = new ContextMenuStrip();

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _contextMenu,
            Icon = _fallbackIcon,
            Text = "MuteMicTray",
            Visible = true
        };
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                SafeUiAction(ToggleMute);
            }
        };

        _audioDeviceService.DevicesChanged += (_, _) => PostToUi(() => SafeUiAction(() =>
        {
            EnsureSelectedDevice();
            RebuildMenu();
            UpdateTrayState();
        }));
        _audioDeviceService.DeviceMuteChanged += (_, _) => PostToUi(() => SafeUiAction(UpdateTrayState));
        _hotkeyService.HotkeyPressed += (_, hotkeyId) =>
        {
            if (hotkeyId == ToggleHotkeyId)
            {
                PostToUi(() => SafeUiAction(ToggleMute));
            }
            else if (hotkeyId == MuteHotkeyId)
            {
                PostToUi(() => SafeUiAction(() => SetMuted(true, false)));
            }
            else if (hotkeyId == UnmuteHotkeyId)
            {
                PostToUi(() => SafeUiAction(() => SetMuted(false, false)));
            }
        };

        _audioDeviceService.RefreshDevices();
        EnsureSelectedDevice();
        ApplyMuteTargetMode();
        SafeUiAction(ApplyHotkeyRegistration);
        RebuildMenu();
        UpdateTrayState();
        Logger.Info("TrayApplicationContext started.");
    }

    protected override void ExitThreadCore()
    {
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _muteSyncCoordinator.Dispose();
        _hotkeyService.Dispose();
        _audioDeviceService.Dispose();
        _uiDispatcher.Dispose();
        base.ExitThreadCore();
    }

    private void ToggleMute()
    {
        var selected = GetSelectedDevice();
        if (selected is null)
        {
            return;
        }

        SetMuted(!GetCurrentMuteState(), true);
    }

    private void EnsureSelectedDevice()
    {
        var devices = _audioDeviceService.GetCaptureDevices();
        if (devices.Count == 0)
        {
            if (_settings.SelectedDeviceId is not null)
            {
                _settings = _settings with { SelectedDeviceId = null };
                SaveSettings();
            }

            return;
        }

        if (_settings.SelectedDeviceId is not null && devices.Any(device => device.Id == _settings.SelectedDeviceId))
        {
            return;
        }

        _settings = _settings with { SelectedDeviceId = devices[0].Id };
        SaveSettings();
    }

    private CaptureDeviceInfo? GetSelectedDevice()
    {
        return _settings.SelectedDeviceId is null
            ? null
            : _audioDeviceService.GetCaptureDevices().FirstOrDefault(device => device.Id == _settings.SelectedDeviceId);
    }

    private void RebuildMenu()
    {
        var selected = GetSelectedDevice();

        _contextMenu.SuspendLayout();
        _contextMenu.Items.Clear();

        _contextMenu.Items.Add(new ToolStripMenuItem(BuildToggleMenuText(), null, (_, _) => SafeUiAction(ToggleMute))
        {
            Enabled = selected is not null
        });
        _contextMenu.Items.Add(new ToolStripSeparator());
        if (_settings.MuteTargetMode == MuteTargetMode.SelectedDevice)
        {
            _contextMenu.Items.Add(new ToolStripMenuItem($"Microphone: {selected?.DisplayName ?? "None"}") { Enabled = false });
        }
        _contextMenu.Items.Add(new ToolStripMenuItem($"Mode: {BuildModeText()}") { Enabled = false });
        _contextMenu.Items.Add(new ToolStripMenuItem($"Status: {BuildStatusText()}") { Enabled = false });
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(new ToolStripMenuItem("Settings", null, (_, _) => SafeUiAction(OpenSettings)));
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()));
        _contextMenu.ResumeLayout();
    }

    private void ApplyMuteTargetMode()
    {
        _muteSyncCoordinator.SetEnabled(_settings.MuteTargetMode == MuteTargetMode.AllDevices);
    }

    private void ApplyHotkeyRegistration()
    {
        _hotkeyService.Register(ToggleHotkeyId, _settings.ToggleHotkey.Modifiers, _settings.ToggleHotkey.Key);
        _hotkeyService.Register(MuteHotkeyId, _settings.MuteHotkey.Modifiers, _settings.MuteHotkey.Key);
        _hotkeyService.Register(UnmuteHotkeyId, _settings.UnmuteHotkey.Modifiers, _settings.UnmuteHotkey.Key);
    }

    private void RefreshDevices()
    {
        _audioDeviceService.RefreshDevices();
        EnsureSelectedDevice();
        RebuildMenu();
        UpdateTrayState();
    }

    private void UpdateTrayState()
    {
        var text = BuildTrayTooltipText();
        _notifyIcon.Icon = GetTrayIconForCurrentState();
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
        RebuildMenu();
    }

    private string BuildStatusText()
    {
        if (_audioDeviceService.GetCaptureDevices().Count == 0)
        {
            return "No active microphone";
        }

        return GetCurrentMuteState() ? "Muted" : "Unmuted";
    }

    private void SaveSettings()
    {
        _settingsStore.Save(_settings);
    }

    private void PostToUi(Action action)
    {
        if (_uiDispatcher.IsDisposed)
        {
            return;
        }

        if (_uiDispatcher.InvokeRequired)
        {
            _uiDispatcher.BeginInvoke(action);
            return;
        }

        action();
    }

    private void SafeUiAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Logger.Error(ex, "UI action failed.");
            ShowError(ex);
        }
    }

    private static void ShowError(Exception ex)
    {
        MessageBox.Show(
            ex.Message,
            "MuteMicTray error",
            MessageBoxButtons.OK,
            MessageBoxIcon.Error);
    }

    private string BuildModeText()
    {
        return _settings.MuteTargetMode == MuteTargetMode.AllDevices
            ? "All microphones"
            : "Selected microphone";
    }

    private void OpenSettings()
    {
        using var form = new SettingsForm(_settings, _audioDeviceService.GetCaptureDevices());
        form.RefreshDevicesRequested += (_, _) =>
        {
            RefreshDevices();
            form.SetDevices(_audioDeviceService.GetCaptureDevices(), _settings.SelectedDeviceId);
        };
        form.SettingsChanged += (_, nextSettings) => ApplySettings(nextSettings, form);
        form.ShowDialog();
    }

    private void ApplySettings(AppSettings nextSettings, SettingsForm? form = null)
    {
        nextSettings = EnsureSettingsDeviceSelection(nextSettings);
        var previousSettings = _settings;

        try
        {
            if (HaveHotkeysChanged(previousSettings, nextSettings))
            {
                RegisterHotkeys(nextSettings);
            }

            _settings = nextSettings;
            SaveSettings();
            ApplyMuteTargetMode();
            RebuildMenu();
            UpdateTrayState();
        }
        catch (Win32Exception ex)
        {
            Logger.Error(ex, "Hotkey registration failed.");
            MessageBox.Show(
                $"Unable to register hotkey: {ex.Message}",
                "Hotkey registration failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);

            RegisterHotkeys(previousSettings);
            form?.LoadSettings(previousSettings, _audioDeviceService.GetCaptureDevices());
        }
    }

    private AppSettings EnsureSettingsDeviceSelection(AppSettings settings)
    {
        var devices = _audioDeviceService.GetCaptureDevices();
        if (devices.Count == 0)
        {
            return settings with { SelectedDeviceId = null };
        }

        var selectedDeviceId = settings.SelectedDeviceId;
        if (selectedDeviceId is not null && devices.Any(device => device.Id == selectedDeviceId))
        {
            return settings;
        }

        return settings with { SelectedDeviceId = devices[0].Id };
    }

    private void SetMuted(bool muted, bool useToggleContext)
    {
        var selected = GetSelectedDevice();
        if (selected is null)
        {
            return;
        }

        var eventContext = useToggleContext ? AudioEventContexts.HotkeyToggle : AudioEventContexts.SyncCoordinator;
        if (_settings.MuteTargetMode == MuteTargetMode.AllDevices)
        {
            _audioDeviceService.SetAllDevicesMuted(muted, eventContext);
        }
        else
        {
            _audioDeviceService.SetDeviceMuted(selected.Id, muted, eventContext);
        }

        UpdateTrayState();
    }

    private bool GetCurrentMuteState()
    {
        return _settings.MuteTargetMode == MuteTargetMode.AllDevices
            ? _audioDeviceService.AnyDeviceMuted()
            : GetSelectedDevice()?.IsMuted == true;
    }

    private string BuildToggleMenuText()
    {
        var action = GetCurrentMuteState() ? "Unmute" : "Mute";
        var target = _settings.MuteTargetMode == MuteTargetMode.AllDevices ? "all" : "selected";
        return $"{action} {target}";
    }

    private string BuildTrayTooltipText()
    {
        if (_settings.MuteTargetMode == MuteTargetMode.AllDevices)
        {
            return $"{BuildModeText()} - {BuildStatusText()}";
        }

        var selected = GetSelectedDevice();
        return $"{BuildModeText()} - {selected?.DisplayName ?? "None"} - {BuildStatusText()}";
    }

    private void RegisterHotkeys(AppSettings settings)
    {
        _hotkeyService.Register(ToggleHotkeyId, settings.ToggleHotkey.Modifiers, settings.ToggleHotkey.Key);
        _hotkeyService.Register(MuteHotkeyId, settings.MuteHotkey.Modifiers, settings.MuteHotkey.Key);
        _hotkeyService.Register(UnmuteHotkeyId, settings.UnmuteHotkey.Modifiers, settings.UnmuteHotkey.Key);
    }

    private static bool HaveHotkeysChanged(AppSettings left, AppSettings right)
    {
        return left.ToggleHotkey != right.ToggleHotkey
            || left.MuteHotkey != right.MuteHotkey
            || left.UnmuteHotkey != right.UnmuteHotkey;
    }

    private Icon GetTrayIconForCurrentState()
    {
        if (_audioDeviceService.GetCaptureDevices().Count == 0)
        {
            return _fallbackIcon;
        }

        if (GetCurrentMuteState())
        {
            return _mutedIcon ?? _fallbackIcon;
        }

        return _unmutedIcon ?? _fallbackIcon;
    }

    private static Icon? TryLoadTrayIcon(string resourceName)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            return null;
        }

        try
        {
            return new Icon(stream);
        }
        catch
        {
            return null;
        }
    }
}

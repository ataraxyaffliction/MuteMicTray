using System.Drawing;
using System.Reflection;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray;

internal sealed class TrayApplicationContext : ApplicationContext
{
    private const string MutedIconResourceName = "MuteMicTray.Assets.Icons.tray-muted.ico";
    private const string UnmutedIconResourceName = "MuteMicTray.Assets.Icons.tray-unmuted.ico";
    private readonly Control _uiDispatcher;
    private readonly Icon _fallbackIcon = SystemIcons.Application;
    private NotifyIcon _notifyIcon = null!;
    private ContextMenuStrip _contextMenu = null!;
    private ToolStripMenuItem _toggleMenuItem = null!;
    private ToolStripMenuItem _microphoneMenuItem = null!;
    private ToolStripMenuItem _modeMenuItem = null!;
    private ToolStripMenuItem _statusMenuItem = null!;
    private SettingsStore _settingsStore = null!;
    private AudioDeviceService _audioDeviceService = null!;
    private HotkeyService _hotkeyService = null!;
    private MuteSyncCoordinator _muteSyncCoordinator = null!;
    private Icon? _mutedIcon;
    private Icon? _unmutedIcon;
    private SettingsForm? _settingsForm;
    private AppSettings _settings = SettingsStore.CreateDefaultSettings();
    private bool _eventsSubscribed;
    private bool _isExiting;
    private bool _isDisposed;

    public TrayApplicationContext()
    {
        Logger.Info("TrayApplicationContext starting.");
        _uiDispatcher = new Control();
        IntPtr dispatcherHandle = _uiDispatcher.Handle;
        if (dispatcherHandle == IntPtr.Zero)
        {
            throw new InvalidOperationException("Unable to create the UI dispatcher window.");
        }

        try
        {
            _settingsStore = new SettingsStore();
            SettingsLoadResult settingsLoadResult = _settingsStore.LoadWithResult();
            _settings = settingsLoadResult.Settings;
            _mutedIcon = TryLoadTrayIcon(MutedIconResourceName);
            _unmutedIcon = TryLoadTrayIcon(UnmutedIconResourceName);
            CreateTrayUi();
            ShowSettingsLoadWarning(settingsLoadResult);

            _audioDeviceService = new AudioDeviceService(QueueOnUi);
            _hotkeyService = new HotkeyService();
            _muteSyncCoordinator = new MuteSyncCoordinator(
                _audioDeviceService,
                QueueOnUi);
            SubscribeEvents();

            ApplyInitialHotkeys();
            RefreshInitialDevices();
            _muteSyncCoordinator.SetEnabled(
                _settings.MuteTargetMode == MuteTargetMode.AllDevices);
            UpdateTrayState();
            _notifyIcon.Visible = true;
            Logger.Info("TrayApplicationContext started.");
        }
        catch
        {
            DisposeResources();
            throw;
        }
    }

    protected override void ExitThreadCore()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;
        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
        }

        _settingsForm?.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeResources();
        }

        base.Dispose(disposing);
    }

    private void CreateTrayUi()
    {
        _toggleMenuItem = new ToolStripMenuItem("Mute", null, OnToggleMenuClick);
        _microphoneMenuItem = new ToolStripMenuItem { Enabled = false };
        _modeMenuItem = new ToolStripMenuItem { Enabled = false };
        _statusMenuItem = new ToolStripMenuItem { Enabled = false };
        ToolStripMenuItem settingsMenuItem = new("Settings", null, OnSettingsMenuClick);
        ToolStripMenuItem exitMenuItem = new("Exit", null, OnExitMenuClick);

        _contextMenu = new ContextMenuStrip();
        _contextMenu.Items.AddRange(new ToolStripItem[]
        {
            _toggleMenuItem,
            new ToolStripSeparator(),
            _microphoneMenuItem,
            _modeMenuItem,
            _statusMenuItem,
            new ToolStripSeparator(),
            settingsMenuItem,
            new ToolStripSeparator(),
            exitMenuItem
        });

        _notifyIcon = new NotifyIcon
        {
            ContextMenuStrip = _contextMenu,
            Icon = _fallbackIcon,
            Text = "MuteMicTray",
            Visible = false
        };
        _notifyIcon.MouseClick += OnNotifyIconMouseClick;
    }

    private void SubscribeEvents()
    {
        _audioDeviceService.DevicesChanged += OnAudioDevicesChanged;
        _audioDeviceService.DeviceMuteChanged += OnAudioDeviceMuteChanged;
        _hotkeyService.HotkeyPressed += OnHotkeyPressed;
        _eventsSubscribed = true;
    }

    private void ApplyInitialHotkeys()
    {
        try
        {
            _hotkeyService.Apply(ToHotkeyBindings(_settings));
        }
        catch (HotkeyApplyException exception)
        {
            Logger.Error(exception, "Initial hotkey registration failed.");
            MessageBox.Show(
                $"A configured global hotkey could not be registered: {exception.Gesture}",
                "Hotkey unavailable",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private static void ShowSettingsLoadWarning(SettingsLoadResult result)
    {
        if (result.WarningMessage is null)
        {
            return;
        }

        string message = result.WarningMessage;
        if (result.PreservedInvalidFilePath is not null)
        {
            message += Environment.NewLine
                       + Environment.NewLine
                       + $"The invalid file was preserved at:{Environment.NewLine}{result.PreservedInvalidFilePath}";
        }

        MessageBox.Show(
            message,
            "MuteMicTray settings",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
    }

    private void RefreshInitialDevices()
    {
        try
        {
            _audioDeviceService.RefreshDevices();
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Initial microphone refresh failed.");
            MessageBox.Show(
                exception.Message,
                "Microphone initialization failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }

    private void OnNotifyIconMouseClick(object? sender, MouseEventArgs eventArgs)
    {
        if (eventArgs.Button == MouseButtons.Left)
        {
            SafeUiAction(ToggleMute);
        }
    }

    private void OnToggleMenuClick(object? sender, EventArgs eventArgs)
    {
        SafeUiAction(ToggleMute);
    }

    private void OnSettingsMenuClick(object? sender, EventArgs eventArgs)
    {
        SafeUiAction(OpenSettings);
    }

    private void OnExitMenuClick(object? sender, EventArgs eventArgs)
    {
        ExitThread();
    }

    private void OnAudioDevicesChanged(object? sender, EventArgs eventArgs)
    {
        ExecutePostedAction(() =>
        {
            IReadOnlyList<CaptureDeviceInfo> devices = _audioDeviceService.GetCaptureDevices();
            _settingsForm?.RefreshDeviceList(devices);
            UpdateTrayState(devices, _audioDeviceService.GetMuteState());
        });
    }

    private void OnAudioDeviceMuteChanged(
        object? sender,
        AudioMuteChangedEventArgs eventArgs)
    {
        ExecutePostedAction(UpdateTrayState);
    }

    private void OnHotkeyPressed(object? sender, HotkeyPressedEventArgs eventArgs)
    {
        switch (eventArgs.Slot)
        {
            case HotkeySlot.Toggle:
                SafeUiAction(ToggleMute);
                break;
            case HotkeySlot.Mute:
                SafeUiAction(() => SetMuted(true));
                break;
            case HotkeySlot.Unmute:
                SafeUiAction(() => SetMuted(false));
                break;
            default:
                Logger.Error($"Unknown hotkey slot: {eventArgs.Slot}.");
                break;
        }
    }

    private void OnSettingsFormClosed(object? sender, FormClosedEventArgs eventArgs)
    {
        if (_settingsForm is not null)
        {
            _settingsForm.FormClosed -= OnSettingsFormClosed;
            _settingsForm = null;
        }
    }

    private void ToggleMute()
    {
        if (_settings.MuteTargetMode == MuteTargetMode.AllDevices)
        {
            AudioMuteState state = _audioDeviceService.GetMuteState();
            if (state == AudioMuteState.NoDevices)
            {
                return;
            }

            SetMuted(state != AudioMuteState.AllMuted);
            return;
        }

        CaptureDeviceInfo? selectedDevice = GetSelectedDevice(
            _audioDeviceService.GetCaptureDevices());
        if (selectedDevice is not null)
        {
            SetMuted(!selectedDevice.IsMuted);
        }
    }

    private void SetMuted(bool muted)
    {
        bool succeeded;
        if (_settings.MuteTargetMode == MuteTargetMode.AllDevices)
        {
            succeeded = _muteSyncCoordinator.SetMuted(muted);
        }
        else
        {
            CaptureDeviceInfo? selectedDevice = GetSelectedDevice(
                _audioDeviceService.GetCaptureDevices());
            if (selectedDevice is null)
            {
                return;
            }

            succeeded = _audioDeviceService.SetDeviceMuted(
                selectedDevice.Id,
                muted,
                AudioEventContexts.UserAction);
        }

        UpdateTrayState();
        if (!succeeded)
        {
            throw new InvalidOperationException("Windows could not update every requested microphone mute state.");
        }
    }

    private void OpenSettings()
    {
        if (_settingsForm is not null && !_settingsForm.IsDisposed)
        {
            if (_settingsForm.WindowState == FormWindowState.Minimized)
            {
                _settingsForm.WindowState = FormWindowState.Normal;
            }

            _settingsForm.Activate();
            return;
        }

        _settingsForm = new SettingsForm(
            _settings,
            _audioDeviceService.GetCaptureDevices(),
            TryApplySettings,
            RefreshDevicesForSettings);
        _settingsForm.FormClosed += OnSettingsFormClosed;
        _settingsForm.Show();
        _settingsForm.Activate();
    }

    private SettingsApplyResult TryApplySettings(AppSettings candidate)
    {
        try
        {
            SettingsStore.ValidateSettings(candidate);
        }
        catch (ArgumentException exception)
        {
            return new SettingsApplyResult(
                false,
                MapSettingsField(exception.ParamName),
                exception.Message,
                false);
        }

        AppSettings previousSettings = _settings;
        HotkeyBindings previousBindings = ToHotkeyBindings(previousSettings);

        try
        {
            _hotkeyService.Apply(ToHotkeyBindings(candidate));
        }
        catch (HotkeyApplyException exception)
        {
            Logger.Error(exception, "Hotkey registration failed.");
            return new SettingsApplyResult(
                false,
                MapHotkeyField(exception.Slot),
                exception.Message,
                !exception.RollbackSucceeded);
        }
        catch (ArgumentException exception)
        {
            Logger.Error(exception, "Hotkey validation failed.");
            return new SettingsApplyResult(false, SettingsField.None, exception.Message, false);
        }

        try
        {
            _settingsStore.Save(candidate);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Settings save failed.");
            bool runtimeStateUncertain = !TryRestoreHotkeys(previousBindings);
            return new SettingsApplyResult(
                false,
                SettingsField.None,
                $"Unable to save settings: {exception.Message}",
                runtimeStateUncertain);
        }

        _settings = candidate;
        _muteSyncCoordinator.SetEnabled(
            candidate.MuteTargetMode == MuteTargetMode.AllDevices);
        UpdateTrayState();
        return new SettingsApplyResult(true, SettingsField.None, null, false);
    }

    private bool TryRestoreHotkeys(HotkeyBindings previousBindings)
    {
        try
        {
            _hotkeyService.Apply(previousBindings);
            return true;
        }
        catch (Exception rollbackException)
        {
            Logger.Error(rollbackException, "Hotkey rollback failed.");
            try
            {
                _hotkeyService.Clear();
            }
            catch (Exception clearException)
            {
                Logger.Error(clearException, "Failed to disable hotkeys after rollback failure.");
            }

            return false;
        }
    }

    private DeviceRefreshResult RefreshDevicesForSettings()
    {
        try
        {
            _audioDeviceService.RefreshDevices();
            return new DeviceRefreshResult(
                true,
                _audioDeviceService.GetCaptureDevices(),
                null);
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Manual microphone refresh failed.");
            return new DeviceRefreshResult(false, Array.Empty<CaptureDeviceInfo>(), exception.Message);
        }
    }

    private void UpdateTrayState()
    {
        IReadOnlyList<CaptureDeviceInfo> devices = _audioDeviceService.GetCaptureDevices();
        UpdateTrayState(devices, _audioDeviceService.GetMuteState());
    }

    private void UpdateTrayState(
        IReadOnlyList<CaptureDeviceInfo> devices,
        AudioMuteState aggregateState)
    {
        CaptureDeviceInfo? selectedDevice = GetSelectedDevice(devices);
        bool isAllMode = _settings.MuteTargetMode == MuteTargetMode.AllDevices;
        bool canToggle = isAllMode
            ? aggregateState != AudioMuteState.NoDevices && devices.Count > 0
            : selectedDevice is not null;
        bool isMuted = isAllMode
            ? aggregateState == AudioMuteState.AllMuted
            : selectedDevice?.IsMuted == true;
        string statusText = BuildStatusText(devices, selectedDevice, aggregateState);

        _toggleMenuItem.Enabled = canToggle;
        _toggleMenuItem.Text = BuildToggleMenuText(isMuted, isAllMode);
        _microphoneMenuItem.Visible = !isAllMode;
        _microphoneMenuItem.Text = $"Microphone: {selectedDevice?.DisplayName ?? "Unavailable"}";
        _modeMenuItem.Text = $"Mode: {(isAllMode ? "All microphones" : "Selected microphone")}";
        _statusMenuItem.Text = $"Status: {statusText}";

        _notifyIcon.Icon = canToggle
            ? isMuted ? _mutedIcon ?? _fallbackIcon : _unmutedIcon ?? _fallbackIcon
            : _fallbackIcon;

        string tooltip = isAllMode
            ? $"All microphones - {statusText}"
            : $"Selected microphone - {selectedDevice?.DisplayName ?? "Unavailable"} - {statusText}";
        _notifyIcon.Text = tooltip.Length > 63 ? tooltip[..63] : tooltip;
    }

    private string BuildStatusText(
        IReadOnlyList<CaptureDeviceInfo> devices,
        CaptureDeviceInfo? selectedDevice,
        AudioMuteState aggregateState)
    {
        if (_settings.MuteTargetMode == MuteTargetMode.AllDevices)
        {
            return aggregateState switch
            {
                AudioMuteState.NoDevices => "No active microphone",
                AudioMuteState.AllMuted => "Muted",
                AudioMuteState.AllUnmuted => "Unmuted",
                AudioMuteState.Mixed => "Mixed",
                AudioMuteState.Incomplete => "Some microphones unavailable",
                _ => "Unknown"
            };
        }

        if (devices.Count == 0)
        {
            return "No active microphone";
        }

        if (selectedDevice is null)
        {
            return "Selected microphone unavailable";
        }

        return selectedDevice.IsMuted ? "Muted" : "Unmuted";
    }

    private CaptureDeviceInfo? GetSelectedDevice(IReadOnlyList<CaptureDeviceInfo> devices)
    {
        string? selectedDeviceId = _settings.SelectedDeviceId;
        return selectedDeviceId is null
            ? null
            : devices.FirstOrDefault(device => string.Equals(
                device.Id,
                selectedDeviceId,
                StringComparison.Ordinal));
    }

    private static string BuildToggleMenuText(bool isMuted, bool isAllMode)
    {
        string action = isMuted ? "Unmute" : "Mute";
        string target = isAllMode ? "all" : "selected";
        return $"{action} {target}";
    }

    private static HotkeyBindings ToHotkeyBindings(AppSettings settings)
    {
        return new HotkeyBindings(
            settings.ToggleHotkey,
            settings.MuteHotkey,
            settings.UnmuteHotkey);
    }

    private static SettingsField MapHotkeyField(HotkeySlot slot)
    {
        return slot switch
        {
            HotkeySlot.Toggle => SettingsField.ToggleHotkey,
            HotkeySlot.Mute => SettingsField.MuteHotkey,
            HotkeySlot.Unmute => SettingsField.UnmuteHotkey,
            _ => SettingsField.None
        };
    }

    private static SettingsField MapSettingsField(string? parameterName)
    {
        return parameterName switch
        {
            nameof(AppSettings.ToggleHotkey) => SettingsField.ToggleHotkey,
            nameof(AppSettings.MuteHotkey) => SettingsField.MuteHotkey,
            nameof(AppSettings.UnmuteHotkey) => SettingsField.UnmuteHotkey,
            _ => SettingsField.None
        };
    }

    private void QueueOnUi(Action action)
    {
        if (_isExiting || _isDisposed)
        {
            return;
        }

        if (_uiDispatcher.IsDisposed || !_uiDispatcher.IsHandleCreated)
        {
            throw new InvalidOperationException("The UI dispatcher is unavailable.");
        }

        try
        {
            _uiDispatcher.BeginInvoke(new Action(() => ExecutePostedAction(action)));
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            if (!_isExiting && !_isDisposed)
            {
                Logger.Error(exception, "Failed to queue microphone synchronization.");
                throw;
            }
        }
    }

    private static void SafeUiAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "UI action failed.");
            MessageBox.Show(
                exception.Message,
                "MuteMicTray error",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
        }
    }

    private static void ExecutePostedAction(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Posted UI action failed.");
        }
    }

    private static Icon? TryLoadTrayIcon(string resourceName)
    {
        try
        {
            using Stream? stream = Assembly.GetExecutingAssembly()
                .GetManifestResourceStream(resourceName);
            if (stream is null)
            {
                return null;
            }

            using Icon sourceIcon = new(stream);
            return (Icon)sourceIcon.Clone();
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Unable to load tray icon '{resourceName}'.");
            return null;
        }
    }

    private void DisposeResources()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _isExiting = true;

        if (_notifyIcon is not null)
        {
            _notifyIcon.Visible = false;
            _notifyIcon.MouseClick -= OnNotifyIconMouseClick;
        }

        if (_settingsForm is not null)
        {
            _settingsForm.FormClosed -= OnSettingsFormClosed;
            TryDispose(_settingsForm, "settings form");
            _settingsForm = null;
        }

        if (_eventsSubscribed)
        {
            _audioDeviceService.DevicesChanged -= OnAudioDevicesChanged;
            _audioDeviceService.DeviceMuteChanged -= OnAudioDeviceMuteChanged;
            _hotkeyService.HotkeyPressed -= OnHotkeyPressed;
            _eventsSubscribed = false;
        }

        TryDispose(_muteSyncCoordinator, "mute synchronization coordinator");
        TryDispose(_hotkeyService, "hotkey service");
        TryDispose(_audioDeviceService, "audio device service");
        TryDispose(_notifyIcon, "tray icon");
        TryDispose(_contextMenu, "tray menu");
        TryDispose(_mutedIcon, "muted icon");
        TryDispose(_unmutedIcon, "unmuted icon");
        TryDispose(_uiDispatcher, "UI dispatcher");
    }

    private static void TryDispose(IDisposable? resource, string resourceName)
    {
        if (resource is null)
        {
            return;
        }

        try
        {
            resource.Dispose();
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Failed to dispose {resourceName}.");
        }
    }
}

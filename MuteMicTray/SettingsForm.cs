using System.ComponentModel;
using System.Drawing;
using MuteMicTray.Interop;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray;

internal enum SettingsField
{
    None = 0,
    Mode = 1,
    Device = 2,
    ToggleHotkey = 3,
    MuteHotkey = 4,
    UnmuteHotkey = 5
}

internal sealed record SettingsApplyResult(
    bool Success,
    SettingsField Field,
    string? ErrorMessage,
    bool RuntimeStateUncertain);

internal sealed record DeviceRefreshResult(
    bool Success,
    IReadOnlyList<CaptureDeviceInfo> Devices,
    string? ErrorMessage);

internal delegate SettingsApplyResult ApplySettingsHandler(AppSettings settings);

internal delegate DeviceRefreshResult RefreshDevicesHandler();

internal sealed class SettingsForm : Form
{
    private readonly ApplySettingsHandler _applySettings;
    private readonly RefreshDevicesHandler _refreshDevices;
    private readonly ComboBox _modeComboBox;
    private readonly ComboBox _deviceComboBox;
    private readonly Button _refreshDevicesButton;
    private readonly HotkeyTextBox _toggleHotkeyTextBox;
    private readonly HotkeyTextBox _muteHotkeyTextBox;
    private readonly HotkeyTextBox _unmuteHotkeyTextBox;
    private readonly Button _applyButton;
    private readonly Button _cancelButton;
    private bool _isLoading;

    public SettingsForm(
        AppSettings initialSettings,
        IReadOnlyList<CaptureDeviceInfo> initialDevices,
        ApplySettingsHandler applySettings,
        RefreshDevicesHandler refreshDevices)
    {
        ArgumentNullException.ThrowIfNull(initialSettings);
        ArgumentNullException.ThrowIfNull(initialDevices);
        ArgumentNullException.ThrowIfNull(applySettings);
        ArgumentNullException.ThrowIfNull(refreshDevices);

        _applySettings = applySettings;
        _refreshDevices = refreshDevices;

        Text = "MuteMicTray settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(500, 260);

        Label modeLabel = new()
        {
            AutoSize = true,
            Location = new Point(12, 18),
            Text = "Mute mode"
        };

        _modeComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(150, 14),
            Size = new Size(338, 23)
        };
        _modeComboBox.Items.Add(new ModeItem(MuteTargetMode.SelectedDevice, "Only selected microphone"));
        _modeComboBox.Items.Add(new ModeItem(MuteTargetMode.AllDevices, "All microphones"));
        _modeComboBox.SelectedIndexChanged += OnModeChanged;

        Label deviceLabel = new()
        {
            AutoSize = true,
            Location = new Point(12, 58),
            Text = "Selected device"
        };

        _deviceComboBox = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            Location = new Point(150, 54),
            Size = new Size(300, 23)
        };

        _refreshDevicesButton = new Button
        {
            Location = new Point(458, 53),
            Size = new Size(30, 25),
            Text = "\u21BB",
            UseVisualStyleBackColor = true
        };
        _refreshDevicesButton.Click += OnRefreshDevicesClick;

        Label toggleHotkeyLabel = new()
        {
            AutoSize = true,
            Location = new Point(12, 98),
            Text = "Toggle hotkey"
        };

        _toggleHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 94),
            Size = new Size(338, 23)
        };

        Label muteHotkeyLabel = new()
        {
            AutoSize = true,
            Location = new Point(12, 138),
            Text = "Mute hotkey"
        };

        _muteHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 134),
            Size = new Size(338, 23)
        };

        Label unmuteHotkeyLabel = new()
        {
            AutoSize = true,
            Location = new Point(12, 178),
            Text = "Unmute hotkey"
        };

        _unmuteHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 174),
            Size = new Size(338, 23)
        };

        _applyButton = new Button
        {
            Location = new Point(332, 223),
            Size = new Size(75, 25),
            Text = "Apply",
            UseVisualStyleBackColor = true
        };
        _applyButton.Click += OnApplyClick;

        _cancelButton = new Button
        {
            DialogResult = DialogResult.Cancel,
            Location = new Point(413, 223),
            Size = new Size(75, 25),
            Text = "Cancel",
            UseVisualStyleBackColor = true
        };
        _cancelButton.Click += OnCancelClick;

        Controls.Add(modeLabel);
        Controls.Add(_modeComboBox);
        Controls.Add(deviceLabel);
        Controls.Add(_deviceComboBox);
        Controls.Add(_refreshDevicesButton);
        Controls.Add(toggleHotkeyLabel);
        Controls.Add(_toggleHotkeyTextBox);
        Controls.Add(muteHotkeyLabel);
        Controls.Add(_muteHotkeyTextBox);
        Controls.Add(unmuteHotkeyLabel);
        Controls.Add(_unmuteHotkeyTextBox);
        Controls.Add(_applyButton);
        Controls.Add(_cancelButton);

        AcceptButton = _applyButton;
        CancelButton = _cancelButton;

        LoadSettings(initialSettings, initialDevices);
    }

    public void SetDevices(IReadOnlyList<CaptureDeviceInfo> devices, string? preferredDeviceId)
    {
        ArgumentNullException.ThrowIfNull(devices);

        bool previousLoadingState = _isLoading;
        _isLoading = true;
        try
        {
            _deviceComboBox.Items.Clear();

            foreach (CaptureDeviceInfo device in devices)
            {
                string suffix = device.IsDefault ? " (default)" : string.Empty;
                _deviceComboBox.Items.Add(new DeviceItem(
                    device.Id,
                    device.DisplayName + suffix,
                    device.IsDefault));
            }

            DeviceItem? selectedItem = _deviceComboBox.Items
                .OfType<DeviceItem>()
                .FirstOrDefault(item => string.Equals(
                    item.DeviceId,
                    preferredDeviceId,
                    StringComparison.Ordinal));

            if (selectedItem is null && preferredDeviceId is not null)
            {
                selectedItem = new DeviceItem(
                    preferredDeviceId,
                    "Unavailable microphone",
                    false);
                _deviceComboBox.Items.Add(selectedItem);
            }

            selectedItem ??= _deviceComboBox.Items
                .OfType<DeviceItem>()
                .FirstOrDefault(item => item.IsDefault)
                ?? _deviceComboBox.Items.OfType<DeviceItem>().FirstOrDefault();

            _deviceComboBox.SelectedItem = selectedItem;
        }
        finally
        {
            _isLoading = previousLoadingState;
        }
    }

    public void RefreshDeviceList(IReadOnlyList<CaptureDeviceInfo> devices)
    {
        string? preferredDeviceId = (_deviceComboBox.SelectedItem as DeviceItem)?.DeviceId;
        SetDevices(devices, preferredDeviceId);
    }

    private void LoadSettings(AppSettings settings, IReadOnlyList<CaptureDeviceInfo> devices)
    {
        _isLoading = true;
        try
        {
            ModeItem selectedMode = _modeComboBox.Items
                .OfType<ModeItem>()
                .First(item => item.Mode == settings.MuteTargetMode);
            _modeComboBox.SelectedItem = selectedMode;
            SetDevices(devices, settings.SelectedDeviceId);
            _toggleHotkeyTextBox.Gesture = settings.ToggleHotkey;
            _muteHotkeyTextBox.Gesture = settings.MuteHotkey;
            _unmuteHotkeyTextBox.Gesture = settings.UnmuteHotkey;
            UpdateDeviceControlsState();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void OnModeChanged(object? sender, EventArgs eventArgs)
    {
        if (!_isLoading)
        {
            UpdateDeviceControlsState();
        }
    }

    private void OnRefreshDevicesClick(object? sender, EventArgs eventArgs)
    {
        string? preferredDeviceId = (_deviceComboBox.SelectedItem as DeviceItem)?.DeviceId;
        DeviceRefreshResult result = _refreshDevices();
        if (!result.Success)
        {
            MessageBox.Show(
                this,
                result.ErrorMessage ?? "Unable to refresh microphones.",
                "Microphone refresh failed",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            return;
        }

        SetDevices(result.Devices, preferredDeviceId);
    }

    private void OnApplyClick(object? sender, EventArgs eventArgs)
    {
        AppSettings candidate = BuildCandidate();
        _applyButton.Enabled = false;
        UseWaitCursor = true;

        try
        {
            SettingsApplyResult result = _applySettings(candidate);
            if (result.Success)
            {
                DialogResult = DialogResult.OK;
                Close();
                return;
            }

            string message = result.ErrorMessage ?? "Unable to apply settings.";
            if (result.RuntimeStateUncertain)
            {
                message += Environment.NewLine
                           + Environment.NewLine
                           + "Global hotkeys were disabled. Restart MuteMicTray before trying again.";
            }

            MessageBox.Show(
                this,
                message,
                "Settings were not applied",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            FocusField(result.Field);
        }
        finally
        {
            UseWaitCursor = false;
            _applyButton.Enabled = true;
        }
    }

    private void OnCancelClick(object? sender, EventArgs eventArgs)
    {
        DialogResult = DialogResult.Cancel;
        Close();
    }

    private AppSettings BuildCandidate()
    {
        ModeItem mode = (ModeItem)_modeComboBox.SelectedItem!;
        DeviceItem? device = _deviceComboBox.SelectedItem as DeviceItem;
        return new AppSettings(
            device?.DeviceId,
            _toggleHotkeyTextBox.Gesture,
            _muteHotkeyTextBox.Gesture,
            _unmuteHotkeyTextBox.Gesture,
            mode.Mode);
    }

    private void FocusField(SettingsField field)
    {
        Control? control = field switch
        {
            SettingsField.Mode => _modeComboBox,
            SettingsField.Device => _deviceComboBox,
            SettingsField.ToggleHotkey => _toggleHotkeyTextBox,
            SettingsField.MuteHotkey => _muteHotkeyTextBox,
            SettingsField.UnmuteHotkey => _unmuteHotkeyTextBox,
            _ => null
        };
        control?.Focus();
    }

    private void UpdateDeviceControlsState()
    {
        ModeItem? selectedMode = _modeComboBox.SelectedItem as ModeItem;
        _deviceComboBox.Enabled = selectedMode?.Mode == MuteTargetMode.SelectedDevice;
        _refreshDevicesButton.Enabled = true;
    }

    private sealed record ModeItem(MuteTargetMode Mode, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record DeviceItem(
        string DeviceId,
        string Text,
        bool IsDefault)
    {
        public override string ToString() => Text;
    }

    private sealed class HotkeyTextBox : TextBox
    {
        private const int VirtualKeyLeftWin = 0x5B;
        private const int VirtualKeyRightWin = 0x5C;
        private HotkeyGesture _gesture = HotkeyGesture.Empty;

        public HotkeyTextBox()
        {
            ReadOnly = true;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public HotkeyGesture Gesture
        {
            get => _gesture;
            set
            {
                ArgumentNullException.ThrowIfNull(value);
                _gesture = value;
                Text = value.ToString();
            }
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            Keys candidate = keyData & Keys.KeyCode;
            if (candidate is Keys.Delete or Keys.Back)
            {
                Gesture = HotkeyGesture.Empty;
                return true;
            }

            if (candidate == Keys.Escape)
            {
                return base.ProcessCmdKey(ref message, keyData);
            }

            if (candidate is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin
                || candidate == Keys.None)
            {
                return true;
            }

            KeyModifiers modifiers = KeyModifiers.None;
            if (keyData.HasFlag(Keys.Control))
            {
                modifiers |= KeyModifiers.Control;
            }

            if (keyData.HasFlag(Keys.Alt))
            {
                modifiers |= KeyModifiers.Alt;
            }

            if (keyData.HasFlag(Keys.Shift))
            {
                modifiers |= KeyModifiers.Shift;
            }

            if (IsKeyPressed(VirtualKeyLeftWin) || IsKeyPressed(VirtualKeyRightWin))
            {
                modifiers |= KeyModifiers.Win;
            }

            if (modifiers == KeyModifiers.None)
            {
                return true;
            }

            Gesture = new HotkeyGesture(modifiers, candidate);
            return true;
        }

        private static bool IsKeyPressed(int virtualKey)
        {
            return (NativeMethods.GetKeyState(virtualKey) & 0x8000) != 0;
        }
    }
}

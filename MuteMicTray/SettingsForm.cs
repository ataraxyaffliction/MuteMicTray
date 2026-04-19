using System.Drawing;
using System.ComponentModel;
using MuteMicTray.Models;
using MuteMicTray.Services;

namespace MuteMicTray;

public sealed class SettingsForm : Form
{
    private readonly ComboBox _modeComboBox;
    private readonly ComboBox _deviceComboBox;
    private readonly Button _refreshDevicesButton;
    private readonly HotkeyTextBox _toggleHotkeyTextBox;
    private readonly HotkeyTextBox _muteHotkeyTextBox;
    private readonly HotkeyTextBox _unmuteHotkeyTextBox;
    private readonly Button _closeButton;
    private bool _isLoading;

    public SettingsForm(AppSettings settings, IReadOnlyList<CaptureDeviceInfo> devices)
    {
        Text = "Settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(500, 250);

        var modeLabel = new Label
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
        _modeComboBox.SelectedIndexChanged += (_, _) =>
        {
            UpdateDeviceControlsState();
            RaiseSettingsChanged();
        };

        var deviceLabel = new Label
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
        _deviceComboBox.SelectedIndexChanged += (_, _) => RaiseSettingsChanged();

        _refreshDevicesButton = new Button
        {
            Location = new Point(458, 53),
            Size = new Size(30, 25),
            Text = "\u21BB",
            Font = new Font("Segoe UI Symbol", 10F, FontStyle.Regular, GraphicsUnit.Point),
            UseVisualStyleBackColor = true
        };
        _refreshDevicesButton.Click += (_, _) => RefreshDevicesRequested?.Invoke(this, EventArgs.Empty);

        var toggleHotkeyLabel = new Label
        {
            AutoSize = true,
            Location = new Point(12, 98),
            Text = "Toggle Hotkey"
        };

        _toggleHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 94),
            Size = new Size(338, 23)
        };
        _toggleHotkeyTextBox.GestureChanged += (_, _) => RaiseSettingsChanged();

        var muteHotkeyLabel = new Label
        {
            AutoSize = true,
            Location = new Point(12, 138),
            Text = "Mute Hotkey"
        };

        _muteHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 134),
            Size = new Size(338, 23)
        };
        _muteHotkeyTextBox.GestureChanged += (_, _) => RaiseSettingsChanged();

        var unmuteHotkeyLabel = new Label
        {
            AutoSize = true,
            Location = new Point(12, 178),
            Text = "Unmute Hotkey"
        };

        _unmuteHotkeyTextBox = new HotkeyTextBox
        {
            Location = new Point(150, 174),
            Size = new Size(338, 23)
        };
        _unmuteHotkeyTextBox.GestureChanged += (_, _) => RaiseSettingsChanged();

        _closeButton = new Button
        {
            DialogResult = DialogResult.OK,
            Location = new Point(413, 213),
            Size = new Size(75, 25),
            Text = "Close"
        };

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
        Controls.Add(_closeButton);

        AcceptButton = _closeButton;
        CancelButton = _closeButton;

        LoadSettings(settings, devices);
    }

    public event EventHandler? RefreshDevicesRequested;

    public event EventHandler<AppSettings>? SettingsChanged;

    public void LoadSettings(AppSettings settings, IReadOnlyList<CaptureDeviceInfo> devices)
    {
        _isLoading = true;
        try
        {
            SetSelectedMode(settings.MuteTargetMode);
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

    public void SetDevices(IReadOnlyList<CaptureDeviceInfo> devices, string? selectedDeviceId)
    {
        _deviceComboBox.Items.Clear();

        foreach (var device in devices)
        {
            _deviceComboBox.Items.Add(new DeviceItem(device.Id, device.DisplayName));
        }

        if (_deviceComboBox.Items.Count == 0)
        {
            _deviceComboBox.SelectedItem = null;
        }
        else
        {
            var selectedItem = _deviceComboBox.Items
                .OfType<DeviceItem>()
                .FirstOrDefault(item => item.DeviceId == selectedDeviceId)
                ?? _deviceComboBox.Items.OfType<DeviceItem>().First();

            _deviceComboBox.SelectedItem = selectedItem;
        }
    }

    private void RaiseSettingsChanged()
    {
        if (_isLoading)
        {
            return;
        }

        var selectedDevice = _deviceComboBox.SelectedItem as DeviceItem;
        var selectedMode = ((ModeItem)_modeComboBox.SelectedItem!).Mode;
        var settings = new AppSettings(
            selectedDevice?.DeviceId,
            _toggleHotkeyTextBox.Gesture,
            _muteHotkeyTextBox.Gesture,
            _unmuteHotkeyTextBox.Gesture,
            selectedMode);

        SettingsChanged?.Invoke(this, settings);
    }

    private void UpdateDeviceControlsState()
    {
        var selectedMode = _modeComboBox.SelectedItem as ModeItem;
        var enabled = selectedMode?.Mode == MuteTargetMode.SelectedDevice;
        _deviceComboBox.Enabled = enabled;
        _refreshDevicesButton.Enabled = enabled;
    }

    private void SetSelectedMode(MuteTargetMode mode)
    {
        var selectedItem = _modeComboBox.Items
            .OfType<ModeItem>()
            .First(item => item.Mode == mode);

        _modeComboBox.SelectedItem = selectedItem;
    }

    private sealed record ModeItem(MuteTargetMode Mode, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed record DeviceItem(string DeviceId, string Text)
    {
        public override string ToString() => Text;
    }

    private sealed class HotkeyTextBox : TextBox
    {
        private HotkeyGesture _gesture = HotkeyGesture.Empty;

        public HotkeyTextBox()
        {
            ReadOnly = true;
        }

        public event EventHandler? GestureChanged;

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public HotkeyGesture Gesture
        {
            get => _gesture;
            set
            {
                _gesture = value;
                Text = value.ToString();
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            var candidate = keyData & Keys.KeyCode;
            if (candidate == Keys.Escape)
            {
                Gesture = HotkeyGesture.Empty;
                GestureChanged?.Invoke(this, EventArgs.Empty);
                return true;
            }

            if (candidate is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }

            if (candidate == Keys.None)
            {
                return base.ProcessCmdKey(ref msg, keyData);
            }

            var modifiers = KeyModifiers.None;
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

            if (modifiers == KeyModifiers.None)
            {
                return true;
            }

            Gesture = new HotkeyGesture(modifiers, candidate);
            GestureChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
    }
}

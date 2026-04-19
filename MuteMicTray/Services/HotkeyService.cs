using System.ComponentModel;
using System.Runtime.InteropServices;
using MuteMicTray.Interop;

namespace MuteMicTray.Services;

[Flags]
public enum KeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008
}

public sealed class HotkeyService : IDisposable
{
    private readonly HashSet<int> _registeredIds = [];
    private readonly HotkeyWindow _window;

    public HotkeyService()
    {
        _window = new HotkeyWindow();
        _window.HotkeyPressed += (_, e) => HotkeyPressed?.Invoke(this, e);
    }

    public event EventHandler<int>? HotkeyPressed;

    public void Register(int id, KeyModifiers modifiers, Keys key)
    {
        Unregister(id);

        if (modifiers == KeyModifiers.None || key == Keys.None)
        {
            return;
        }

        if (!NativeMethods.RegisterHotKey(_window.Handle, id, (uint)modifiers, (uint)key))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Unable to register global hotkey.");
        }

        _registeredIds.Add(id);
    }

    public void Unregister(int id)
    {
        if (!_registeredIds.Remove(id))
        {
            return;
        }

        NativeMethods.UnregisterHotKey(_window.Handle, id);
    }

    public void Dispose()
    {
        foreach (var id in _registeredIds)
        {
            NativeMethods.UnregisterHotKey(_window.Handle, id);
        }

        _window.Dispose();
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WmHotkey = 0x0312;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        public event EventHandler<int>? HotkeyPressed;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WmHotkey)
            {
                HotkeyPressed?.Invoke(this, m.WParam.ToInt32());
            }

            base.WndProc(ref m);
        }

        public void Dispose()
        {
            DestroyHandle();
        }
    }
}

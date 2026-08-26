using System.ComponentModel;
using System.Runtime.InteropServices;
using MuteMicTray.Interop;
using MuteMicTray.Models;

namespace MuteMicTray.Services;

[Flags]
internal enum KeyModifiers : uint
{
    None = 0x0000,
    Alt = 0x0001,
    Control = 0x0002,
    Shift = 0x0004,
    Win = 0x0008
}

internal enum HotkeyApplyOperation
{
    Register = 0,
    Unregister = 1
}

internal sealed class HotkeyApplyException : Win32Exception
{
    public HotkeyApplyException(
        HotkeySlot slot,
        HotkeyGesture gesture,
        HotkeyApplyOperation operation,
        int nativeErrorCode,
        bool rollbackSucceeded)
        : base(
            nativeErrorCode,
            $"Unable to {operation.ToString().ToLowerInvariant()} hotkey '{gesture}' for {slot}.")
    {
        Slot = slot;
        Gesture = gesture;
        Operation = operation;
        RollbackSucceeded = rollbackSucceeded;
    }

    public HotkeySlot Slot { get; }

    public HotkeyGesture Gesture { get; }

    public HotkeyApplyOperation Operation { get; }

    public bool RollbackSucceeded { get; }
}

internal sealed class HotkeyService : IDisposable
{
    private const uint NoRepeatModifier = 0x4000;
    private readonly int _ownerThreadId;
    private HotkeyWindow _window;
    private HotkeyBindings _currentBindings = HotkeyBindings.Empty;
    private bool _disposed;

    public HotkeyService()
    {
        _ownerThreadId = Environment.CurrentManagedThreadId;
        _window = CreateWindow();
    }

    public event EventHandler<HotkeyPressedEventArgs>? HotkeyPressed;

    public HotkeyBindings CurrentBindings => _currentBindings;

    public void Apply(HotkeyBindings bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        EnsureOwnerThread();
        ObjectDisposedException.ThrowIf(_disposed, this);
        Validate(bindings);

        if (bindings == _currentBindings)
        {
            return;
        }

        HotkeyBindings previousBindings = _currentBindings;
        List<HotkeySlot> changedSlots = GetChangedSlots(previousBindings, bindings);

        try
        {
            UnregisterPreviousBindings(previousBindings, changedSlots);
        }
        catch (HotkeyNativeException exception)
        {
            ResetToEmptyWindow();
            throw CreateApplyException(exception, false);
        }

        List<HotkeySlot> registeredSlots = [];
        try
        {
            foreach (HotkeySlot slot in changedSlots)
            {
                HotkeyGesture gesture = bindings.Get(slot);
                if (gesture.IsEmpty)
                {
                    continue;
                }

                Register(slot, gesture);
                registeredSlots.Add(slot);
            }

            _currentBindings = bindings;
        }
        catch (HotkeyNativeException exception)
        {
            bool rollbackSucceeded = TryRollback(
                previousBindings,
                changedSlots,
                registeredSlots);
            throw CreateApplyException(exception, rollbackSucceeded);
        }
    }

    public void Clear()
    {
        Apply(HotkeyBindings.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        EnsureOwnerThread();
        _disposed = true;

        foreach (HotkeySlot slot in Enum.GetValues<HotkeySlot>())
        {
            HotkeyGesture gesture = _currentBindings.Get(slot);
            if (!gesture.IsEmpty && !NativeMethods.UnregisterHotKey(_window.Handle, (int)slot))
            {
                int errorCode = Marshal.GetLastWin32Error();
                Logger.Error($"Unable to unregister {slot} during shutdown, error={errorCode}.");
            }
        }

        _currentBindings = HotkeyBindings.Empty;
        _window.HotkeyPressed -= OnWindowHotkeyPressed;
        _window.Dispose();
    }

    private HotkeyWindow CreateWindow()
    {
        HotkeyWindow window = new();
        window.HotkeyPressed += OnWindowHotkeyPressed;
        return window;
    }

    private void UnregisterPreviousBindings(
        HotkeyBindings previousBindings,
        IReadOnlyList<HotkeySlot> changedSlots)
    {
        foreach (HotkeySlot slot in changedSlots)
        {
            HotkeyGesture gesture = previousBindings.Get(slot);
            if (gesture.IsEmpty)
            {
                continue;
            }

            if (!NativeMethods.UnregisterHotKey(_window.Handle, (int)slot))
            {
                throw new HotkeyNativeException(
                    slot,
                    gesture,
                    HotkeyApplyOperation.Unregister,
                    Marshal.GetLastWin32Error());
            }
        }
    }

    private bool TryRollback(
        HotkeyBindings previousBindings,
        IReadOnlyList<HotkeySlot> changedSlots,
        IReadOnlyList<HotkeySlot> registeredSlots)
    {
        bool succeeded = true;

        foreach (HotkeySlot slot in registeredSlots.Reverse())
        {
            if (!NativeMethods.UnregisterHotKey(_window.Handle, (int)slot))
            {
                succeeded = false;
            }
        }

        foreach (HotkeySlot slot in changedSlots)
        {
            HotkeyGesture gesture = previousBindings.Get(slot);
            if (gesture.IsEmpty)
            {
                continue;
            }

            try
            {
                Register(slot, gesture);
            }
            catch (HotkeyNativeException)
            {
                succeeded = false;
            }
        }

        if (succeeded)
        {
            _currentBindings = previousBindings;
            return true;
        }

        ResetToEmptyWindow();
        return false;
    }

    private void ResetToEmptyWindow()
    {
        foreach (HotkeySlot slot in Enum.GetValues<HotkeySlot>())
        {
            _ = NativeMethods.UnregisterHotKey(_window.Handle, (int)slot);
        }

        _window.HotkeyPressed -= OnWindowHotkeyPressed;
        _window.Dispose();
        _window = CreateWindow();
        _currentBindings = HotkeyBindings.Empty;
    }

    private void Register(HotkeySlot slot, HotkeyGesture gesture)
    {
        uint nativeModifiers = (uint)gesture.Modifiers | NoRepeatModifier;
        if (!NativeMethods.RegisterHotKey(
                _window.Handle,
                (int)slot,
                nativeModifiers,
                (uint)gesture.Key))
        {
            throw new HotkeyNativeException(
                slot,
                gesture,
                HotkeyApplyOperation.Register,
                Marshal.GetLastWin32Error());
        }
    }

    private static List<HotkeySlot> GetChangedSlots(
        HotkeyBindings previousBindings,
        HotkeyBindings nextBindings)
    {
        List<HotkeySlot> changedSlots = [];
        foreach (HotkeySlot slot in Enum.GetValues<HotkeySlot>())
        {
            if (previousBindings.Get(slot) != nextBindings.Get(slot))
            {
                changedSlots.Add(slot);
            }
        }

        return changedSlots;
    }

    private static HotkeyApplyException CreateApplyException(
        HotkeyNativeException exception,
        bool rollbackSucceeded)
    {
        return new HotkeyApplyException(
            exception.Slot,
            exception.Gesture,
            exception.Operation,
            exception.NativeErrorCode,
            rollbackSucceeded);
    }

    private static void Validate(HotkeyBindings bindings)
    {
        HashSet<HotkeyGesture> uniqueHotkeys = [];

        foreach (HotkeySlot slot in Enum.GetValues<HotkeySlot>())
        {
            HotkeyGesture gesture = bindings.Get(slot);
            ValidateGesture(gesture, slot);

            if (!gesture.IsEmpty && !uniqueHotkeys.Add(gesture))
            {
                throw new ArgumentException("Hotkeys must be unique.", nameof(bindings));
            }
        }
    }

    private static void ValidateGesture(HotkeyGesture gesture, HotkeySlot slot)
    {
        const KeyModifiers allowedModifiers = KeyModifiers.Alt
                                              | KeyModifiers.Control
                                              | KeyModifiers.Shift
                                              | KeyModifiers.Win;
        if ((gesture.Modifiers & ~allowedModifiers) != 0)
        {
            throw new ArgumentException($"{slot} contains unknown modifiers.", nameof(gesture));
        }

        if (gesture.Modifiers == KeyModifiers.None && gesture.Key == Keys.None)
        {
            return;
        }

        Keys keyCode = gesture.Key & Keys.KeyCode;
        int keyValue = (int)keyCode;
        if (gesture.Modifiers == KeyModifiers.None
            || gesture.Key != keyCode
            || keyValue <= 0
            || keyValue > byte.MaxValue
            || keyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.F12)
        {
            throw new ArgumentException($"{slot} is not a valid global hotkey.", nameof(gesture));
        }
    }

    private void OnWindowHotkeyPressed(object? sender, int hotkeyId)
    {
        if (!Enum.IsDefined(typeof(HotkeySlot), hotkeyId))
        {
            return;
        }

        EventHandler<HotkeyPressedEventArgs>? handlers = HotkeyPressed;
        if (handlers is null)
        {
            return;
        }

        HotkeySlot slot = (HotkeySlot)hotkeyId;
        HotkeyPressedEventArgs eventArgs = new(slot);
        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<HotkeyPressedEventArgs>)subscriber)(this, eventArgs);
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "A hotkey subscriber failed.");
            }
        }
    }

    private void EnsureOwnerThread()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException("HotkeyService must be used from its owner thread.");
        }
    }

    private sealed class HotkeyNativeException : Exception
    {
        public HotkeyNativeException(
            HotkeySlot slot,
            HotkeyGesture gesture,
            HotkeyApplyOperation operation,
            int nativeErrorCode)
        {
            Slot = slot;
            Gesture = gesture;
            Operation = operation;
            NativeErrorCode = nativeErrorCode;
        }

        public HotkeySlot Slot { get; }

        public HotkeyGesture Gesture { get; }

        public HotkeyApplyOperation Operation { get; }

        public int NativeErrorCode { get; }
    }

    private sealed class HotkeyWindow : NativeWindow, IDisposable
    {
        private const int WmHotkey = 0x0312;
        private bool _disposed;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        public event EventHandler<int>? HotkeyPressed;

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WmHotkey)
            {
                HotkeyPressed?.Invoke(this, message.WParam.ToInt32());
            }

            base.WndProc(ref message);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DestroyHandle();
        }
    }
}

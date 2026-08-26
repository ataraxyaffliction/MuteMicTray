using System.Runtime.InteropServices;
using MuteMicTray.Interop;
using MuteMicTray.Models;

namespace MuteMicTray.Services;

internal sealed class AudioDeviceService : IAudioDeviceService, IDisposable
{
    private const int AudclntDeviceInvalidated = unchecked((int)0x88890004);
    private const int ErrorNotFound = unchecked((int)0x80070490);
    private readonly IMMDeviceEnumerator _deviceEnumerator;
    private readonly EndpointNotificationCallback _notificationCallback;
    private readonly Action<Action> _postToOwnerThread;
    private readonly int _ownerThreadId;
    private Dictionary<string, DeviceBinding> _bindings = new(StringComparer.Ordinal);
    private string? _defaultCaptureDeviceId;
    private int _bindingGeneration;
    private int _disposeState;
    private int _refreshPosted;
    private bool _deviceSetIncomplete;
    private bool _notificationRegistered;

    public AudioDeviceService(Action<Action> postToOwnerThread)
    {
        ArgumentNullException.ThrowIfNull(postToOwnerThread);

        _postToOwnerThread = postToOwnerThread;
        _ownerThreadId = Environment.CurrentManagedThreadId;

        Type enumeratorType = Type.GetTypeFromCLSID(
            new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"),
            true)!;
        object enumerator = Activator.CreateInstance(enumeratorType)!;
        _deviceEnumerator = (IMMDeviceEnumerator)enumerator;
        _notificationCallback = new EndpointNotificationCallback(RequestDeviceRefresh);

        try
        {
            Marshal.ThrowExceptionForHR(
                _deviceEnumerator.RegisterEndpointNotificationCallback(_notificationCallback));
            _notificationRegistered = true;
        }
        catch
        {
            _notificationCallback.Stop();
            _notificationCallback.WaitForCallbacks();
            _notificationCallback.Dispose();
            Marshal.ReleaseComObject(_deviceEnumerator);
            throw;
        }
    }

    public event EventHandler? DevicesChanged;

    public event EventHandler<AudioMuteChangedEventArgs>? DeviceMuteChanged;

    public IReadOnlyList<CaptureDeviceInfo> GetCaptureDevices()
    {
        VerifyAccess();
        ThrowIfDisposed();

        return _bindings.Values
            .Select(binding => new CaptureDeviceInfo(
                binding.Id,
                binding.DisplayName,
                binding.IsMuted,
                string.Equals(binding.Id, _defaultCaptureDeviceId, StringComparison.Ordinal)))
            .OrderBy(device => device.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public AudioMuteState GetMuteState()
    {
        VerifyAccess();
        ThrowIfDisposed();

        if (_deviceSetIncomplete)
        {
            return AudioMuteState.Incomplete;
        }

        if (_bindings.Count == 0)
        {
            return AudioMuteState.NoDevices;
        }

        int mutedCount = _bindings.Values.Count(binding => binding.IsMuted);
        if (mutedCount == 0)
        {
            return AudioMuteState.AllUnmuted;
        }

        return mutedCount == _bindings.Count
            ? AudioMuteState.AllMuted
            : AudioMuteState.Mixed;
    }

    public void RefreshDevices()
    {
        VerifyAccess();
        ThrowIfDisposed();
        try
        {
            RefreshDevicesCore(true);
        }
        catch
        {
            MarkDeviceSetIncomplete();
            throw;
        }
    }

    public bool SetAllDevicesMuted(bool muted, Guid eventContext)
    {
        VerifyAccess();
        ThrowIfDisposed();

        bool firstResult = ApplyMuteToAllBindings(muted, eventContext, out bool invalidated);
        if (!invalidated)
        {
            return firstResult && !_deviceSetIncomplete;
        }

        if (!TryRefreshAfterInvalidation())
        {
            return false;
        }

        bool retryResult = ApplyMuteToAllBindings(muted, eventContext, out bool retryInvalidated);
        RaiseDevicesChanged();
        return retryResult && !retryInvalidated && !_deviceSetIncomplete;
    }

    public bool SetDeviceMuted(string deviceId, bool muted, Guid eventContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        VerifyAccess();
        ThrowIfDisposed();

        if (!_bindings.TryGetValue(deviceId, out DeviceBinding? binding))
        {
            return false;
        }

        try
        {
            SetBindingMute(binding, muted, eventContext);
            return true;
        }
        catch (COMException exception) when (exception.HResult == AudclntDeviceInvalidated)
        {
            Logger.Error(exception, "Selected audio device was invalidated.");
        }
        catch (Exception exception)
        {
            Logger.Error(exception, $"Failed to update microphone '{binding.DisplayName}'.");
            return false;
        }

        if (!TryRefreshAfterInvalidation())
        {
            return false;
        }

        bool result = false;
        if (_bindings.TryGetValue(deviceId, out DeviceBinding? refreshedBinding))
        {
            try
            {
                SetBindingMute(refreshedBinding, muted, eventContext);
                result = true;
            }
            catch (Exception exception)
            {
                Logger.Error(exception, $"Failed to retry microphone '{refreshedBinding.DisplayName}'.");
            }
        }

        RaiseDevicesChanged();
        return result;
    }

    public void Dispose()
    {
        VerifyAccess();
        if (Interlocked.Exchange(ref _disposeState, 1) != 0)
        {
            return;
        }

        _notificationCallback.Stop();
        if (_notificationRegistered)
        {
            int result = _deviceEnumerator.UnregisterEndpointNotificationCallback(_notificationCallback);
            if (result < 0)
            {
                Logger.Error($"UnregisterEndpointNotificationCallback failed, hr=0x{result:X8}.");
            }

            _notificationRegistered = false;
        }

        _notificationCallback.WaitForCallbacks();
        _notificationCallback.Dispose();
        ClearBindings();
        Marshal.ReleaseComObject(_deviceEnumerator);
    }

    private bool ApplyMuteToAllBindings(bool muted, Guid eventContext, out bool invalidated)
    {
        bool succeeded = true;
        invalidated = false;

        foreach (DeviceBinding binding in _bindings.Values)
        {
            try
            {
                SetBindingMute(binding, muted, eventContext);
            }
            catch (COMException exception) when (exception.HResult == AudclntDeviceInvalidated)
            {
                invalidated = true;
                succeeded = false;
                Logger.Error(exception, $"Microphone '{binding.DisplayName}' was invalidated.");
            }
            catch (Exception exception)
            {
                succeeded = false;
                Logger.Error(exception, $"Failed to update microphone '{binding.DisplayName}'.");
            }
        }

        return succeeded;
    }

    private void SetBindingMute(DeviceBinding binding, bool muted, Guid eventContext)
    {
        if (binding.SetMute(muted, eventContext))
        {
            RaiseDeviceMuteChanged(new AudioMuteChangedEventArgs(binding.Id, muted, eventContext));
        }
    }

    private bool TryRefreshAfterInvalidation()
    {
        try
        {
            RefreshDevicesCore(false);
            return true;
        }
        catch (Exception exception)
        {
            MarkDeviceSetIncomplete();
            Logger.Error(exception, "Failed to refresh microphones after device invalidation.");
            return false;
        }
    }

    private void RefreshDevicesCore(bool raiseEvent)
    {
        int nextGeneration = checked(_bindingGeneration + 1);
        string? nextDefaultDeviceId = ReadDefaultCaptureDeviceId();
        DeviceEnumerationResult enumeration = EnumerateCaptureDevices(nextGeneration);
        Dictionary<string, DeviceBinding> nextById = new(StringComparer.Ordinal);
        bool nextDeviceSetIncomplete = !enumeration.IsComplete;

        foreach (DeviceBinding binding in enumeration.Bindings)
        {
            if (!nextById.TryAdd(binding.Id, binding))
            {
                nextDeviceSetIncomplete = true;
                binding.Dispose();
            }
        }

        Dictionary<string, DeviceBinding> previousBindings = _bindings;
        _bindings = nextById;
        _defaultCaptureDeviceId = nextDefaultDeviceId;
        _bindingGeneration = nextGeneration;
        _deviceSetIncomplete = nextDeviceSetIncomplete;

        foreach (DeviceBinding binding in previousBindings.Values)
        {
            binding.Dispose();
        }

        if (raiseEvent)
        {
            RaiseDevicesChanged();
        }
    }

    private DeviceEnumerationResult EnumerateCaptureDevices(int generation)
    {
        Marshal.ThrowExceptionForHR(
            _deviceEnumerator.EnumAudioEndpoints(EDataFlow.eCapture, DeviceState.Active, out IMMDeviceCollection collection));

        List<DeviceBinding> bindings = [];
        bool isComplete = true;
        try
        {
            Marshal.ThrowExceptionForHR(collection.GetCount(out uint count));

            for (uint index = 0; index < count; index++)
            {
                Marshal.ThrowExceptionForHR(collection.Item(index, out IMMDevice device));

                try
                {
                    DeviceBinding binding = CreateBinding(device, generation);
                    bindings.Add(binding);
                }
                catch (Exception exception)
                {
                    isComplete = false;
                    Logger.Error(exception, "Failed to bind an active capture device.");
                }
            }

            return new DeviceEnumerationResult(bindings, isComplete);
        }
        catch
        {
            foreach (DeviceBinding binding in bindings)
            {
                binding.Dispose();
            }

            throw;
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
    }

    private DeviceBinding CreateBinding(IMMDevice device, int generation)
    {
        IAudioEndpointVolume? endpointVolume = null;
        EndpointVolumeCallback? callback = null;
        bool callbackRegistered = false;

        try
        {
            string deviceId = ReadDeviceId(device);
            string displayName = ReadFriendlyNameSafely(device);
            endpointVolume = ActivateEndpointVolume(device);
            Marshal.ThrowExceptionForHR(endpointVolume.GetMute(out bool initialMute));

            callback = new EndpointVolumeCallback((isMuted, eventContext) =>
                PostEndpointMuteNotification(generation, deviceId, isMuted, eventContext));
            Marshal.ThrowExceptionForHR(endpointVolume.RegisterControlChangeNotify(callback));
            callbackRegistered = true;
            Marshal.ThrowExceptionForHR(endpointVolume.GetMute(out initialMute));

            return new DeviceBinding(
                generation,
                deviceId,
                displayName,
                initialMute,
                device,
                endpointVolume,
                callback);
        }
        catch
        {
            if (callback is not null)
            {
                callback.Stop();
            }

            if (callbackRegistered && endpointVolume is not null && callback is not null)
            {
                endpointVolume.UnregisterControlChangeNotify(callback);
            }

            if (callback is not null)
            {
                callback.WaitForCallbacks();
                callback.Dispose();
            }

            if (endpointVolume is not null)
            {
                Marshal.ReleaseComObject(endpointVolume);
            }

            Marshal.ReleaseComObject(device);
            throw;
        }
    }

    private static string ReadDeviceId(IMMDevice device)
    {
        IntPtr deviceIdPointer = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(device.GetId(out deviceIdPointer));
            string? deviceId = Marshal.PtrToStringUni(deviceIdPointer);
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                throw new InvalidOperationException("Windows returned an empty audio device ID.");
            }

            return deviceId;
        }
        finally
        {
            if (deviceIdPointer != IntPtr.Zero)
            {
                Marshal.FreeCoTaskMem(deviceIdPointer);
            }
        }
    }

    private static string ReadFriendlyNameSafely(IMMDevice device)
    {
        try
        {
            string friendlyName = ReadFriendlyName(device).Trim();
            return string.IsNullOrWhiteSpace(friendlyName) ? "Unknown microphone" : friendlyName;
        }
        catch (Exception exception)
        {
            Logger.Error(exception, "Failed to read a microphone name.");
            return "Unknown microphone";
        }
    }

    private static string ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? propertyStore = null;
        PropVariant propertyValue = default;

        try
        {
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(StorageMode.Read, out propertyStore));
            PropertyKey key = PropertyKeys.DeviceFriendlyName;
            Marshal.ThrowExceptionForHR(propertyStore.GetValue(ref key, out propertyValue));
            return propertyValue.GetString() ?? "Unknown microphone";
        }
        finally
        {
            propertyValue.Dispose();

            if (propertyStore is not null)
            {
                Marshal.ReleaseComObject(propertyStore);
            }
        }
    }

    private string? ReadDefaultCaptureDeviceId()
    {
        int result = _deviceEnumerator.GetDefaultAudioEndpoint(
            EDataFlow.eCapture,
            ERole.eConsole,
            out IMMDevice defaultDevice);
        try
        {
            if (result == ErrorNotFound)
            {
                return null;
            }

            Marshal.ThrowExceptionForHR(result);
            return ReadDeviceId(defaultDevice);
        }
        finally
        {
            if (defaultDevice is not null)
            {
                Marshal.ReleaseComObject(defaultDevice);
            }
        }
    }

    private static IAudioEndpointVolume ActivateEndpointVolume(IMMDevice device)
    {
        Guid interfaceId = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(
            ref interfaceId,
            ClsCtx.InProcServer,
            IntPtr.Zero,
            out IntPtr endpointVolumePointer));

        try
        {
            return (IAudioEndpointVolume)Marshal.GetObjectForIUnknown(endpointVolumePointer);
        }
        finally
        {
            if (endpointVolumePointer != IntPtr.Zero)
            {
                Marshal.Release(endpointVolumePointer);
            }
        }
    }

    private void PostEndpointMuteNotification(
        int generation,
        string deviceId,
        bool isMuted,
        Guid eventContext)
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return;
        }

        _postToOwnerThread(() => ProcessEndpointMuteNotification(
            generation,
            deviceId,
            isMuted,
            eventContext));
    }

    private void ProcessEndpointMuteNotification(
        int generation,
        string deviceId,
        bool isMuted,
        Guid eventContext)
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return;
        }

        VerifyAccess();
        if (!_bindings.TryGetValue(deviceId, out DeviceBinding? binding)
            || binding.Generation != generation
            || binding.IsMuted == isMuted)
        {
            return;
        }

        binding.SetObservedMute(isMuted);
        RaiseDeviceMuteChanged(new AudioMuteChangedEventArgs(deviceId, isMuted, eventContext));
    }

    private void RequestDeviceRefresh()
    {
        if (Volatile.Read(ref _disposeState) != 0
            || Interlocked.Exchange(ref _refreshPosted, 1) != 0)
        {
            return;
        }

        try
        {
            _postToOwnerThread(ProcessScheduledRefresh);
        }
        catch
        {
            Interlocked.Exchange(ref _refreshPosted, 0);
        }
    }

    private void ProcessScheduledRefresh()
    {
        Interlocked.Exchange(ref _refreshPosted, 0);
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return;
        }

        VerifyAccess();
        try
        {
            RefreshDevicesCore(true);
        }
        catch (Exception exception)
        {
            MarkDeviceSetIncomplete();
            Logger.Error(exception, "Automatic microphone refresh failed.");
        }
    }

    private void RaiseDevicesChanged()
    {
        EventHandler? handlers = DevicesChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler)subscriber)(this, EventArgs.Empty);
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "A device-change subscriber failed.");
            }
        }
    }

    private void RaiseDeviceMuteChanged(AudioMuteChangedEventArgs eventArgs)
    {
        EventHandler<AudioMuteChangedEventArgs>? handlers = DeviceMuteChanged;
        if (handlers is null)
        {
            return;
        }

        foreach (Delegate subscriber in handlers.GetInvocationList())
        {
            try
            {
                ((EventHandler<AudioMuteChangedEventArgs>)subscriber)(this, eventArgs);
            }
            catch (Exception exception)
            {
                Logger.Error(exception, "A mute-change subscriber failed.");
            }
        }
    }

    private void ClearBindings()
    {
        Dictionary<string, DeviceBinding> bindings = _bindings;
        _bindings = new Dictionary<string, DeviceBinding>(StringComparer.Ordinal);
        _deviceSetIncomplete = false;

        foreach (DeviceBinding binding in bindings.Values)
        {
            binding.Dispose();
        }
    }

    private void MarkDeviceSetIncomplete()
    {
        bool changed = !_deviceSetIncomplete;
        _deviceSetIncomplete = true;
        if (changed)
        {
            RaiseDevicesChanged();
        }
    }

    private void VerifyAccess()
    {
        if (Environment.CurrentManagedThreadId != _ownerThreadId)
        {
            throw new InvalidOperationException("AudioDeviceService must be used from its owner thread.");
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeState) != 0, this);
    }

    private sealed class DeviceBinding : IDisposable
    {
        private readonly IMMDevice _device;
        private readonly IAudioEndpointVolume _endpointVolume;
        private readonly EndpointVolumeCallback _callback;
        private bool _disposed;

        public DeviceBinding(
            int generation,
            string id,
            string displayName,
            bool isMuted,
            IMMDevice device,
            IAudioEndpointVolume endpointVolume,
            EndpointVolumeCallback callback)
        {
            Generation = generation;
            Id = id;
            DisplayName = displayName;
            IsMuted = isMuted;
            _device = device;
            _endpointVolume = endpointVolume;
            _callback = callback;
        }

        public int Generation { get; }

        public string Id { get; }

        public string DisplayName { get; }

        public bool IsMuted { get; private set; }

        public bool SetMute(bool muted, Guid eventContext)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsMuted == muted)
            {
                return false;
            }

            Marshal.ThrowExceptionForHR(_endpointVolume.SetMute(muted, ref eventContext));
            IsMuted = muted;
            return true;
        }

        public void SetObservedMute(bool muted)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            IsMuted = muted;
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _callback.Stop();
            int result = _endpointVolume.UnregisterControlChangeNotify(_callback);
            if (result < 0)
            {
                Logger.Error($"UnregisterControlChangeNotify failed for '{DisplayName}', hr=0x{result:X8}.");
            }

            _callback.WaitForCallbacks();
            _callback.Dispose();
            Marshal.ReleaseComObject(_endpointVolume);
            Marshal.ReleaseComObject(_device);
        }
    }

    private abstract class CallbackGate : IDisposable
    {
        private const int StoppingFlag = 1 << 30;
        private const int CallbackCountMask = StoppingFlag - 1;
        private readonly ManualResetEventSlim _callbacksDrained = new(false);
        private int _state;

        protected int Invoke(Action action)
        {
            if (!TryEnter())
            {
                return 0;
            }

            try
            {
                action();
            }
            catch
            {
            }
            finally
            {
                Exit();
            }

            return 0;
        }

        public void Stop()
        {
            int previousState = Interlocked.Or(ref _state, StoppingFlag);
            if ((previousState & CallbackCountMask) == 0)
            {
                _callbacksDrained.Set();
            }
        }

        public void WaitForCallbacks()
        {
            _callbacksDrained.Wait();
        }

        public void Dispose()
        {
            _callbacksDrained.Dispose();
        }

        private bool TryEnter()
        {
            while (true)
            {
                int state = Volatile.Read(ref _state);
                if ((state & StoppingFlag) != 0)
                {
                    return false;
                }

                int nextState = checked(state + 1);
                if (Interlocked.CompareExchange(ref _state, nextState, state) != state)
                {
                    continue;
                }

                return true;
            }
        }

        private void Exit()
        {
            int state = Interlocked.Decrement(ref _state);
            if ((state & StoppingFlag) != 0
                && (state & CallbackCountMask) == 0)
            {
                _callbacksDrained.Set();
            }
        }
    }

    private sealed record DeviceEnumerationResult(
        List<DeviceBinding> Bindings,
        bool IsComplete);

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointVolumeCallback : CallbackGate, IAudioEndpointVolumeCallback
    {
        private readonly Action<bool, Guid> _onNotify;

        public EndpointVolumeCallback(Action<bool, Guid> onNotify)
        {
            _onNotify = onNotify;
        }

        public int OnNotify(IntPtr notifyData)
        {
            return Invoke(() =>
            {
                if (notifyData == IntPtr.Zero)
                {
                    return;
                }

                AudioVolumeNotificationData notification =
                    Marshal.PtrToStructure<AudioVolumeNotificationData>(notifyData);
                _onNotify(notification.Muted != 0, notification.EventContext);
            });
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointNotificationCallback : CallbackGate, IMMNotificationClient
    {
        private readonly Action _onDevicesChanged;

        public EndpointNotificationCallback(Action onDevicesChanged)
        {
            _onDevicesChanged = onDevicesChanged;
        }

        public int OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            return Invoke(_onDevicesChanged);
        }

        public int OnDeviceAdded(string deviceId)
        {
            return Invoke(_onDevicesChanged);
        }

        public int OnDeviceRemoved(string deviceId)
        {
            return Invoke(_onDevicesChanged);
        }

        public int OnDefaultDeviceChanged(EDataFlow dataFlow, ERole role, string? defaultDeviceId)
        {
            return dataFlow is EDataFlow.eCapture or EDataFlow.eAll
                ? Invoke(_onDevicesChanged)
                : 0;
        }

        public int OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            return key.Equals(PropertyKeys.DeviceFriendlyName)
                ? Invoke(_onDevicesChanged)
                : 0;
        }
    }
}

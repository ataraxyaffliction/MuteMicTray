using System.Runtime.InteropServices;
using MuteMicTray.Interop;
using MuteMicTray.Models;

namespace MuteMicTray.Services;

public sealed class AudioDeviceService : IDisposable
{
    private readonly IMMDeviceEnumerator _deviceEnumerator;
    private readonly Dictionary<string, DeviceBinding> _bindings = new(StringComparer.Ordinal);

    public AudioDeviceService()
    {
        _deviceEnumerator = (IMMDeviceEnumerator)Activator.CreateInstance(
            Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"))!)!;
    }

    public event EventHandler? DevicesChanged;

    public event EventHandler<AudioMuteChangedEventArgs>? DeviceMuteChanged;

    public IReadOnlyList<CaptureDeviceInfo> GetCaptureDevices()
    {
        return _bindings.Values
            .Select(binding => new CaptureDeviceInfo(binding.Id, binding.DisplayName, binding.IsMuted))
            .OrderBy(binding => binding.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    public bool AnyDeviceMuted()
    {
        return _bindings.Values.Any(binding => binding.IsMuted);
    }

    public void RefreshDevices()
    {
        Logger.Info("Refreshing capture devices.");
        var nextBindings = EnumerateCaptureDevices();
        ClearBindings();

        foreach (var binding in nextBindings)
        {
            _bindings.Add(binding.Id, binding);
        }

        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    public void SetAllDevicesMuted(bool muted, Guid eventContext)
    {
        foreach (var binding in _bindings.Values)
        {
            binding.SetMute(muted, eventContext);
        }
    }

    public bool SetDeviceMuted(string deviceId, bool muted, Guid eventContext)
    {
        if (!_bindings.TryGetValue(deviceId, out var binding))
        {
            return false;
        }

        binding.SetMute(muted, eventContext);
        return true;
    }

    public void Dispose()
    {
        ClearBindings();
        Marshal.ReleaseComObject(_deviceEnumerator);
    }

    private IReadOnlyList<DeviceBinding> EnumerateCaptureDevices()
    {
        Marshal.ThrowExceptionForHR(
            _deviceEnumerator.EnumAudioEndpoints(EDataFlow.eCapture, DeviceState.Active, out var collection));

        try
        {
            Marshal.ThrowExceptionForHR(collection.GetCount(out var count));
            var bindings = new List<DeviceBinding>((int)count);

            for (uint index = 0; index < count; index++)
            {
                Marshal.ThrowExceptionForHR(collection.Item(index, out var device));
                bindings.Add(CreateBinding(device));
            }

            return bindings;
        }
        finally
        {
            Marshal.ReleaseComObject(collection);
        }
    }

    private DeviceBinding CreateBinding(IMMDevice device)
    {
        try
        {
            Marshal.ThrowExceptionForHR(device.GetId(out var deviceIdPointer));
            var deviceId = Marshal.PtrToStringUni(deviceIdPointer) ?? Guid.NewGuid().ToString("D");
            Marshal.FreeCoTaskMem(deviceIdPointer);
            var friendlyName = NormalizeDisplayName(ReadFriendlyName(device));
            Logger.Info($"Binding device '{friendlyName}' ({deviceId}).");
            var endpointVolume = ActivateEndpointVolume(device);
            var binding = new DeviceBinding(deviceId, friendlyName, device, endpointVolume, OnDeviceMuteChanged);
            return binding;
        }
        catch
        {
            Marshal.ReleaseComObject(device);
            throw;
        }
    }

    private static string ReadFriendlyName(IMMDevice device)
    {
        IPropertyStore? propertyStore = null;
        PropVariant propertyValue = default;

        try
        {
            Marshal.ThrowExceptionForHR(device.OpenPropertyStore(StorageMode.Read, out propertyStore));
            if (propertyStore is null)
            {
                return "Unknown microphone";
            }

            var key = PropertyKeys.DeviceFriendlyName;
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

    private static IAudioEndpointVolume ActivateEndpointVolume(IMMDevice device)
    {
        var iid = typeof(IAudioEndpointVolume).GUID;
        Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtx.InProcServer, IntPtr.Zero, out var endpointVolumePointer));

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

    private static string NormalizeDisplayName(string rawName)
    {
        var openIndex = rawName.LastIndexOf('(');
        var closeIndex = rawName.LastIndexOf(')');
        if (openIndex >= 0 && closeIndex > openIndex)
        {
            var inner = rawName[(openIndex + 1)..closeIndex].Trim();
            if (!string.IsNullOrWhiteSpace(inner))
            {
                return inner;
            }
        }

        return rawName.Trim();
    }

    private void ClearBindings()
    {
        foreach (var binding in _bindings.Values)
        {
            binding.Dispose();
        }

        _bindings.Clear();
    }

    private void OnDeviceMuteChanged(string deviceId, bool isMuted, Guid eventContext)
    {
        try
        {
            DeviceMuteChanged?.Invoke(this, new AudioMuteChangedEventArgs(deviceId, isMuted, eventContext));
        }
        catch
        {
            // Avoid tearing down the process from COM callback threads.
        }
    }

    private sealed class DeviceBinding : IDisposable
    {
        private readonly IMMDevice _device;
        private readonly IAudioEndpointVolume _endpointVolume;
        private readonly EndpointVolumeCallback _callback;

        public DeviceBinding(
            string id,
            string displayName,
            IMMDevice device,
            IAudioEndpointVolume endpointVolume,
            Action<string, bool, Guid> muteChanged)
        {
            Id = id;
            DisplayName = displayName;
            _device = device;
            _endpointVolume = endpointVolume;
            _callback = new EndpointVolumeCallback((isMuted, eventContext) =>
            {
                Logger.Info($"Callback received for '{DisplayName}' ({Id}), muted={isMuted}, context={eventContext}.");
                IsMuted = isMuted;
                muteChanged(Id, isMuted, eventContext);
            });

            Marshal.ThrowExceptionForHR(_endpointVolume.GetMute(out var initialMute));
            IsMuted = initialMute;
            Logger.Info($"Initial mute for '{DisplayName}' ({Id}) = {IsMuted}.");
            Logger.Info($"Registering volume callback for '{DisplayName}' ({Id}).");
            Marshal.ThrowExceptionForHR(_endpointVolume.RegisterControlChangeNotify(_callback));
            Logger.Info($"Volume callback registered for '{DisplayName}' ({Id}).");
        }

        public string Id { get; }

        public string DisplayName { get; }

        public bool IsMuted { get; private set; }

        public void SetMute(bool muted, Guid eventContext)
        {
            if (IsMuted == muted)
            {
                return;
            }

            Logger.Info($"SetMute '{DisplayName}' ({Id}) => {muted}, context={eventContext}.");
            Marshal.ThrowExceptionForHR(_endpointVolume.SetMute(muted, ref eventContext));
            IsMuted = muted;
        }

        public void Dispose()
        {
            Logger.Info($"Disposing binding for '{DisplayName}' ({Id}).");
            var hr = _endpointVolume.UnregisterControlChangeNotify(_callback);
            if (hr < 0)
            {
                Logger.Error($"UnregisterControlChangeNotify failed for '{DisplayName}' ({Id}), hr=0x{hr:X8}.");
            }
            Marshal.ReleaseComObject(_endpointVolume);
            Marshal.ReleaseComObject(_device);
        }
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class EndpointVolumeCallback : IAudioEndpointVolumeCallback
    {
        private readonly Action<bool, Guid> _onNotify;

        public EndpointVolumeCallback(Action<bool, Guid> onNotify)
        {
            _onNotify = onNotify;
        }

        public int OnNotify(IntPtr notifyData)
        {
            Logger.Info($"OnNotify entered, ptr=0x{notifyData.ToInt64():X}.");
            var eventContextBytes = new byte[16];
            Marshal.Copy(notifyData, eventContextBytes, 0, eventContextBytes.Length);
            var eventContext = new Guid(eventContextBytes);
            var muted = Marshal.ReadInt32(notifyData, 16) != 0;

            _onNotify(muted, eventContext);
            Logger.Info("OnNotify completed.");
            return 0;
        }
    }
}

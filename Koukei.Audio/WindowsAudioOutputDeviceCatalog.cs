using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Koukei.Audio;

/// <summary>Resolves the multimedia default endpoint before handing its stable ID to WASAPI.</summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsAudioOutputDeviceCatalog : IAudioOutputDeviceCatalog, IDsdCarrierProbe
{
    private readonly object _gate = new();
    private readonly IMMDeviceEnumerator _enumerator;
    private readonly Notifications _notifications;
    private bool _disposed;
    public event EventHandler? Changed;

    public WindowsAudioOutputDeviceCatalog()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("WASAPI requires Windows.");
        _enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
        _notifications = new Notifications(this);
        Marshal.ThrowExceptionForHR(_enumerator.RegisterEndpointNotificationCallback(_notifications));
    }
    public IReadOnlyList<AudioOutputDevice> GetDevices()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            string? defaultId = null;
            if (_enumerator.GetDefaultAudioEndpoint(0, 1, out var defaultDevice) >= 0)
            {
                try { Marshal.ThrowExceptionForHR(defaultDevice.GetId(out defaultId)); }
                finally { Marshal.ReleaseComObject(defaultDevice); }
            }
            Marshal.ThrowExceptionForHR(_enumerator.EnumAudioEndpoints(0, 1, out var devices));
            try
            {
                Marshal.ThrowExceptionForHR(devices.GetCount(out var count));
                var result = new List<AudioOutputDevice>();
                for (uint i = 0; i < count; i++)
                {
                    Marshal.ThrowExceptionForHR(devices.Item(i, out var device));
                    try
                    {
                        Marshal.ThrowExceptionForHR(device.GetId(out var id));
                        var name = id;
                        if (device.OpenPropertyStore(0, out var properties) >= 0)
                        {
                            try
                            {
                                var key = new PropertyKey { FormatId = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Id = 14 };
                                if (properties.GetValue(ref key, out var value) >= 0)
                                {
                                    try { if (value.Type == 31) name = Marshal.PtrToStringUni(value.Pointer) ?? id; }
                                    finally { PropVariantClear(ref value); }
                                }
                            }
                            finally { Marshal.ReleaseComObject(properties); }
                        }
                        result.Add(new("wasapi/" + id, name, id == defaultId));
                    }
                    finally { Marshal.ReleaseComObject(device); }
                }
                return result;
            }
            finally { Marshal.ReleaseComObject(devices); }
        }
    }
    public AudioOutputDevice Resolve(string deviceId) => GetDevices().FirstOrDefault(device =>
        deviceId == "auto" ? device.IsDefault : device.Id == deviceId)
        ?? throw new InvalidOperationException("The selected audio output device is unavailable.");

    bool IDsdCarrierProbe.SupportsCarrier(string endpoint, int rate, ushort validBits) =>
        SupportsCarrier(endpoint, rate, validBits);

    // Query the exact exclusive format before loading. An ordinary PCM
    // negotiation can silently substitute a different rate or bit depth.
    internal bool SupportsCarrier(string endpoint, int rate, ushort validBits)
    {
        const string prefix = "wasapi/";
        if (!endpoint.StartsWith(prefix, StringComparison.Ordinal)) return false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_enumerator.GetDevice(endpoint[prefix.Length..], out var device) < 0) return false;
            try
            {
                var iid = typeof(IAudioClient).GUID;
                if (device.Activate(ref iid, 23, IntPtr.Zero, out var client) < 0) return false;
                try
                {
                    var format = new WaveFormat
                    {
                        Tag = 0xfffe, Channels = 2, Rate = rate, BytesPerSecond = checked(rate * 8),
                        BlockAlign = 8, Bits = 32, Extra = 22, ValidBits = validBits, ChannelMask = 3,
                        SubFormat = new Guid("00000001-0000-0010-8000-00aa00389b71")
                    };
                    return client.IsFormatSupported(1, ref format, IntPtr.Zero) == 0;
                }
                finally { Marshal.ReleaseComObject(client); }
            }
            finally { Marshal.ReleaseComObject(device); }
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        public ushort Tag, Channels;
        public int Rate, BytesPerSecond;
        public ushort BlockAlign, Bits, Extra, ValidBits;
        public int ChannelMask;
        public Guid SubFormat;
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, IntPtr format, IntPtr session);
        [PreserveSig] int GetBufferSize(out uint frames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint frames);
        [PreserveSig] int IsFormatSupported(int mode, ref WaveFormat format, IntPtr closest);
    }
    private void Notify()
    {
        if (_disposed || Changed is not { } changed) return;
        foreach (EventHandler handler in changed.GetInvocationList())
            try { handler(this, EventArgs.Empty); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _enumerator.UnregisterEndpointNotificationCallback(_notifications);
            Marshal.ReleaseComObject(_enumerator);
        }
    }
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint mask, out IMMDeviceCollection devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
    }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IMMDevice device);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.Interface)] out IAudioClient result);
        [PreserveSig] int OpenPropertyStore(uint access, out IPropertyStore properties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropVariant value);
        [PreserveSig] int SetValue(ref PropertyKey key, ref PropVariant value);
        [PreserveSig] int Commit();
    }
    [ComVisible(true), Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
    }
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Notifications(WindowsAudioOutputDeviceCatalog owner) : IMMNotificationClient
    {
        public int OnDeviceStateChanged(string id, uint state) { owner.Notify(); return 0; }
        public int OnDeviceAdded(string id) { owner.Notify(); return 0; }
        public int OnDeviceRemoved(string id) { owner.Notify(); return 0; }
        public int OnDefaultDeviceChanged(int flow, int role, string? id) { if (flow == 0 && role == 1) owner.Notify(); return 0; }
        public int OnPropertyValueChanged(string id, PropertyKey key) { owner.Notify(); return 0; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct PropertyKey { public Guid FormatId; public uint Id; }
    [StructLayout(LayoutKind.Explicit, Size = 24)] private struct PropVariant
    { [FieldOffset(0)] public ushort Type; [FieldOffset(8)] public IntPtr Pointer; }
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);
}

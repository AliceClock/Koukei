using System.Diagnostics;
using System.Runtime.InteropServices;
using LibMpv.Managed.Rendering;

namespace Koukei.Video;

// Only affects the D3D11 device owned by this renderer. No profile, clock
// override, frame limiter or render-thread work is needed.
internal sealed class NvidiaVideoBoost : IDisposable
{
    private nint _device;
    // The driver can still use NVAPI while releasing its D3D11 objects after
    // the event loop exits. Keep the API loaded across renderer lifetimes.
    private static readonly Lazy<SetSleepMode?> Api = new(Initialize);
    private bool _unavailable = AppContext.TryGetSwitch("Koukei.Video.DisableGpuBoost", out var disabled) && disabled;
    private long _nextPowerCheck;
    private long _retryResetAt;
    private bool _mains;
    private volatile bool _active;
    internal bool Active => _active;
    internal int? Result { get; private set; }

    internal void Update(MpvD3D11Renderer renderer, bool heavy)
    {
        if (_unavailable) return;
        if (!heavy)
        {
            _nextPowerCheck = 0;
            if (!Active) return;
        }
        // No extra timer. Recheck immediately on entry, then at most once
        // per second while playing to notice AC removal or energy saver.
        if (heavy && Environment.TickCount64 >= _nextPowerCheck)
        {
            _mains = VideoGpuLoad.OnMains();
            _nextPowerCheck = Environment.TickCount64 + 1000;
        }
        var enable = heavy && _mains;
        if (enable == Active || (!enable && Environment.TickCount64 < _retryResetAt)) return;
        if (_device == 0 && !Open(renderer))
        {
            _unavailable = true;
            return;
        }
        SetBoost(enable);
    }

    private void SetBoost(bool enable)
    {
        var options = new SleepMode { Version = 0x10000u | (uint)Marshal.SizeOf<SleepMode>(), Boost = (byte)(enable ? 1 : 0) };
        Result = Api.Value!(_device, ref options);
        if (Result == 0)
        {
            _retryResetAt = 0;
            _active = enable;
        }
        else
        {
            if (_retryResetAt == 0) Trace.TraceWarning("NVIDIA video boost {0} failed ({1})", enable, Result);
            // Don't repeatedly try an unsupported device. A failed reset
            // still needs a retry and a final attempt at renderer teardown.
            if (enable) _unavailable = true;
            else _retryResetAt = Environment.TickCount64 + 1000;
        }
    }

    private static SetSleepMode? Initialize()
    {
        try
        {
            var init = Resolve<ApiCall>(0x0150e828);
            var unload = Resolve<ApiCall>(0xd22bdd7e);
            if (init == null || unload == null || init() != 0) return null;
            AppDomain.CurrentDomain.ProcessExit += (_, _) => unload();
            return Resolve<SetSleepMode>(0xac1ca9e0);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            return null;
        }
    }

    private bool Open(MpvD3D11Renderer renderer)
    {
        if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess || renderer.IsUsingSoftwareDevice) return false;

        // IDXGIDeviceSubObject::GetDevice. Release the chain immediately so
        // HDR/SDR changes can replace it. The renderer keeps the same device.
        using var chain = new SwapChainReference(renderer.AcquireSwapChainReference());
        var ptr = chain.DangerousGetHandle();
        var getDevice = Method<GetDevice>(ptr, 7);
        var id = new Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140");
        if (getDevice(ptr, ref id, out var device) < 0) return false;
        if (IsNvidia(device) && Api.Value != null)
        {
            _device = device;
            return true;
        }
        Marshal.Release(device);
        return false;
    }

    // On hybrid systems nvapi64.dll may be present even when the actual
    // composition device belongs to a different vendor.
    private static bool IsNvidia(nint device)
    {
        var dxgiId = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
        if (Marshal.QueryInterface(device, in dxgiId, out var dxgi) < 0) return false;
        try
        {
            if (Method<GetAdapter>(dxgi, 7)(dxgi, out var adapter) < 0) return false;
            try { return Method<GetDesc>(adapter, 8)(adapter, out var desc) >= 0 && desc.VendorId == 0x10de; }
            finally { Marshal.Release(adapter); }
        }
        finally { Marshal.Release(dxgi); }
    }

    public void Dispose()
    {
        if (_device != 0)
        {
            if (Active) SetBoost(false);
            Marshal.Release(_device);
            _device = 0;
        }
    }

    // NVIDIA nvapi.h NV_SET_SLEEP_MODE_PARAMS_V1. NvBool is a byte.
    [StructLayout(LayoutKind.Explicit, Size = 44)]
    private struct SleepMode
    {
        [FieldOffset(0)] public uint Version;
        [FieldOffset(5)] public byte Boost;
    }

    // DXGI_ADAPTER_DESC on x64, VendorId follows WCHAR Description[128].
    [StructLayout(LayoutKind.Explicit, Size = 304)]
    private struct AdapterDesc
    {
        [FieldOffset(256)] public uint VendorId;
    }

    private static T Method<T>(nint ptr, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(ptr), slot * IntPtr.Size));

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetAdapter(nint dxgi, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDesc(nint adapter, out AdapterDesc desc);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDevice(nint chain, ref Guid id, out nint device);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ApiCall();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetSleepMode(nint device, ref SleepMode options);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl)]
    private static extern nint QueryInterface(uint id);

    private static T? Resolve<T>(uint id) where T : Delegate
    {
        var address = QueryInterface(id);
        return address == 0 ? null : Marshal.GetDelegateForFunctionPointer<T>(address);
    }
}

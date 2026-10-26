using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Koukei.Video;

/// <summary>Owns one COM reference acquired on mpv's VO thread.</summary>
public sealed class SwapChainReference : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SwapChainReference(IntPtr ownedReference) : base(true) => SetHandle(ownedReference);
    public SwapChainReference AcquireLease()
    {
        var protectedHandle = false;
        try
        {
            DangerousAddRef(ref protectedHandle);
            Marshal.AddRef(handle);
            return new SwapChainReference(handle);
        }
        finally { if (protectedHandle) DangerousRelease(); }
    }
    protected override bool ReleaseHandle() { Marshal.Release(handle); return true; }
}

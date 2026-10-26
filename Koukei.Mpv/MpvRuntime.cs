using Koukei.Mpv.Interop;

namespace Koukei.Mpv;

/// <summary>Validates the native ABI before accepting playback requests.</summary>
public static class MpvRuntime
{
    public static void Validate() => MpvNativeLibraryResolver.ValidateKoukeiRuntime();
}

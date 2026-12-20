using System.Runtime.InteropServices;

namespace Koukei.Video;

internal readonly record struct VideoGpuLoad(int Width, int Height, double Fps)
{
    // Approximate source throughput of UHD at 48 fps. Account for playback
    // speed without requesting high clocks for ordinary HD playback.
    internal bool NeedsBoost(VideoPlaybackState state, RenderPreset preset, bool held) =>
        state is { Status: VideoPlaybackStatus.Playing, IsPaused: false, Speed: >= .25 and <= 4 } &&
        !held && preset != RenderPreset.PowerSaving &&
        Width > 0 && Height > 0 && Fps is > 0 and <= 1000 &&
        (long)Width * Height >= 6_000_000 && (double)Width * Height * Fps * state.Speed >= 390_000_000;

    internal static bool PowerAllowsBoost(byte ac, byte saver) => ac == 1 && saver == 0;

    internal static bool OnMains() => OperatingSystem.IsWindows() &&
        GetSystemPowerStatus(out var power) && PowerAllowsBoost(power.AcLineStatus, power.PowerSaver);

    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct PowerStatus
    {
        [FieldOffset(0)] public byte AcLineStatus;
        [FieldOffset(3)] public byte PowerSaver;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);
}

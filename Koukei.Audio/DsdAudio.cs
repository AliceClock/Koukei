using Koukei.Mpv;

namespace Koukei.Audio;

internal interface IDsdCarrierProbe
{
    bool SupportsCarrier(string endpoint, int rate, ushort validBits);
}

internal static class DsdAudio
{
    internal static readonly DsdTransport[] Routes = [DsdTransport.DoP, DsdTransport.PackedDoP];
    internal static ushort ValidBits(DsdTransport transport) => transport == DsdTransport.DoP ? (ushort)24 : (ushort)32;

    internal static void Configure(Dictionary<string, string> options, DsdTransport transport)
    {
        if (transport == DsdTransport.DoP) options["audio-spdif"] = "dsd";
        else options["audio-format"] = "s32";
        options["volume"] = "100";
        options["mute"] = "no";
        options["speed"] = "1";
        options["audio-pitch-correction"] = "no";
        options["replaygain"] = "no";
        options["gapless-audio"] = "no";
        options["af"] = "";
    }

    internal static bool IsExact(DsdTransport transport, int rate, AudioOutputFormat source, AudioOutputFormat output) =>
        source.SampleRate == rate && output.SampleRate == rate && source.Channels == 2 && output.Channels == 2 &&
        source.SampleFormat == output.SampleFormat &&
        (transport == DsdTransport.DoP && source.SampleFormat == "dop" ||
         transport == DsdTransport.PackedDoP && source.SampleFormat == "s32");

    internal static string Name(int rate) => rate % 44100 == 0 ? $"DSD{rate / 44100}" : "DSD";

    internal static int? SourceRate(string? codec, int? decodedRate) =>
        codec is "dsd_lsbf" or "dsd_lsbf_planar" or "dsd_msbf" or "dsd_msbf_planar" &&
        decodedRate is > 0 and <= int.MaxValue / 8 ? decodedRate * 8 : null;

    // For PCM conversion by libmpv, keep 44.1 kHz family rates
    // and avoid applying this policy to high-rate PCM or shared streams.
    internal static int? TargetRate(MpvSourceBitDepth.AudioFrames? source) =>
        source is { IsDsd: true, Rate: 705600 or 1411200 or 2822400 } ? 352800 : null;

    internal static int? ExclusiveRate(string file, CancellationToken token) => TargetRate(Read(file, token));

    internal static bool IsContainer(string file) =>
        Path.GetExtension(file).Equals(".dsf", StringComparison.OrdinalIgnoreCase) ||
        Path.GetExtension(file).Equals(".dff", StringComparison.OrdinalIgnoreCase);

    internal static MpvSourceBitDepth.AudioFrames? Read(string file, CancellationToken token)
    {
        if (!IsContainer(file)) return null;
        return MpvSourceBitDepth.ReadFrames(file, token) is { IsDsd: true } source ? source : null;
    }
}

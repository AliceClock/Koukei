using System.Buffers.Binary;

namespace Koukei.Mpv;

internal static partial class MpvSourceBitDepth
{
    // WavPack 4/5, one mono or stereo stream. Hybrid, DSD, float, custom
    // rates and unknown-length headers stay on the regular decoder path.
    private static AudioFrames? ReadWavPack(HeaderReader reader)
    {
        var header = reader.At(0, 32);
        if (header is null) return null;
        uint block = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4));
        int version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
        uint total = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(12));
        uint first = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(16));
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(20));
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24));
        const uint bothEnds = 0x1800, unsupported = 0x80000000 | 0x80 | 0x08;
        if (version is < 0x402 or > 0x410 || block <= 24 || block > reader.Length - 8 ||
            header[10] != 0 || first != 0 || count == 0 || total == uint.MaxValue ||
            (flags & (bothEnds | unsupported)) != bothEnds) return null;
        // GET_TOTAL_SAMPLES uses a radix of 2^32 - 1 (all ones is reserved).
        long samples = total + (long)header[11] * uint.MaxValue;
        ReadOnlySpan<int> rates = [6000, 8000, 9600, 11025, 12000, 16000, 22050, 24000,
            32000, 44100, 48000, 64000, 88200, 96000, 192000, 0];
        int rate = rates[(int)(flags >> 23) & 15];
        int bits = ((int)(flags & 3) + 1) * 8 - (int)((flags >> 13) & 31);
        if (rate == 0 || bits <= 0 || count > samples) return null;
        return new("wv", rate, (flags & 4) != 0 ? 1 : 2, bits, samples);
    }

    private static AudioFrames? ReadAiff(HeaderReader reader)
    {
        var form = reader.At(4, 8);
        if (form is null || !form.AsSpan(4).SequenceEqual("AIFF"u8)) return null;
        long end = 8L + BinaryPrimitives.ReadUInt32BigEndian(form);
        if (end > reader.Length) return null;
        AudioFrames? audio = null;
        long data = -1;
        for (long pos = 12; pos <= end - 8;)
        {
            var chunk = reader.At(pos, 8);
            if (chunk is null) return null;
            uint length = BinaryPrimitives.ReadUInt32BigEndian(chunk.AsSpan(4));
            pos += 8;
            if (length > end - pos) return null;
            if (chunk.AsSpan(0, 4).SequenceEqual("COMM"u8))
            {
                if (audio is not null || length != 18 || reader.At(pos, 18) is not { } common) return null;
                int channels = BinaryPrimitives.ReadUInt16BigEndian(common);
                uint frames = BinaryPrimitives.ReadUInt32BigEndian(common.AsSpan(2));
                int bits = BinaryPrimitives.ReadUInt16BigEndian(common.AsSpan(6));
                // AIFF stores the sample rate as an 80-bit extended float.
                int exponent = BinaryPrimitives.ReadUInt16BigEndian(common.AsSpan(8)) - 16383;
                ulong mantissa = BinaryPrimitives.ReadUInt64BigEndian(common.AsSpan(10));
                if (exponent is < 0 or > 30 || (mantissa >> 63) == 0) return null;
                int rate = (int)(mantissa >> (63 - exponent));
                if ((ulong)rate << (63 - exponent) != mantissa || channels == 0 || frames == 0 ||
                    bits is not (8 or 16 or 24 or 32)) return null;
                audio = new("aiff", rate, channels, bits, frames);
            }
            else if (chunk.AsSpan(0, 4).SequenceEqual("SSND"u8))
            {
                if (data >= 0 || length < 8 || reader.At(pos, 8) is not { } sound) return null;
                data = length - 8L - BinaryPrimitives.ReadUInt32BigEndian(sound);
                if (data <= 0) return null;
            }
            pos += length + (length & 1L);
        }
        return audio is { } pcm && data == pcm.Count * pcm.Channels * (pcm.Bits / 8) ? pcm : null;
    }

    // Xing/Info frame count excludes the metadata frame. LAME stores encoder
    // delay and end padding as two packed 12-bit values, in source samples.
    private static AudioFrames? ReadMp3(HeaderReader reader, long start)
    {
        var header = reader.At(start, 4);
        if (header is null || header[0] != 0xff || (header[1] & 0xe6) != 0xe2) return null;
        int version = (header[1] >> 3) & 3;
        if (version == 1 || header[2] >> 4 is 0 or 15) return null;
        int rate = ((header[2] >> 2) & 3) switch { 0 => 44100, 1 => 48000, 2 => 32000, _ => 0 };
        if (rate == 0) return null;
        rate >>= version == 3 ? 0 : version == 2 ? 1 : 2;
        bool mono = header[3] >> 6 == 3;
        int side = version == 3 ? (mono ? 17 : 32) : (mono ? 9 : 17);
        long xing = start + 4 + side;
        var info = reader.At(xing, 16);
        if (info is null || !(info.AsSpan(0, 4).SequenceEqual("Xing"u8) || info.AsSpan(0, 4).SequenceEqual("Info"u8))) return null;
        uint flags = BinaryPrimitives.ReadUInt32BigEndian(info.AsSpan(4));
        if ((flags & 1) == 0 || flags > 15) return null;
        long packets = BinaryPrimitives.ReadUInt32BigEndian(info.AsSpan(8));
        if (packets <= 0 || packets > (reader.Length - start) / 24) return null;
        if ((flags & 2) != 0 && BinaryPrimitives.ReadUInt32BigEndian(info.AsSpan(12)) > reader.Length - start) return null;
        var tag = reader.At(xing + 12 + ((flags & 2) != 0 ? 4 : 0) + ((flags & 4) != 0 ? 100 : 0) +
            ((flags & 8) != 0 ? 4 : 0), 24);
        if (tag is null || !(tag.AsSpan(0, 4).SequenceEqual("LAME"u8) ||
            tag.AsSpan(0, 4).SequenceEqual("Lavc"u8) || tag.AsSpan(0, 4).SequenceEqual("Lavf"u8))) return null;
        int delay = tag[21] * 16 + (tag[22] >> 4);
        int padding = (tag[22] & 15) * 256 + tag[23];
        long frames = packets * (version == 3 ? 1152 : 576) - delay - padding;
        const int decoderDelay = 529;
        return delay > 0 && padding >= decoderDelay && frames > 0
            ? new("mp3", rate, mono ? 1 : 2, 0, frames, delay + decoderDelay)
            : null;
    }

    // ADTS has no edit list. Count whole AAC-LC blocks, including any silence
    // encoded into the stream. Skip payloads and respect HeaderReader's budget.
    private static AudioFrames? ReadAdts(HeaderReader reader, long start)
    {
        int rate = 0, channels = 0;
        long samples = 0;
        while (start < reader.Length)
        {
            var frame = reader.At(start, 7);
            if (frame is null || frame[0] != 0xff || (frame[1] & 0xf6) != 0xf0 || frame[2] >> 6 != 1)
                return null;
            int currentRate = ((frame[2] >> 2) & 15) switch
            {
                0 => 96000, 1 => 88200, 2 => 64000, 3 => 48000, 4 => 44100, 5 => 32000, _ => 0
            };
            int layout = (frame[2] & 1) * 4 + (frame[3] >> 6);
            if (currentRate == 0 || layout == 0 || samples > 0 && (currentRate != rate || layout != channels)) return null;
            rate = currentRate;
            channels = layout;
            int size = ((frame[3] & 3) << 11) | (frame[4] << 3) | (frame[5] >> 5);
            if (size <= ((frame[1] & 1) == 1 ? 7 : 9) || size > reader.Length - start) return null;
            start += size;
            samples += 1024 * (1 + (frame[6] & 3));
        }
        return samples > 0 ? new("adts", rate, channels, 0, samples) : null;
    }

    // Only a single normal-speed audio edit has an unambiguous start here.
    // A raw ADTS stream has no equivalent declaration of encoder padding.
    private static AudioFrames? ReadMp4Frames(HeaderReader reader)
    {
        Box Child(Box parent, string type) =>
            reader.Children(parent.Payload, parent.End).FirstOrDefault(b => b.Type == type);

        var moov = Child(new("", 0, reader.Length), "moov");
        var tracks = reader.Children(moov.Payload, moov.End).Where(b => b.Type == "trak").ToArray();
        if (tracks.Length != 1) return null;
        var track = tracks[0];
        var mdia = Child(track, "mdia");
        var stbl = Child(Child(mdia, "minf"), "stbl");
        var stsd = Child(stbl, "stsd");
        var entries = reader.Children(stsd.Payload + 8, stsd.End);
        if (entries.Count != 1 || entries[0].Type is not ("mp4a" or "alac") || entries[0].End - entries[0].Payload < 28) return null;
        var audio = reader.At(entries[0].Payload, 28);
        if (audio is null) return null;
        int channels = BinaryPrimitives.ReadUInt16BigEndian(audio.AsSpan(16));
        if (channels <= 0) return null;
        // High-rate ALAC can have a zero sample-entry rate. The codec
        // configuration and media time scale must agree on the actual rate.
        bool alac = entries[0].Type == "alac";
        var config = alac ? AlacConfig(reader, entries[0]) : null;
        if (alac && (config is null || config[4] != 0 || config[5] is not (16 or 20 or 24 or 32) ||
            config[9] != channels)) return null;
        uint packetSize = config is null ? 1024 : BinaryPrimitives.ReadUInt32BigEndian(config);
        if (packetSize is 0 or > 65536) return null;

        // Accept constant packet duration with at most one shorter final packet.
        var stts = Child(stbl, "stts");
        var timing = reader.At(stts.Payload, (int)Math.Min(24, stts.End - stts.Payload));
        if (timing is not { Length: >= 16 }) return null;
        uint runs = BinaryPrimitives.ReadUInt32BigEndian(timing.AsSpan(4));
        long packets = BinaryPrimitives.ReadUInt32BigEndian(timing.AsSpan(8));
        uint first = BinaryPrimitives.ReadUInt32BigEndian(timing.AsSpan(12));
        if (runs is not (1 or 2) || packets == 0 || first == 0 || first > packetSize ||
            (first != packetSize && !(alac && packets == 1 && runs == 1))) return null;
        long samples = packets * first;
        if (runs == 2)
        {
            if (timing.Length < 24 || BinaryPrimitives.ReadUInt32BigEndian(timing.AsSpan(16)) != 1) return null;
            uint last = BinaryPrimitives.ReadUInt32BigEndian(timing.AsSpan(20));
            if (last == 0 || last > packetSize) return null;
            samples += last;
        }

        static (int Scale, long Duration) Time(HeaderReader reader, Box header)
        {
            var bytes = reader.At(header.Payload, (int)Math.Min(32, header.End - header.Payload));
            if (bytes is not { Length: >= 20 } || bytes[0] > 1) return default;
            if (bytes[0] == 1 && bytes.Length < 32) return default;
            var scale = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(bytes[0] == 1 ? 20 : 12));
            long duration = bytes[0] == 1 ? BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(24))
                : BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(16));
            return (scale, duration);
        }

        var (rate, duration) = Time(reader, Child(mdia, "mdhd"));
        int movieScale = Time(reader, Child(moov, "mvhd")).Scale;
        int codecRate = config is null ? BinaryPrimitives.ReadUInt16BigEndian(audio.AsSpan(24))
            : BinaryPrimitives.ReadInt32BigEndian(config.AsSpan(20));
        if (rate <= 0 || movieScale <= 0 || duration != samples || codecRate != rate) return null;
        var edits = Child(track, "edts");
        var list = Child(edits, "elst");
        if (config is not null && edits.End == 0) return new("alac", rate, channels, config[5], samples);
        var edit = reader.At(list.Payload, (int)Math.Min(28, list.End - list.Payload));
        if (edit is not { Length: >= 20 } || edit[0] > 1 || BinaryPrimitives.ReadUInt32BigEndian(edit.AsSpan(4)) != 1) return null;
        bool wide = edit[0] == 1;
        if (wide && edit.Length < 28 || BinaryPrimitives.ReadUInt32BigEndian(edit.AsSpan(wide ? 24 : 16)) != 65536) return null;
        long start = wide ? BinaryPrimitives.ReadInt64BigEndian(edit.AsSpan(16)) : BinaryPrimitives.ReadInt32BigEndian(edit.AsSpan(12));
        long length = wide ? BinaryPrimitives.ReadInt64BigEndian(edit.AsSpan(8)) : BinaryPrimitives.ReadUInt32BigEndian(edit.AsSpan(8));
        if (length <= 0) return null;
        double edited = length * (double)rate / movieScale;
        if (config is not null)
        {
            // A cut or an offset needs separate seek handling. Only use a full edit.
            if (start != 0 || Math.Abs(edited - samples) >= (double)rate / movieScale) return null;
            return new("alac", rate, channels, config[5], samples);
        }
        if (start is <= 0 or > 8192 || duration <= start) return null;
        // elst is in movie ticks, often milliseconds. mdhd includes the exact
        // short final packet in audio ticks, so avoid rounding the cut to ms.
        var frames = duration - start;
        if (movieScale >= rate && edited <= frames && frames - edited < 1024)
            frames = (long)Math.Round(edited);
        else if (Math.Abs(edited - frames) > (double)rate / movieScale)
            return null;
        if (frames <= 0) return null;
        return new("aac", rate, channels, 0, frames, (int)start);
    }
}

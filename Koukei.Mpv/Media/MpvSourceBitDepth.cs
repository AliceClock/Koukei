using System.Buffers.Binary;

namespace Koukei.Mpv;

/// <summary>
/// Reads source precision where libmpv only exposes the decoder's storage format.
/// All reads are bounded headers, not packet decoding. Unknown precision stays unknown.
/// </summary>
internal static partial class MpvSourceBitDepth
{
    public static int? Read(string filePath, string? codecName, int streamIndex, int? sourceTrackId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var reader = new HeaderReader(file, cancellationToken);
            var header = reader.At(0, 32);
            if (header is null) return CodecPrecision(codecName);
            if (header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || header.AsSpan(0, 4).SequenceEqual("RF64"u8))
                return ReadWave(reader, precisionOnly: true)?.Bits ?? CodecPrecision(codecName);
            if (header.AsSpan(0, 4).SequenceEqual(new byte[] { 0x1a, 0x45, 0xdf, 0xa3 }))
                return ReadMatroska(reader, codecName, streamIndex, sourceTrackId);
            if (codecName == "alac") return ReadAlac(reader, sourceTrackId);
            if (codecName == "flac") return ReadFlac(reader)?.Bits;
            if (codecName == "wavpack" && header.AsSpan(0, 4).SequenceEqual("wvpk"u8))
            {
                // WavPack block header: bytes stored and padding shift describe source precision.
                var flags = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(24));
                if ((flags & 0x80000000) != 0) return null; // DSD is not integer PCM.
                return Valid((int)((flags & 3) + 1) * 8 - (int)((flags >> 13) & 31));
            }
            if (codecName == "ape" && header.AsSpan(0, 4).SequenceEqual("MAC "u8))
            {
                var version = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(4));
                if (version is >= 3980 and <= 3990)
                {
                    var descriptorSize = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(8));
                    if (descriptorSize < 52) return null;
                    var precision = reader.At(descriptorSize + 16L, 2);
                    return precision is null ? null : Valid(BinaryPrimitives.ReadUInt16LittleEndian(precision));
                }
                if (version is >= 3800 and < 3980)
                {
                    var flags = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(8));
                    return (flags & 1) != 0 ? 8 : (flags & 8) != 0 ? 24 : 16;
                }
            }
            return CodecPrecision(codecName);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or OverflowException)
        {
            return null;
        }
    }

    internal readonly record struct AudioFrames(string Format, int Rate, int Channels, int Bits, long Count, int Priming = 0,
        long DataOffset = 0)
    {
        public bool SameFormat(AudioFrames other) =>
            Rate == other.Rate && Channels == other.Channels && Bits == other.Bits &&
            (Format == other.Format || (StereoDsd && other.StereoDsd) ||
                (Lossless && other.Lossless && Format != "float" && other.Format != "float"));

        public bool Lossless => Format is "flac" or "alac" or "aiff" or "wv" or "ape" or "pcm" or "float";
        public bool IsDsd => Format is "dsf" or "dsf-msb" or "dff";
        public bool StereoDsd => Channels == 2 && IsDsd;
    }

    // Only trust sample counts encoded in the container. A rounded duration or
    // bitrate estimate is not accurate enough to splice two resampled tracks.
    internal static AudioFrames? ReadFrames(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var reader = new HeaderReader(file, token);
            var magic = reader.At(0, 4);
            if (magic is null) return null;
            if (magic.AsSpan().SequenceEqual("RIFF"u8))
                return ReadWave(reader);
            if (magic.AsSpan().SequenceEqual("DSD "u8)) return ReadDsf(reader);
            if (magic.AsSpan().SequenceEqual("FRM8"u8)) return ReadDff(reader);
            if (reader.At(4, 4) is { } atom && atom.AsSpan().SequenceEqual("ftyp"u8))
                return ReadMp4Frames(reader);
            if (magic.AsSpan().SequenceEqual("wvpk"u8)) return ReadWavPack(reader);
            if (magic.AsSpan().SequenceEqual("MAC "u8)) return ReadApeFrames(reader);
            if (magic.AsSpan().SequenceEqual("FORM"u8)) return ReadAiff(reader);
            if (SkipId3(reader) is not { } start) return null;
            return ReadFlacStreamInfo(reader, start, reader.Length) ?? ReadMp3(reader, start) ?? ReadAdts(reader, start);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An unavailable future file must not prevent the current one opening.
        }
        return null;
    }

    private static AudioFrames? ReadApeFrames(HeaderReader reader)
    {
        if (reader.At(0, 16) is not { } descriptor ||
            BinaryPrimitives.ReadUInt16LittleEndian(descriptor.AsSpan(4)) is < 3980 or > 3990) return null;
        var offset = BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(8));
        if (offset < 52 || BinaryPrimitives.ReadUInt32LittleEndian(descriptor.AsSpan(12)) < 24 ||
            reader.At(offset, 24) is not { } header) return null;
        var blocks = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        var tail = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
        var frames = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
        var bits = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(16));
        var channels = BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(18));
        var rate = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(20));
        if (tail < 1 || tail > blocks || frames < 1 || bits is not (8 or 16 or 24 or 32) || rate <= 0 || channels == 0) return null;
        return new("ape", rate, channels, bits, (long)(frames - 1) * blocks + tail);
    }

    private static int? Valid(int value) => value is > 0 and <= 64 ? value : null;

    private static int? CodecPrecision(string? codec)
    {
        // These names describe encoded PCM, unlike audio-params/format (decoder output).
        if (codec is null) return null;
        foreach (var width in new[] { 8, 16, 24, 32, 64 })
            if (codec == $"pcm_s{width}" || codec == $"pcm_u{width}" ||
                codec == $"pcm_s{width}le" || codec == $"pcm_s{width}be" ||
                codec == $"pcm_u{width}le" || codec == $"pcm_u{width}be" ||
                codec == $"pcm_f{width}le" || codec == $"pcm_f{width}be" ||
                codec == $"pcm_s{width}le_planar" || codec == $"pcm_s{width}be_planar") return width;
        return null;
    }

    private static AudioFrames? ReadFlac(HeaderReader reader) =>
        SkipId3(reader) is { } start ? ReadFlacStreamInfo(reader, start, reader.Length) : null;

    private static long? SkipId3(HeaderReader reader)
    {
        long start = 0;
        var prefix = reader.At(0, 10);
        if (prefix is null) return null;
        if (prefix.AsSpan(0, 3).SequenceEqual("ID3"u8))
        {
            if (prefix.AsSpan(6, 4).ContainsAnyInRange((byte)128, byte.MaxValue)) return null;
            start = 10L + (prefix[6] << 21 | prefix[7] << 14 | prefix[8] << 7 | prefix[9]);
            if (prefix[3] == 4 && (prefix[5] & 16) != 0) start += 10;
        }
        return start;
    }

    private static AudioFrames? ReadFlacStreamInfo(HeaderReader reader, long start, long end)
    {
        if (start < 0 || end - start < 42) return null;
        var header = reader.At(start, 26);
        if (header is null || !header.AsSpan(0, 4).SequenceEqual("fLaC"u8) || (header[4] & 127) != 0 ||
            header[5] != 0 || header[6] != 0 || header[7] != 34) return null;
        // RFC 9639 STREAMINFO packs rate, channels, precision and total samples into 64 bits.
        var packed = BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(18, 8));
        return new("flac", (int)(packed >> 44), (int)((packed >> 41) & 7) + 1,
            (int)((packed >> 36) & 31) + 1, (long)(packed & 0xfffffffff));
    }

    private static int? ReadMatroska(HeaderReader reader, string? codecName, int streamIndex, int? sourceTrackId)
    {
        // Native mkv exposes TrackNumber as src-id, but lavf exposes AVStream.id (normally 0).
        // lavf's ff-index is AVStream.index: matroska_parse_tracks allocates streams in valid
        // TrackEntry order, before attachments. Refuse fallback if any entry could be skipped.
        // https://github.com/FFmpeg/FFmpeg/blob/master/libavformat/matroskadec.c
        var useSourceId = sourceTrackId is > 0;
        if (sourceTrackId is < 0 || !useSourceId && streamIndex < 0) return null;
        var segment = reader.EbmlChildren(0, reader.Length).FirstOrDefault(element => element.Id == 0x18538067);
        if (segment.End == 0) return null;
        var tracks = reader.EbmlChildren(segment.Payload, segment.End).FirstOrDefault(element => element.Id == 0x1654ae6b);
        if (tracks.End == 0 || tracks.UnknownSize) return null;
        EbmlElement[]? selected = null;
        var matches = 0;
        var ordinal = 0;
        var numbers = new HashSet<ulong>();
        foreach (var track in reader.EbmlChildren(tracks.Payload, tracks.End).Where(element => element.Id == 0xae))
        {
            if (track.UnknownSize) return null;
            var fields = reader.EbmlChildren(track.Payload, track.End).ToArray();
            var number = reader.EbmlUnsigned(fields.FirstOrDefault(element => element.Id == 0xd7));
            var type = reader.EbmlUnsigned(fields.FirstOrDefault(element => element.Id == 0x83));
            if (!useSourceId)
            {
                var id = reader.EbmlAscii(fields.FirstOrDefault(element => element.Id == 0x86));
                var consistentType = !string.IsNullOrEmpty(id) && (type switch
                {
                    1 => id[0] == 'V',
                    2 => id[0] == 'A',
                    17 or 33 => id[0] is 'D' or 'S',
                    _ => false
                });
                if (number is null or 0 || !numbers.Add(number.Value) || !consistentType) return null;
            }
            var matchesTrack = useSourceId ? number == (ulong)sourceTrackId!.Value : ordinal == streamIndex;
            ordinal++;
            if (!matchesTrack) continue;
            if (++matches > 1 || type != 2) return null;
            selected = fields;
        }
        if (matches != 1 || selected is null) return null;
        var codecId = reader.EbmlAscii(selected.FirstOrDefault(element => element.Id == 0x86));
        if (!MatroskaCodecMatches(codecId, codecName)) return null;
        var audio = selected.FirstOrDefault(element => element.Id == 0xe1);
        if (audio.End != 0 && !audio.UnknownSize)
        {
            var depth = reader.EbmlUnsigned(reader.EbmlChildren(audio.Payload, audio.End)
                .FirstOrDefault(element => element.Id == 0x6264));
            if (depth is > 0 and <= 64) return (int)depth.Value;
        }
        var codecPrivate = selected.FirstOrDefault(element => element.Id == 0x63a2);
        // The FLAC mapping stores fLaC + metadata blocks in CodecPrivate (RFC 9639 §10.2).
        if (codecId == "A_FLAC" && codecPrivate.End != 0 && !codecPrivate.UnknownSize)
            return ReadFlacStreamInfo(reader, codecPrivate.Payload, codecPrivate.End)?.Bits;
        return CodecPrecision(codecName);
    }

    private static bool MatroskaCodecMatches(string? codecId, string? codecName) => codecId switch
    {
        "A_FLAC" => codecName == "flac",
        "A_ALAC" => codecName == "alac",
        "A_WAVPACK4" => codecName == "wavpack",
        "A_APE" => codecName == "ape",
        "A_PCM/FLOAT/IEEE" => codecName is "pcm_f32le" or "pcm_f64le",
        "A_PCM/INT/LIT" => CodecPrecision(codecName) is not null &&
            (codecName is "pcm_s8" or "pcm_u8" || codecName!.StartsWith("pcm_s", StringComparison.Ordinal) && codecName.EndsWith("le", StringComparison.Ordinal)),
        "A_PCM/INT/BIG" => CodecPrecision(codecName) is not null &&
            (codecName is "pcm_s8" or "pcm_u8" || codecName!.StartsWith("pcm_s", StringComparison.Ordinal) && codecName.EndsWith("be", StringComparison.Ordinal)),
        _ => false
    };

    private static AudioFrames? ReadWave(HeaderReader reader, bool precisionOnly = false)
    {
        AudioFrames? source = null;
        int alignment = 0;
        var header = reader.At(0, 12);
        if (header is null || !header.AsSpan(8, 4).SequenceEqual("WAVE"u8)) return null;
        long position = 12;
        for (var count = 0; count < 4096 && position <= reader.Length - 8; count++)
        {
            var chunk = reader.At(position, 8);
            if (chunk is null) return null;
            var length = BinaryPrimitives.ReadUInt32LittleEndian(chunk.AsSpan(4));
            var payload = position + 8;
            if (length > reader.Length - payload) return null;
            if (chunk.AsSpan(0, 4).SequenceEqual("fmt "u8))
            {
                if (length < 16) return null;
                var format = reader.At(payload, (int)Math.Min(length, 40));
                if (format is null) return null;
                var tag = BinaryPrimitives.ReadUInt16LittleEndian(format);
                var containerBits = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(14));
                uint subType = tag;
                int bits = containerBits;
                if (tag == 0xfffe)
                {
                    if (length < 40 || BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(16)) < 22) return null;
                    // WAVE_FORMAT_EXTENSIBLE stores valid bits separately from its PCM container size.
                    subType = BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(24));
                    if (!format.AsSpan(28, 12).SequenceEqual(new byte[] { 0, 0, 16, 0, 128, 0, 0, 170, 0, 56, 155, 113 })) return null;
                    var valid = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(18));
                    if (valid > containerBits) return null;
                    if (valid != 0) bits = valid;
                }
                if (subType is not (1 or 3) || Valid(bits) is null) return null;
                var channels = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(2));
                var rate = BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(4));
                alignment = BinaryPrimitives.ReadUInt16LittleEndian(format.AsSpan(12));
                source = new(subType == 1 ? "pcm" : "float", rate, channels, bits, 0);
                if (precisionOnly) return source;
                if (alignment == 0 || alignment * 8 != channels * containerBits) return null;
            }
            else if (source is { } pcm && chunk.AsSpan(0, 4).SequenceEqual("data"u8))
            {
                return length % alignment == 0 ? pcm with { Count = length / alignment } : null;
            }
            position = payload + length + (length & 1);
        }
        return null;
    }

    private static byte[]? AlacConfig(HeaderReader reader, Box entry)
    {
        if (entry.End - entry.Payload < 28) return null;
        var audio = reader.At(entry.Payload, 28);
        if (audio is null) return null;
        var version = BinaryPrimitives.ReadUInt16BigEndian(audio.AsSpan(8));
        var extension = version switch { 0 => 28, 1 => 44, 2 => 64, _ => -1 };
        if (extension < 0 || entry.Payload + extension > entry.End) return null;
        var configs = reader.Children(entry.Payload + extension, entry.End);
        foreach (var wave in configs.Where(box => box.Type == "wave").ToArray())
            configs.AddRange(reader.Children(wave.Payload, wave.End));
        var config = configs.FirstOrDefault(box => box.Type == "alac" && box.End - box.Payload >= 28);
        if (config.End == 0) return null;
        return reader.At(config.Payload + 4, 24);
    }

    private static int? ReadAlac(HeaderReader reader, int? sourceTrackId)
    {
        // ISO BMFF track IDs bind the ALACSpecificConfig to the requested audio stream.
        var moov = reader.Children(0, reader.Length).FirstOrDefault(box => box.Type == "moov");
        if (moov.End == 0) return null;
        var matches = new List<(uint Id, int Bits)>();
        foreach (var track in reader.Children(moov.Payload, moov.End).Where(box => box.Type == "trak"))
        {
            var children = reader.Children(track.Payload, track.End);
            var tkhd = children.FirstOrDefault(box => box.Type == "tkhd");
            var trackHeader = reader.At(tkhd.Payload, (int)Math.Min(32, tkhd.End - tkhd.Payload));
            if (trackHeader is null || trackHeader.Length < 24 || trackHeader[0] > 1) continue;
            var id = BinaryPrimitives.ReadUInt32BigEndian(trackHeader.AsSpan(trackHeader[0] == 1 ? 20 : 12));
            var mdia = children.FirstOrDefault(box => box.Type == "mdia");
            var minf = reader.Children(mdia.Payload, mdia.End).FirstOrDefault(box => box.Type == "minf");
            var stbl = reader.Children(minf.Payload, minf.End).FirstOrDefault(box => box.Type == "stbl");
            var stsd = reader.Children(stbl.Payload, stbl.End).FirstOrDefault(box => box.Type == "stsd");
            if (stsd.End - stsd.Payload < 8) continue;
            foreach (var entry in reader.Children(stsd.Payload + 8, stsd.End).Where(box => box.Type == "alac"))
            {
                var cookie = AlacConfig(reader, entry);
                if (cookie is not null && cookie[4] == 0 && cookie[5] is > 0 and <= 32)
                    matches.Add((id, cookie[5]));
            }
        }
        var selected = sourceTrackId is > 0 ? matches.Where(item => item.Id == sourceTrackId).ToArray() : matches.ToArray();
        return selected.Length == 1 ? selected[0].Bits : null;
    }

    private readonly record struct Box(string Type, long Payload, long End);
    private readonly record struct EbmlElement(uint Id, long Payload, long End, bool UnknownSize);

    private sealed class HeaderReader(FileStream file, CancellationToken token, int readBudget = 16384)
    {
        private int _remainingReads = readBudget;
        public long Length => file.Length;

        public byte[]? At(long offset, int count)
        {
            token.ThrowIfCancellationRequested();
            if (--_remainingReads < 0 || count < 0 || count > 64 || offset < 0 || offset > Length - count) return null;
            var data = new byte[count];
            file.Position = offset;
            file.ReadExactly(data);
            return data;
        }

        public IEnumerable<EbmlElement> EbmlChildren(long start, long end, bool strict = false)
        {
            if (start < 0 || end > Length || end < start) yield break;
            var position = start;
            for (var count = 0; (strict || count < 4096) && position <= end - 2; count++)
            {
                if (!TryReadVint(position, end, 4, true, out var id, out var idLength) ||
                    !TryReadVint(position + idLength, end, 8, false, out var size, out var sizeLength)) break;
                var payload = position + idLength + sizeLength;
                var unknownSize = size == (1UL << (7 * sizeLength)) - 1;
                if (!unknownSize && size > (ulong)(end - payload)) break;
                // Only Segment and Cluster allow unknown lengths. Indexing requires
                // definite cluster boundaries before inspecting individual blocks.
                if (unknownSize && id is not (0x18538067 or 0x1f43b675)) break;
                var next = unknownSize ? end : payload + (long)size;
                yield return new((uint)id, payload, next, unknownSize);
                if (unknownSize) { position = end; break; }
                position = next;
            }
            if (strict && position != end) throw new InvalidDataException("Incomplete Matroska element.");
        }

        public ulong? EbmlUnsigned(EbmlElement element)
        {
            var count = element.End - element.Payload;
            if (element.UnknownSize || count is < 1 or > 8) return null;
            var data = At(element.Payload, (int)count);
            if (data is null) return null;
            ulong value = 0;
            foreach (var item in data) value = (value << 8) | item;
            return value;
        }

        public string? EbmlAscii(EbmlElement element)
        {
            var count = element.End - element.Payload;
            if (element.UnknownSize || count is < 1 or > 64) return null;
            var data = At(element.Payload, (int)count);
            return data is null ? null : System.Text.Encoding.ASCII.GetString(data).TrimEnd('\0');
        }

        public bool TryReadVint(long position, long end, int maximumLength, bool keepMarker, out ulong value, out int length)
        {
            value = 0;
            length = 1;
            if (position >= end || At(position, 1) is not { } first || first[0] == 0) return false;
            var marker = 0x80;
            while ((first[0] & marker) == 0) { marker >>= 1; length++; }
            if (length > maximumLength || length > end - position || At(position, length) is not { } bytes) return false;
            value = (ulong)(keepMarker ? bytes[0] : bytes[0] & (marker - 1));
            for (var i = 1; i < length; i++) value = (value << 8) | bytes[i];
            return true;
        }

        public List<Box> Children(long start, long end)
        {
            var result = new List<Box>();
            if (start < 0 || end > Length || end < start) return result;
            for (var position = start; position <= end - 8 && result.Count < 4096;)
            {
                var header = At(position, 8);
                if (header is null) break;
                ulong size = BinaryPrimitives.ReadUInt32BigEndian(header);
                var payload = position + 8;
                if (size == 1)
                {
                    var extended = At(payload, 8);
                    if (extended is null) break;
                    size = BinaryPrimitives.ReadUInt64BigEndian(extended);
                    payload += 8;
                }
                else if (size == 0) size = (ulong)(end - position);
                if (size < (ulong)(payload - position) || size > (ulong)(end - position)) break;
                var next = position + (long)size;
                result.Add(new Box(System.Text.Encoding.ASCII.GetString(header, 4, 4), payload, next));
                position = next;
            }
            return result;
        }
    }
}

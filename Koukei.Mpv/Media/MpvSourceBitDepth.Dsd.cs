using System.Buffers.Binary;

namespace Koukei.Mpv;

internal static partial class MpvSourceBitDepth
{
    // libavcodec decodes one PCM frame per byte per channel. Use that time
    // base for EDL offsets and keep the original one-bit rate for display.
    private static AudioFrames? ReadDsf(HeaderReader reader)
    {
        var head = reader.At(0, 28);
        var fmt = reader.At(28, 52);
        var data = reader.At(80, 12);
        if (head == null || fmt == null || data == null ||
            BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(4)) != 28 ||
            !fmt.AsSpan(0, 4).SequenceEqual("fmt "u8) || BinaryPrimitives.ReadInt64LittleEndian(fmt.AsSpan(4)) != 52 ||
            BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(16)) != 0 ||
            !data.AsSpan(0, 4).SequenceEqual("data"u8)) return null;
        int channels = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(24));
        int rate = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(28));
        int order = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(32));
        long samples = BinaryPrimitives.ReadInt64LittleEndian(fmt.AsSpan(36));
        int block = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(44));
        long size = BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(4));
        if (channels is < 1 or > 6 || rate <= 0 || rate % 8 != 0 || order is not (1 or 8) ||
            block != 4096 || size < 12 || size > reader.Length - 80 || samples <= 0 || samples % 8 != 0 ||
            (samples / 8 + block - 1) / block * block != (size - 12) / channels || (size - 12) % channels != 0)
            return null;
        return new(order == 1 ? "dsf" : "dsf-msb", rate / 8, channels, 1, samples / 8, DataOffset: 92);
    }

    private static AudioFrames? ReadDff(HeaderReader reader)
    {
        var header = reader.At(0, 16);
        if (header == null || !header.AsSpan(12, 4).SequenceEqual("DSD "u8)) return null;
        long length = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(4));
        if (length < 4 || length > reader.Length - 12) return null;
        int channels = 0, rate = 0;
        bool raw = false;
        foreach (var (tag, start, bytes) in Chunks(16, length + 12))
        {
            if (tag == "DSD " && raw && rate > 0 && rate % 8 == 0 && channels is >= 1 and <= 6 &&
                bytes > 0 && bytes % channels == 0)
                return new("dff", rate / 8, channels, 1, bytes / channels, DataOffset: start);
            if (tag != "PROP" || bytes < 4 || reader.At(start, 4) is not { } kind ||
                !kind.AsSpan().SequenceEqual("SND "u8)) continue;
            foreach (var (name, offset, size) in Chunks(start + 4, start + bytes))
            {
                if (name == "FS  " && size == 4 && reader.At(offset, 4) is { } hz)
                    rate = BinaryPrimitives.ReadInt32BigEndian(hz);
                if (name == "CHNL" && size >= 2 && reader.At(offset, 2) is { } count)
                    channels = BinaryPrimitives.ReadUInt16BigEndian(count);
                if (name == "CMPR" && size >= 4 && reader.At(offset, 4) is { } codec)
                    raw = codec.AsSpan().SequenceEqual("DSD "u8);
            }
        }
        return null;

        IEnumerable<(string Tag, long Start, long Size)> Chunks(long position, long end)
        {
            for (int i = 0; i < 128 && position <= end - 12; i++)
            {
                if (reader.At(position, 12) is not { } chunk) yield break;
                var size = BinaryPrimitives.ReadInt64BigEndian(chunk.AsSpan(4));
                position += 12;
                if (size < 0 || size > end - position) yield break;
                yield return (System.Text.Encoding.ASCII.GetString(chunk, 0, 4), position, size);
                position += size + (size & 1);
            }
        }
    }
}

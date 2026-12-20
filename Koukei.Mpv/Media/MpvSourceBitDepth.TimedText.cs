using System.Buffers.Binary;

namespace Koukei.Mpv;

internal static partial class MpvSourceBitDepth
{
    // ISO BMFF timed text. Fragmented streams, composition offsets and complex edits
    // defer to the decoder instead of publishing an incorrectly timed transcript.
    private static List<IndexedCaption>? Mp4Captions(HeaderReader reader, FileStream file,
        int? sourceId, int? streamIndex, CancellationToken token)
    {
        Box Child(Box parent, string name) => reader.Children(parent.Payload, parent.End).FirstOrDefault(b => b.Type == name);
        byte[] Read(Box box, long offset, int count) =>
            offset >= 0 && offset <= box.End - box.Payload - count && reader.At(box.Payload + offset, count) is { } data
                ? data : throw new InvalidDataException("Truncated timed text table.");
        uint Number(Box box, long offset) => BinaryPrimitives.ReadUInt32BigEndian(Read(box, offset, 4));
        uint IdOrScale(Box box) => Number(box, Read(box, 0, 1)[0] == 1 ? 20 : 12);
        var movie = reader.Children(0, reader.Length).FirstOrDefault(b => b.Type == "moov");
        if (movie.End == 0 || Child(movie, "mvex").End > 0) return null;
        var tracks = reader.Children(movie.Payload, movie.End).Where(b => b.Type == "trak");
        var track = sourceId > 0 ? tracks.FirstOrDefault(t => IdOrScale(Child(t, "tkhd")) == sourceId)
            : tracks.ElementAtOrDefault(streamIndex ?? -1);
        if (track.End == 0) return null;
        var media = Child(track, "mdia");
        var scale = IdOrScale(Child(media, "mdhd"));
        var table = Child(Child(media, "minf"), "stbl");
        var description = Child(table, "stsd");
        if (scale == 0 || Child(table, "ctts").End != 0 || Number(description, 4) != 1 ||
            !Read(description, 12, 4).AsSpan().SequenceEqual("tx3g"u8)) return null;

        double origin = 0;
        var edits = Child(Child(track, "edts"), "elst");
        if (edits.End != 0)
        {
            var count = Number(edits, 4);
            if (count is 0 or > 2 || Read(edits, 0, 1)[0] != 0) return null;
            if (count == 2)
            {
                var movieScale = IdOrScale(Child(movie, "mvhd"));
                if (movieScale == 0 || Number(edits, 12) != uint.MaxValue) return null;
                origin = Number(edits, 8) / (double)movieScale;
            }
            var last = 8 + 12 * (count - 1);
            if (Number(edits, last + 8) != 65536 || Number(edits, last + 4) > int.MaxValue) return null;
            origin -= Number(edits, last + 4) / (double)scale;
        }
        var sizes = Child(table, "stsz");
        var fixedSize = Number(sizes, 4);
        var sampleCount = Number(sizes, 8);
        if (sampleCount is < 1 or > 200000) return null;
        var times = Child(table, "stts");
        var durations = new uint[sampleCount];
        var runCount = Number(times, 4);
        if (runCount > sampleCount) return null;
        int index = 0;
        for (int i = 0; i < runCount; i++)
        {
            var count = Number(times, 8 + 8 * i);
            if (count == 0 || count > sampleCount - index) return null;
            Array.Fill(durations, Number(times, 12 + 8 * i), index, (int)count);
            index += (int)count;
        }
        if (index != sampleCount) return null;
        var offsets = Child(table, "stco");
        if (offsets.End == 0) offsets = Child(table, "co64");
        var chunks = Number(offsets, 4);
        var map = Child(table, "stsc");
        var maps = Number(map, 4);
        if (chunks > sampleCount || maps > chunks || maps == 0 || Number(map, 8) != 1) return null;
        var captions = new List<IndexedCaption>();
        var budget = 16 * 1024 * 1024;
        index = 0;
        long elapsed = 0;
        int range = 0;
        for (int chunk = 0; chunk < chunks; chunk++)
        {
            if (range + 1 < maps && Number(map, 8 + (range + 1) * 12) == chunk + 1) range++;
            var samples = Number(map, 12 + range * 12);
            if (samples == 0 || samples > sampleCount - index || Number(map, 16 + range * 12) != 1) return null;
            long position = offsets.Type == "co64" ? BinaryPrimitives.ReadInt64BigEndian(Read(offsets, 8 + chunk * 8, 8))
                : Number(offsets, 8 + chunk * 4);
            for (int i = 0; i < samples; i++, index++)
            {
                var size = fixedSize == 0 ? Number(sizes, 12 + index * 4) : fixedSize;
                if (size < 2 || position < 0 || position > reader.Length - size || reader.At(position, 2) is not { } bytes) return null;
                var length = BinaryPrimitives.ReadUInt16BigEndian(bytes);
                if (length + 2 > size) return null;
                var start = origin + elapsed / (double)scale;
                elapsed += durations[index];
                if (length != 0 && durations[index] != 0)
                {
                    var value = ReadCaptionText(file, position + 2, length, ref budget, token).Trim();
                    if (value.Length > 0) captions.Add(new(value, start, origin + elapsed / (double)scale));
                }
                position += size;
            }
        }
        return index == sampleCount && range + 1 == maps ? captions : null;
    }
}

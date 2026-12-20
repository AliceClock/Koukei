using System.Buffers.Binary;

namespace Koukei.Mpv;

// Present compatible stereo tracks as one seekable, uncompressed input.
// Opening an EDL segment resets the DSD decoder's FIR history at every cut.
// Only container packing changes here. Decoded playback still uses libmpv.
internal sealed class DsdAlbum(bool packDoP = false)
{
    internal readonly record struct Part(string File, MpvSourceBitDepth.AudioFrames Audio, long Start, long Count);
    private readonly List<Part> _parts = [];
    internal IReadOnlyList<Part> Parts => _parts;
    internal string Uri { get; } = $"koukei-dsd://{Guid.NewGuid():N}.{(packDoP ? "wav" : "dff")}";
    internal bool InvertMarker { get; set; }
    internal IReader OpenReader() => packDoP ? new DopReader(this) : new Reader(this);

    internal interface IReader : IDisposable
    {
        long Length { get; }
        long Seek(long position);
        int Read(Span<byte> destination);
    }

    internal void PrependTail(Part last) =>
        _parts.Insert(0, last with { Start = last.Start + last.Count - 1, Count = 1 });

    internal void Add(string path, MpvSourceBitDepth.AudioFrames audio, long start, long count) =>
        _parts.Add(new(path, audio, start, count));

    internal sealed class Reader : IReader
    {
        private const int Block = 4096;
        private static readonly byte[] Reversed = Enumerable.Range(0, 256).Select(i =>
        {
            int value = 0;
            for (int bit = 0; bit < 8; bit++) value = value * 2 + ((i >> bit) & 1);
            return (byte)value;
        }).ToArray();
        private readonly byte[] _planar = new byte[Block * 2];
        private readonly byte[] _packed = new byte[Block * 2];
        private readonly DsdAlbum _album;
        private readonly byte[] _header;
        private FileStream? _file;
        private int _track = -1;
        private long _block = -1;
        private long _position;
        public long Length { get; }

        internal Reader(DsdAlbum album, bool raw = false)
        {
            _album = album;
            long bytes = checked(album.Parts.Sum(p => p.Count) * 2);
            _header = raw ? [] : Header(album.Parts[0].Audio.Rate * 8, bytes);
            Length = checked(bytes + _header.Length);
        }

        private static byte[] Header(int rate, long bytes)
        {
            using var stream = new MemoryStream(118);
            void Chunk(ReadOnlySpan<byte> id, long size)
            {
                stream.Write(id);
                Span<byte> length = stackalloc byte[8];
                BinaryPrimitives.WriteInt64BigEndian(length, size);
                stream.Write(length);
            }
            Chunk("FRM8"u8, bytes + 106);
            stream.Write("DSD "u8);
            Chunk("FVER"u8, 4);
            stream.Write("\x01\x05\0\0"u8);
            Chunk("PROP"u8, 62);
            stream.Write("SND "u8);
            Chunk("FS  "u8, 4);
            Span<byte> hz = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(hz, rate);
            stream.Write(hz);
            Chunk("CHNL"u8, 10);
            stream.Write("\0\x02SLFTSRGT"u8);
            Chunk("CMPR"u8, 8);
            stream.Write("DSD \u0003DSD"u8);
            Chunk("DSD "u8, bytes);
            return stream.ToArray();
        }

        public long Seek(long position) => position < 0 || position > Length ? -1 : _position = position;

        public int Read(Span<byte> destination)
        {
            int written = 0;
            if (_position < _header.Length)
            {
                written = Math.Min(destination.Length, _header.Length - (int)_position);
                _header.AsSpan((int)_position, written).CopyTo(destination);
                _position += written;
            }
            long offset = _position - _header.Length;
            for (int i = 0; written < destination.Length && i < _album.Parts.Count; i++)
            {
                var part = _album.Parts[i];
                long size = part.Count * 2;
                if (offset < size)
                {
                    if (i != _track)
                    {
                        _file?.Dispose();
                        _file = File.Open(part.File, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        _track = i;
                        _block = -1;
                    }
                    int count = (int)Math.Min(size - offset, destination.Length - written);
                    ReadPart(part.Audio, part.Start * 2 + offset, destination.Slice(written, count));
                    written += count;
                    _position += count;
                    offset += count;
                }
                offset -= size;
            }
            return written;
        }

        private void ReadPart(MpvSourceBitDepth.AudioFrames audio, long offset, Span<byte> target)
        {
            if (audio.Format == "dff")
            {
                _file!.Position = audio.DataOffset + offset;
                _file.ReadExactly(target);
                return;
            }
            // DSF stores a left and a right block, padding only the last pair.
            // Cache the interleaved block for byte-granular reads and seeks.
            while (!target.IsEmpty)
            {
                long block = offset / _packed.Length;
                if (block != _block)
                {
                    _file!.Position = audio.DataOffset + block * _packed.Length;
                    _file.ReadExactly(_planar);
                    for (int i = 0; i < Block; i++)
                    {
                        var left = _planar[i];
                        var right = _planar[i + Block];
                        _packed[2 * i] = audio.Format == "dsf" ? Reversed[left] : left;
                        _packed[2 * i + 1] = audio.Format == "dsf" ? Reversed[right] : right;
                    }
                    _block = block;
                }
                int start = (int)(offset % _packed.Length);
                int take = Math.Min(target.Length, _packed.Length - start);
                _packed.AsSpan(start, take).CopyTo(target);
                target = target[take..];
                offset += take;
            }
        }

        public void Dispose() => _file?.Dispose();
    }
}

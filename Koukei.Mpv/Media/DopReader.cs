namespace Koukei.Mpv;

// Some WASAPI drivers reject 24 valid bits in a 32-bit container but accept
// 32/32. Supply the identical left-aligned DoP words via a seekable RF64
// input. No decoding, sample conversion, or temporary audio files.
internal sealed class DopReader : DsdAlbum.IReader
{
    private readonly DsdAlbum.Reader _dsd;
    private readonly byte[] _header;
    private readonly bool _invert;
    private readonly byte[] _raw = new byte[16384];
    private readonly byte[] _carrier = new byte[32768];
    private long _cached = -1;
    private long _position;
    public long Length { get; }

    internal DopReader(DsdAlbum album)
    {
        _dsd = new(album, raw: true);
        _invert = album.InvertMarker;
        int rate = album.Parts[0].Audio.Rate / 2;
        long frames = checked((_dsd.Length + 3) / 4);
        using var stream = new MemoryStream(80);
        using var writer = new BinaryWriter(stream);
        writer.Write("RF64"u8);
        writer.Write(uint.MaxValue);
        writer.Write("WAVEds64"u8);
        writer.Write(28);
        writer.Write(checked(frames * 8 + 72));
        writer.Write(frames * 8);
        writer.Write(frames);
        writer.Write(0);
        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((ushort)1);
        writer.Write((ushort)2);
        writer.Write(rate);
        writer.Write(rate * 8);
        writer.Write((ushort)8);
        writer.Write((ushort)32);
        writer.Write("data"u8);
        writer.Write(uint.MaxValue);
        _header = stream.ToArray();
        Length = checked(_header.Length + frames * 8);
    }

    public long Seek(long position) => position < 0 || position > Length ? -1 : _position = position;

    public int Read(Span<byte> destination)
    {
        int count = (int)Math.Min(destination.Length, Length - _position);
        destination = destination[..count];
        if (_position < _header.Length)
        {
            int size = Math.Min(_header.Length - (int)_position, count);
            _header.AsSpan((int)_position, size).CopyTo(destination);
            _position += size;
            destination = destination[size..];
        }
        while (!destination.IsEmpty)
        {
            long offset = _position - _header.Length;
            long block = offset / _carrier.Length;
            if (block != _cached) Fill(block);
            int start = (int)(offset % _carrier.Length);
            int size = Math.Min(destination.Length, _carrier.Length - start);
            _carrier.AsSpan(start, size).CopyTo(destination);
            _position += size;
            destination = destination[size..];
        }
        return count;
    }

    private void Fill(long block)
    {
        _dsd.Seek(block * _raw.Length);
        int size = _dsd.Read(_raw);
        // Pad a lone final byte per channel with DSD idle only at album EOF.
        // The raw reader joins adjacent tracks before pairing the bytes.
        if (size % 4 != 0) _raw[size] = _raw[size + 1] = 0x69;
        for (int i = 0; i < size; i += 4)
        {
            // Interleaved MSB-first L0 R0 L1 R1 -> little endian s32.
            // Every block has an even frame count, including after seeks.
            byte marker = ((i & 4) == 0) ^ _invert ? (byte)0x05 : (byte)0xfa;
            int j = i * 2;
            _carrier[j] = _carrier[j + 4] = 0;
            _carrier[j + 1] = _raw[i + 2];
            _carrier[j + 2] = _raw[i];
            _carrier[j + 5] = _raw[i + 3];
            _carrier[j + 6] = _raw[i + 1];
            _carrier[j + 3] = _carrier[j + 7] = marker;
        }
        _cached = block;
    }

    public void Dispose() => _dsd.Dispose();
}

using System.Buffers.Binary;
using System.Text;
using Koukei.Mpv;

namespace Koukei.Application.Tests;

public sealed class EmbeddedCaptionTests
{
    [Fact]
    public void TimedTextSelectsTheRequestedTrackAndUsesMediaTime()
    {
        using var folder = new TempDirectory("timed-text");
        var path = Path.Combine(folder.Path, "sample.mp4");
        static byte[] U(uint value)
        {
            var bytes = new byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
            return bytes;
        }
        static byte[] Box(string type, params byte[][] fields)
        {
            var content = fields.SelectMany(x => x).ToArray();
            return [.. U((uint)content.Length + 8), .. Encoding.ASCII.GetBytes(type), .. content];
        }
        byte[] sample = [0, 5, .. "Hello"u8.ToArray(), 0, 0, 0, 6, .. "歌词"u8.ToArray()];
        var sizes = Box("stsz", U(0), U(0), U(3), U(7), U(2), U(8));
        var times = Box("stts", U(0), U(3), U(1), U(1000), U(1), U(500), U(1), U(1000));
        var locations = Box("stco", U(0), U(1), U(8));
        var map = Box("stsc", U(0), U(1), U(1), U(3), U(1));
        var table = Box("stbl", Box("stsd", U(0), U(1), Box("tx3g")), map, sizes, times, locations);
        var media = Box("mdia", Box("mdhd", U(0), U(0), U(0), U(1000)), Box("minf", table));
        var track = Box("trak", Box("tkhd", U(0), U(0), U(0), U(22)), media);
        byte[] bytes = [.. Box("mdat", sample), .. Box("moov", track)];
        File.WriteAllBytes(path, bytes);
        var token = TestContext.Current.CancellationToken;
        Assert.Null(MpvSourceBitDepth.ReadCaptions(path, 12, 0, token));
        var lines = MpvSourceBitDepth.ReadCaptions(path, 22, null, token)!;
        Assert.Equal(2, lines.Length);
        Assert.Equal("歌词", lines[1].Text);
        Assert.Equal(1.5, lines[1].Start);
        Assert.Equal(2.5, lines[1].End);
        File.WriteAllBytes(path, bytes[..^2]);
        Assert.Null(MpvSourceBitDepth.ReadCaptions(path, 22, 0, token));
        Assert.Throws<OperationCanceledException>(() => MpvSourceBitDepth.ReadCaptions(path, 22, 0, new(true)));
    }
}

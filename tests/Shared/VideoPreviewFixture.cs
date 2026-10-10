using System.Text;

namespace Koukei.Tests.Shared;

internal static class VideoPreviewFixture
{
    // A tiny uncompressed AVI avoids a dependency on an installed FFmpeg CLI.
    // The application still uses its real FFmpeg decoder to probe and extract it.
    public static string Create(string directory, int frames = 20)
    {
        const int width = 96, height = 64;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(frames);
        const int frameSize = width * height * 3;
        var path = Path.Combine(directory, "Import preview.avi");
        using var stream = File.Create(path);
        using var writer = new BinaryWriter(stream, Encoding.ASCII);
        void FourCc(string text) => writer.Write(Encoding.ASCII.GetBytes(text));
        void Chunk(string name, Action contents)
        {
            FourCc(name);
            var sizePosition = stream.Position;
            writer.Write(0);
            contents();
            var end = stream.Position;
            stream.Position = sizePosition;
            writer.Write((int)(end - sizePosition - 4));
            stream.Position = end;
            if ((end & 1) != 0) writer.Write((byte)0);
        }
        Chunk("RIFF", () =>
        {
            FourCc("AVI ");
            Chunk("LIST", () =>
            {
                FourCc("hdrl");
                Chunk("avih", () =>
                {
                    foreach (var value in new[] { 100000, frameSize * 10, 0, 0x10, frames, 0, 1, frameSize, width, height, 0, 0, 0, 0 }) writer.Write(value);
                });
                Chunk("LIST", () =>
                {
                    FourCc("strl");
                    Chunk("strh", () =>
                    {
                        FourCc("vids"); FourCc("DIB ");
                        foreach (var value in new[] { 0, 0, 0, 1, 10, 0, frames, frameSize, -1, 0 }) writer.Write(value);
                        writer.Write((short)0); writer.Write((short)0); writer.Write((short)width); writer.Write((short)height);
                    });
                    Chunk("strf", () =>
                    {
                        writer.Write(40); writer.Write(width); writer.Write(height);
                        writer.Write((short)1); writer.Write((short)24);
                        foreach (var value in new[] { 0, frameSize, 0, 0, 0, 0 }) writer.Write(value);
                    });
                });
            });
            Chunk("LIST", () =>
            {
                FourCc("movi");
                for (var frame = 0; frame < frames; frame++)
                    Chunk("00db", () =>
                    {
                        for (var y = 0; y < height; y++)
                            for (var x = 0; x < width; x++)
                            {
                                writer.Write((byte)(x * 255 / width));
                                writer.Write((byte)(y * 255 / height));
                                writer.Write((byte)200);
                            }
                    });
            });
            Chunk("idx1", () =>
            {
                for (var frame = 0; frame < frames; frame++)
                {
                    FourCc("00db"); writer.Write(0x10); writer.Write(4 + frame * (frameSize + 8)); writer.Write(frameSize);
                }
            });
        });
        return path;
    }
}

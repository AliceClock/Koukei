using System.Buffers.Binary;
using LibMpv.Managed.Interop;

namespace Koukei.Video;

public sealed partial class MpvVideoPlaybackService
{
    // Ask libmpv for the decoded frame, bypassing display mapping, OSD and
    // subtitle compositing. Do not retag an SDR render or change the swap chain.
    internal Task<string> SaveHdrPictureAsync(Guid session, string? path = null, CancellationToken token = default) =>
        ExecuteAsync(() =>
        {
            RequireVideoSession(session);
            lock (_colorGate)
            {
                var status = _colorStatus;
                if (!status.CanExportHdr) throw new InvalidOperationException("No compatible HDR frame.");
                var file = Path.GetFullPath(path ?? Path.ChangeExtension(CreateScreenshotPath(), "hdr.png"));
                var temp = Path.Combine(Path.GetDirectoryName(file)!, $"{Guid.NewGuid():N}.png");
                try
                {
                    try
                    {
                        Property("screenshot-sw", "yes");
                        Property("screenshot-high-bit-depth", "yes");
                        Property("screenshot-tag-colorspace", "yes");
                        ThrowIfError("HDR PNG", MpvCommandInvoker.Invoke(_handle, "screenshot-to-file", temp, "video"));
                    }
                    finally
                    {
                        Property("screenshot-sw", "no");
                        Property("screenshot-high-bit-depth", "no");
                        Property("screenshot-tag-colorspace", "no");
                    }
                    VerifyHdrPng(temp, status.Source);
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, file);
                    return file;
                }
                finally { File.Delete(temp); }
            }
        }, token);

    // Check the encoder actually returned 16-bit full-range BT.2020 RGB with
    // the original PQ or HLG transfer before publishing the file.
    private static void VerifyHdrPng(string path, VideoTransfer transfer)
    {
        using var input = File.OpenRead(path);
        Span<byte> bytes = stackalloc byte[33];
        input.ReadExactly(bytes);
        if (BinaryPrimitives.ReadUInt64BigEndian(bytes) != 0x89504E470D0A1A0AUL ||
            !bytes[12..16].SequenceEqual("IHDR"u8) || bytes[24] != 16 || bytes[25] != 2)
            throw new InvalidDataException("Expected a 16-bit RGB PNG.");
        while (input.Position < input.Length)
        {
            input.ReadExactly(bytes[..8]);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(bytes);
            if (bytes[4..8].SequenceEqual("IDAT"u8)) break;
            if (length == 4 && bytes[4..8].SequenceEqual("cICP"u8))
            {
                input.ReadExactly(bytes[..4]);
                if (bytes[0] == 9 && bytes[1] == (transfer == VideoTransfer.Pq ? 16 : 18) &&
                    bytes[2] == 0 && bytes[3] == 1) return;
                break;
            }
            input.Seek(length + 4L, System.IO.SeekOrigin.Current);
        }
        throw new InvalidDataException("Missing or mismatched HDR color information.");
    }
}

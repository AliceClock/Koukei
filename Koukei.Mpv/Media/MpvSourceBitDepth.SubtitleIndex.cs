using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace Koukei.Mpv;

internal static partial class MpvSourceBitDepth
{
    internal sealed record IndexedCaption(string Text, double Start, double End);

    // Only index seekable local text tracks. Any incomplete scan falls back to mpv's
    // loaded cues. Never initiate a seek, change tracks or copy the audio/video payload.
    internal static IndexedCaption[]? ReadCaptions(string path, int? sourceId, int? streamIndex, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sourceId == null && streamIndex == null) return null;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 16384);
            var reader = new HeaderReader(file, token, 32_000_000);
            if (reader.At(0, 4) is not { } magic) return null;
            var results = BinaryPrimitives.ReadUInt32BigEndian(magic) == 0x1a45dfa3
                ? MatroskaCaptions(reader, file, sourceId, streamIndex, token)
                : Mp4Captions(reader, file, sourceId, streamIndex, token);
            return results is { Count: > 0 } ? results.OrderBy(c => c.Start).ToArray() : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
            or DecoderFallbackException or OverflowException or RegexMatchTimeoutException)
        {
            return null;
        }
    }

    private static List<IndexedCaption>? MatroskaCaptions(HeaderReader reader, FileStream file,
        int? sourceId, int? streamIndex, CancellationToken token)
    {
        var segment = reader.EbmlChildren(0, reader.Length).FirstOrDefault(e => e.Id == 0x18538067);
        if (segment.End == 0) return null;
        IEnumerable<EbmlElement> Inside(EbmlElement e) => reader.EbmlChildren(e.Payload, e.End, strict: true);
        var tracks = Inside(segment).FirstOrDefault(e => e.Id == 0x1654ae6b);
        var info = Inside(segment).FirstOrDefault(e => e.Id == 0x1549a966);
        var scale = reader.EbmlUnsigned(Inside(info).FirstOrDefault(e => e.Id == 0x2ad7b1)) ?? 1000000;
        if (scale == 0) return null;
        int index = 0;
        ulong selected = 0;
        string? codec = null;
        foreach (var track in Inside(tracks).Where(e => e.Id == 0xae))
        {
            var fields = Inside(track).Take(1024).ToArray();
            if (reader.EbmlUnsigned(fields.FirstOrDefault(e => e.Id == 0xd7)) is not { } number || number == 0) return null;
            var match = sourceId > 0 ? number == (ulong)sourceId.Value : streamIndex == index;
            index++;
            if (!match) continue;
            if (reader.EbmlUnsigned(fields.FirstOrDefault(e => e.Id == 0x83)) != 17 ||
                fields.Any(e => e.Id is 0x6d80 or 0x23314f or 0x56aa)) return null;
            codec = reader.EbmlAscii(fields.FirstOrDefault(e => e.Id == 0x86));
            selected = number;
            break;
        }
        if (codec is not ("S_TEXT/UTF8" or "S_TEXT/ASS" or "S_TEXT/SSA" or "S_TEXT/WEBVTT")) return null;
        var captions = new List<IndexedCaption>();
        var budget = 16 * 1024 * 1024;
        foreach (var cluster in Inside(segment).Where(e => e.Id == 0x1f43b675))
        {
            if (cluster.UnknownSize) return null;
            ulong? clock = null;
            foreach (var element in Inside(cluster))
            {
                if (element.Id == 0xe7) { clock = reader.EbmlUnsigned(element); continue; }
                if (element.Id is not (0xa0 or 0xa3)) continue;
                var block = element;
                ulong? duration = null;
                if (element.Id == 0xa0)
                {
                    foreach (var part in Inside(element))
                        if (part.Id == 0xa1) block = part;
                        else if (part.Id == 0x9b) duration = reader.EbmlUnsigned(part);
                    if (block.Id != 0xa1) return null;
                }
                if (!reader.TryReadVint(block.Payload, block.End, 8, false, out var id, out var length)) return null;
                if (id != selected) continue;
                if (clock == null || duration is null or 0 || block.Payload + length + 3 > block.End ||
                    reader.At(block.Payload + length, 3) is not { } header || (header[2] & 6) != 0) return null;
                var start = ((double)clock.Value + BinaryPrimitives.ReadInt16BigEndian(header)) * scale / 1e9;
                var end = start + duration.Value * (double)scale / 1e9;
                var offset = block.Payload + length + 3;
                var text = ReadCaptionText(file, offset, checked((int)(block.End - offset)), ref budget, token);
                if (codec is "S_TEXT/ASS" or "S_TEXT/SSA")
                {
                    var parts = text.Split(',', 9);
                    if (parts.Length != 9) return null;
                    text = Regex.Replace(parts[8], @"\{[^}]*\}", "", RegexOptions.NonBacktracking)
                        .Replace(@"\N", "\n").Replace(@"\n", "\n").Replace(@"\h", " ");
                }
                else text = PlainCaption(text);
                if (!string.IsNullOrWhiteSpace(text)) captions.Add(new(text.Trim(), start, end));
                if (captions.Count > 100000) return null;
            }
        }
        return captions;
    }

    private static string PlainCaption(string text) => System.Net.WebUtility.HtmlDecode(
        Regex.Replace(text, @"</?(?:i|b|u|s|font|c|v|ruby|rt)(?:[ .][^>]*)?>", "", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking));

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    private static string ReadCaptionText(FileStream file, long position, int size, ref int budget, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (position < 0 || size is < 0 or > 262144 || size > budget || position > file.Length - size)
            throw new InvalidDataException("Invalid subtitle size.");
        budget -= size;
        var bytes = new byte[size];
        file.Position = position;
        file.ReadExactly(bytes);
        return StrictUtf8.GetString(bytes);
    }
}

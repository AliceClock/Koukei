using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Koukei.Audio;

// CUE indices count 1/75 second CD frames. Keep them integral until the source rate is known.
internal sealed record CueTrack(string Sheet, int Number, string Title, string? Artist, string? Album, int Start, int? End)
{
    internal (long Start, long Length) Range(int rate, long count)
    {
        long Sample(int frame) => ((long)frame * rate + 37) / 75;
        var start = Sample(Start);
        var end = End is { } last ? Sample(last) : count;
        if (Start < 0 || end <= start || end > count) throw new InvalidDataException(Sheet);
        return (start, end - start);
    }
}

internal static partial class CueSheet
{
    [GeneratedRegex(@"^INDEX\s+01\s+(\d{1,5}):([0-5]\d):([0-7]\d)$", RegexOptions.IgnoreCase)]
    private static partial Regex IndexPattern();

    internal static IReadOnlyList<(string Path, CueTrack Track)> Read(string sheet)
    {
        var bytes = File.ReadAllBytes(sheet);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(54936).GetString(bytes);
        }
        var result = new List<(string Path, CueTrack Track)>();
        string? source = null, album = null, albumArtist = null, title = null, artist = null;
        int number = 0, lastNumber = 0;
        bool indexed = false, firstInFile = true;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } raw)
        {
            var line = raw.Trim();
            var split = line.IndexOfAny([' ', '\t']);
            if (split < 0) continue;
            var value = line[(split + 1)..].Trim();
            switch (line[..split].ToUpperInvariant())
            {
                case "FILE":
                    if (number != 0 && !indexed) throw new InvalidDataException(sheet);
                    var end = value.LastIndexOfAny([' ', '\t']);
                    if (end <= 0) throw new InvalidDataException(sheet);
                    var file = value[..end].Trim().Trim('"').Replace('/', '\\');
                    if (file.StartsWith(@"\\", StringComparison.Ordinal) || file.Contains(':') && !Path.IsPathFullyQualified(file))
                        throw new InvalidDataException(sheet);
                    source = Path.GetFullPath(file, Path.GetDirectoryName(Path.GetFullPath(sheet))!);
                    number = 0;
                    firstInFile = true;
                    break;
                case "TRACK":
                    var parts = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (source == null || number != 0 && !indexed || parts.Length != 2 ||
                        !parts[1].Equals("AUDIO", StringComparison.OrdinalIgnoreCase) ||
                        !int.TryParse(parts[0], out number) || number <= lastNumber) throw new InvalidDataException(sheet);
                    lastNumber = number;
                    indexed = false;
                    title = artist = null;
                    break;
                case "TITLE":
                    if (number == 0) album = value.Trim('"');
                    else title = value.Trim('"');
                    break;
                case "PERFORMER":
                    if (number == 0) albumArtist = value.Trim('"');
                    else artist = value.Trim('"');
                    break;
                case "INDEX" when value.StartsWith("01", StringComparison.Ordinal):
                    var match = IndexPattern().Match(line);
                    int Part(int i) => int.Parse(match.Groups[i].Value, CultureInfo.InvariantCulture);
                    if (source == null || number == 0 || indexed || !match.Success || Part(3) >= 75)
                        throw new InvalidDataException(sheet);
                    int start = (Part(1) * 60 + Part(2)) * 75 + Part(3);
                    if (!firstInFile)
                    {
                        var previous = result[^1];
                        if (start <= previous.Track.Start) throw new InvalidDataException(sheet);
                        result[^1] = (source, previous.Track with { End = start });
                    }
                    var label = string.IsNullOrWhiteSpace(title) ? $"{number:00} · {Path.GetFileNameWithoutExtension(source)}" : title;
                    result.Add((source, new(sheet, number, label, artist ?? albumArtist, album, start, null)));
                    firstInFile = false;
                    indexed = true;
                    break;
            }
        }
        if (result.Count == 0 || !indexed || number == 0) throw new InvalidDataException(sheet);
        return result;
    }
}

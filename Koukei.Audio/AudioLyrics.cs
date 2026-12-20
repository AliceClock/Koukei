using System.Text;
using System.Text.RegularExpressions;

namespace Koukei.Audio;

public enum AudioLyricsSource
{
    None,
    Sidecar,
    Embedded
}

public enum AudioLyricsEncoding
{
    Auto,
    Utf8,
    Gb18030,
    Big5,
    ShiftJis,
    Utf16Le,
    Utf16Be
}

/// <summary>A UTF-16 range in the original lyric, timed on the same clock as its line.</summary>
public readonly record struct LyricWord(TimeSpan Timestamp, int Start, int Length);

public sealed record AudioLyricLine(TimeSpan? Timestamp, string Text)
{
    // Keep the legacy multiline text for consumers that need both languages.
    public string Original
    {
        get
        {
            var index = Text.AsSpan().IndexOfAny('\r', '\n');
            return index < 0 ? Text : Text[..index];
        }
    }
    public string Translation
    {
        get
        {
            var index = Text.AsSpan().IndexOfAny('\r', '\n');
            return index < 0 ? string.Empty : Text.AsSpan(index).TrimStart("\r\n").ToString();
        }
    }
    public string Romanization { get; init; } = string.Empty;
    public IReadOnlyList<LyricWord> Words { get; init; } = Array.Empty<LyricWord>();
    public TimeSpan? WordsEnd { get; init; }

    internal AudioLyricLine Shift(TimeSpan delta)
    {
        if (delta == TimeSpan.Zero || Timestamp is not { } start) return this;
        TimeSpan Move(TimeSpan time) => time + delta < TimeSpan.Zero ? TimeSpan.Zero : time + delta;
        if (Words.Count == 0) return this with { Timestamp = Move(start) };
        if (WordsEnd + delta <= TimeSpan.Zero) return this with { Timestamp = TimeSpan.Zero, Words = [], WordsEnd = null };
        // A negative LRC offset may bring several syllables before playback starts.
        var first = 0;
        while (first + 1 < Words.Count && Words[first + 1].Timestamp + delta <= TimeSpan.Zero) first++;
        var shifted = new LyricWord[Words.Count - first];
        for (var i = first; i < Words.Count; i++)
            shifted[i - first] = Words[i] with { Timestamp = Move(Words[i].Timestamp) };
        shifted[0] = shifted[0] with { Start = 0, Length = shifted[0].Start + shifted[0].Length };
        return this with { Timestamp = Move(start), Words = shifted, WordsEnd = WordsEnd is { } end ? Move(end) : null };
    }
}

public sealed record AudioLyricsDocument(
    IReadOnlyList<AudioLyricLine> Lines,
    bool IsSynchronized,
    AudioLyricsSource Source)
{
    public static AudioLyricsDocument Empty { get; } = new(
        Array.Empty<AudioLyricLine>(),
        IsSynchronized: false,
        AudioLyricsSource.None);
}

public static partial class AudioLyricsLoader
{
    private const int MaximumLyricsBytes = 2 * 1024 * 1024;
    private const int MaximumLyricsCharacters = 2 * 1024 * 1024;
    private const int MaximumLyricsLineCount = 20_000;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    static AudioLyricsLoader()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static async Task<AudioLyricsDocument> LoadAsync(
        string filePath,
        string? embeddedLyrics,
        string? linkedLyricsFilePath = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var result = await TrackLyrics.LoadAsync(filePath, null, embeddedLyrics, linkedLyricsFilePath,
            AudioLyricsSource.None, null, AudioLyricsEncoding.Auto, cancellationToken).ConfigureAwait(false);
        return result.Document;
    }

    /// <summary>An explicit source must never silently fall back to a different song's lyrics.</summary>
    public static Task<AudioLyricsDocument> LoadSelectedAsync(string path, CancellationToken cancellationToken = default) =>
        LoadSelectedAsync(path, AudioLyricsEncoding.Auto, cancellationToken);

    public static async Task<AudioLyricsDocument> LoadSelectedAsync(
        string path, AudioLyricsEncoding encoding, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path)) throw new FileNotFoundException(null, path);
        if (new FileInfo(path).Length > MaximumLyricsBytes) throw new InvalidDataException("Lyrics file is too large.");
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (bytes.Length > MaximumLyricsBytes) throw new InvalidDataException("Lyrics file is too large.");
        return Parse(DecodeLyrics(bytes, encoding), AudioLyricsSource.Sidecar);
    }

    public static AudioLyricsDocument MergeTranslation(AudioLyricsDocument original, AudioLyricsDocument translation) =>
        MergeCompanion(original, translation, romanization: false);

    /// <summary>Only separate companion files use approximate matching. Keep the original clock and word ranges.</summary>
    internal static AudioLyricsDocument MergeCompanion(AudioLyricsDocument original, AudioLyricsDocument companion, bool romanization)
    {
        if (!original.IsSynchronized || !companion.IsSynchronized) return original;

        AudioLyricLine[]? merged = null;
        int i = 0, j = 0;
        while (i < original.Lines.Count && j < companion.Lines.Count)
        {
            var line = original.Lines[i];
            var other = companion.Lines[j];
            if (line.Timestamp is not { } start || other.Timestamp is not { } translated) return original;

            var distance = (start - translated).Duration();
            if (distance > TimeSpan.FromMilliseconds(250) ||
                !IsIsolated(original.Lines, i, distance) || !IsIsolated(companion.Lines, j, distance))
            {
                if (start < translated) i++;
                else j++;
                continue;
            }

            if (line.Text != "♪" && other.Text != "♪" &&
                (!romanization || (line.Romanization.Length == 0 && other.Original != line.Original)))
            {
                var updated = romanization
                    ? line with { Romanization = other.Original }
                    : line with { Text = string.Join(Environment.NewLine, line.Text.Split(Environment.NewLine)
                        .Concat(other.Text.Split(Environment.NewLine)).Distinct(StringComparer.Ordinal)) };
                if (updated != line)
                {
                    merged ??= original.Lines.ToArray();
                    merged[i] = updated;
                }
            }
            i++;
            j++;
        }
        return merged is null ? original : original with { Lines = merged };

        // Keep an uncertainty gap between fast neighboring lines on both timelines.
        static bool IsIsolated(IReadOnlyList<AudioLyricLine> lines, int index, TimeSpan distance)
        {
            var time = lines[index].Timestamp;
            var gap = distance * 3;
            return (index == 0 || time - lines[index - 1].Timestamp >= gap) &&
                   (index + 1 == lines.Count || lines[index + 1].Timestamp - time >= gap);
        }
    }

    public static AudioLyricsDocument Parse(
        string? content,
        AudioLyricsSource source = AudioLyricsSource.Embedded)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaximumLyricsCharacters)
        {
            return AudioLyricsDocument.Empty;
        }

        var parsedLines = new List<(TimeSpan Timestamp, AudioLyricLine Primary, List<string> Text)>();
        var plainLines = new List<AudioLyricLine>();
        List<string>? currentText = null;
        var offset = TimeSpan.Zero;
        var lines = NormalizeEscapedLineBreaks(content)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');

        for (var lineIndex = 0;
             lineIndex < lines.Length && lineIndex < MaximumLyricsLineCount;
             lineIndex++)
        {
            var rawLine = lines[lineIndex];
            var line = rawLine.Trim();
            if (line.Length == 0)
            {
                currentText = null;
                continue;
            }

            var offsetMatch = OffsetRegex().Match(line);
            if (offsetMatch.Success &&
                int.TryParse(offsetMatch.Groups["milliseconds"].Value, out var offsetMilliseconds))
            {
                offset = TimeSpan.FromMilliseconds(offsetMilliseconds);
                currentText = null;
                continue;
            }

            var timestampMatches = TimestampRegex().Matches(line);
            if (timestampMatches.Count == 0)
            {
                if (MetadataTagRegex().IsMatch(line))
                {
                    currentText = null;
                    continue;
                }
                var continuation = RemoveInlineTimestamps(line);
                if (continuation.Length == 0) continue;
                if (currentText is not null) currentText.Add(continuation);
                else plainLines.Add(new AudioLyricLine(null, continuation));
                continue;
            }

            // Untimed translations directly below a timed row share all its timestamps.
            currentText = [];
            AudioLyricLine? primary = null;

            foreach (Match timestampMatch in timestampMatches)
            {
                if (parsedLines.Count >= MaximumLyricsLineCount)
                {
                    break;
                }

                if (TryParseTimestamp(timestampMatch, out var timestamp))
                {
                    if (primary is null)
                    {
                        primary = ParsePrimary(timestamp, TimestampRegex().Replace(line, string.Empty));
                        if (primary.Text.Length > 0) currentText.Add(primary.Text);
                    }
                    parsedLines.Add((timestamp, primary, currentText));
                }
            }
        }

        if (parsedLines.Count == 0)
        {
            return plainLines.Count == 0
                ? AudioLyricsDocument.Empty
                : new AudioLyricsDocument(plainLines, IsSynchronized: false, source);
        }

        // A repeated timestamp also repeats all following translations when rendered.
        var remaining = MaximumLyricsCharacters;
        foreach (var row in parsedLines)
        {
            foreach (var part in row.Text)
            {
                remaining -= part.Length;
                if (remaining < 0) return AudioLyricsDocument.Empty;
            }
        }

        var synchronizedLines = parsedLines
            .GroupBy(line => line.Timestamp + offset < TimeSpan.Zero ? TimeSpan.Zero : line.Timestamp + offset)
            .OrderBy(static group => group.Key)
            .Select(group =>
            {
                AudioLyricLine? primary = null;
                var parts = new List<string>();
                var romanization = string.Empty;
                foreach (var line in group)
                {
                    foreach (var text in line.Text)
                    {
                        // Preserve the role of a romanization exported in a single LRC.
                        const string marker = "[romaji]";
                        if (text.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                        {
                            if (romanization.Length == 0) romanization = text[marker.Length..].TrimStart();
                            continue;
                        }
                        // The inline clock references the first occurrence of a repeated chorus.
                        primary ??= line.Primary.Shift(line.Timestamp - line.Primary.Timestamp!.Value + offset);
                        parts.Add(text);
                    }
                }
                if (primary is null) return new AudioLyricLine(group.Key, romanization.Length > 0 ? romanization : "♪");
                return primary with
                {
                    Text = string.Join(Environment.NewLine, parts.Distinct(StringComparer.Ordinal)),
                    Romanization = romanization
                };
            })
            .ToArray();

        return new AudioLyricsDocument(synchronizedLines, IsSynchronized: true, source);
    }

    private static AudioLyricLine ParsePrimary(TimeSpan start, string text)
    {
        if (!text.Contains('<')) return new(start, text.Trim());
        var markers = new List<(TimeSpan Time, int Index)>();
        var removed = 0;
        var valid = true;
        var clean = InlineTimestampRegex().Replace(text, match =>
        {
            if (!TryParseTimestamp(match, out var time, inline: true)) valid = false;
            markers.Add((time, match.Index - removed));
            removed += match.Length;
            return string.Empty;
        });
        var leading = clean.Length - clean.AsSpan().TrimStart().Length;
        var line = new AudioLyricLine(start, clean.Trim());
        if (!valid || markers.Count == 0 || line.Text.Length == 0) return line;

        var words = new List<LyricWord>();
        var position = 0;
        var timestamp = start;
        foreach (var marker in markers)
        {
            var boundary = Math.Clamp(marker.Index - leading, 0, line.Text.Length);
            if (marker.Time < timestamp || (boundary > position && marker.Time == timestamp) ||
                (boundary < line.Text.Length && char.IsLowSurrogate(line.Text[boundary]))) return line;
            if (boundary > position) words.Add(new(timestamp, position, boundary - position));
            position = boundary;
            timestamp = marker.Time;
        }
        if (position < line.Text.Length)
            words.Add(new(timestamp, position, line.Text.Length - position));
        return line with { Words = words.ToArray(), WordsEnd = position == line.Text.Length ? timestamp : null };
    }

    private static bool TryParseTimestamp(Match match, out TimeSpan timestamp, bool inline = false)
    {
        timestamp = default;
        if (!int.TryParse(match.Groups["minutes"].Value, out var minutes) ||
            !decimal.TryParse(
                match.Groups["seconds"].Value.Replace(',', '.'),
                System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.InvariantCulture,
                out var seconds) || (inline && seconds >= 60))
        {
            return false;
        }

        var hours = match.Groups["hours"].Success &&
                    int.TryParse(match.Groups["hours"].Value, out var parsedHours)
            ? parsedHours
            : 0;
        timestamp = TimeSpan.FromHours(hours) +
                    TimeSpan.FromMinutes(minutes) +
                    TimeSpan.FromMilliseconds((long)(seconds * 1000));
        return true;
    }

    private static string DecodeLyrics(byte[] bytes, AudioLyricsEncoding selection = AudioLyricsEncoding.Auto)
    {
        if (selection != AudioLyricsEncoding.Auto)
        {
            var codePage = selection switch
            {
                AudioLyricsEncoding.Utf8 => 65001,
                AudioLyricsEncoding.Gb18030 => 54936,
                AudioLyricsEncoding.Big5 => 950,
                AudioLyricsEncoding.ShiftJis => 932,
                AudioLyricsEncoding.Utf16Le => 1200,
                AudioLyricsEncoding.Utf16Be => 1201,
                _ => throw new ArgumentOutOfRangeException(nameof(selection))
            };
            var encoding = Encoding.GetEncoding(codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            var skip = bytes.AsSpan().StartsWith(encoding.Preamble) ? encoding.Preamble.Length : 0;
            return encoding.GetString(bytes.AsSpan(skip));
        }

        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
        {
            return Encoding.UTF8.GetString(bytes.AsSpan(Encoding.UTF8.Preamble.Length));
        }
        if (bytes.AsSpan().StartsWith(Encoding.Unicode.Preamble))
        {
            return Encoding.Unicode.GetString(bytes.AsSpan(Encoding.Unicode.Preamble.Length));
        }
        if (bytes.AsSpan().StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            return Encoding.BigEndianUnicode.GetString(
                bytes.AsSpan(Encoding.BigEndianUnicode.Preamble.Length));
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(54936).GetString(bytes);
        }
    }

    private static string NormalizeEscapedLineBreaks(string content)
    {
        return !content.Contains('\n') && content.Contains("\\n", StringComparison.Ordinal)
            ? content.Replace("\\r\\n", "\n", StringComparison.Ordinal)
                .Replace("\\n", "\n", StringComparison.Ordinal)
            : content;
    }

    private static string RemoveInlineTimestamps(string text) =>
        InlineTimestampRegex().Replace(text, string.Empty).Trim();

    [GeneratedRegex(
        @"\[(?:(?<hours>\d{1,2}):)?(?<minutes>\d{1,3}):(?<seconds>\d{1,2}(?:[\.,]\d{1,3})?)\]",
        RegexOptions.CultureInvariant)]
    private static partial Regex TimestampRegex();

    [GeneratedRegex(
        @"^\[offset:(?<milliseconds>[+-]?\d+)\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OffsetRegex();

    [GeneratedRegex(
        @"^\[(?:ar|ti|al|by|length|re|ve):.*\]$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MetadataTagRegex();

    [GeneratedRegex(
        @"<(?:(?<hours>\d{1,2}):)?(?<minutes>\d{1,3}):(?<seconds>\d{1,2}(?:[\.,]\d{1,3})?)>",
        RegexOptions.CultureInvariant)]
    private static partial Regex InlineTimestampRegex();
}

using System.Globalization;
using System.Text;

namespace Koukei.Audio;

internal enum LyricExportFormat { Original, Calibrated, Text }

/// <summary>A snapshot of the loaded song, independent of subsequent seeks and queue changes.</summary>
internal sealed record LyricExport(
    AudioLyricsDocument Document, LyricExportFormat Format, string AudioPath,
    CueTrack? Cue = null, string? SidecarPath = null, string? LinkedPath = null,
    int OffsetMilliseconds = 0, double Rate = 1)
{
    internal string Extension => Format == LyricExportFormat.Text ? ".txt" : ".lrc";

    internal string SuggestedName(string suffix)
    {
        var track = Cue is null ? "" : FormattableString.Invariant($" - {Cue.Number:00}");
        return $"{Path.GetFileNameWithoutExtension(AudioPath)}{track} - {suffix}{Extension}";
    }

    internal static string CopyText(AudioLyricLine line, bool includeTranslation) =>
        includeTranslation ? line.Text : line.Original;

    internal string Render()
    {
        var timed = Format != LyricExportFormat.Text;
        if (Document.Lines.Count == 0 || timed && !Document.IsSynchronized)
            throw new InvalidOperationException("The requested lyric format is unavailable.");

        var output = new StringBuilder();
        foreach (var line in Document.Lines)
        {
            var stamp = timed ? $"[{Stamp(line.Timestamp!.Value)}]" : "";
            output.Append(stamp);
            var original = line.Original;
            var cursor = 0;
            string? previousWord = null;
            if (timed)
            {
                // The parser indexes the original UTF-16 string. Preserve the spaces
                // and punctuation between ranges, including an untimed prefix.
                foreach (var word in line.Words)
                {
                    var wordTime = Stamp(word.Timestamp);
                    // Leading words may coincide at zero after a negative correction.
                    if (wordTime == previousWord) continue;
                    output.Append(original, cursor, word.Start - cursor)
                        .Append('<').Append(wordTime).Append('>');
                    cursor = word.Start;
                    previousWord = wordTime;
                }
            }
            output.Append(original, cursor, original.Length - cursor);
            if (timed && line.WordsEnd is { } end)
            {
                var endTime = Stamp(end);
                if (endTime != previousWord) output.Append('<').Append(endTime).Append('>');
            }
            output.AppendLine();
            AppendAdditional(line.Translation, stamp);
            if (line.Romanization.Length != 0)
                AppendAdditional(line.Romanization, timed ? stamp + "[romaji]" : "");
        }
        return output.ToString();

        void AppendAdditional(string text, string stamp)
        {
            if (text.Length == 0) return;
            foreach (var part in text.AsSpan().EnumerateLines())
                if (!part.IsEmpty) output.Append(stamp).Append(part).AppendLine();
        }
    }

    private string Stamp(TimeSpan timestamp)
    {
        var seconds = Format == LyricExportFormat.Calibrated
            ? AudioLyricsTimeline.SeekPosition(timestamp, OffsetMilliseconds, Rate)
            : timestamp.TotalSeconds;
        var ms = (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);
        if (ms >= 1000 * 60000)
            return string.Create(CultureInfo.InvariantCulture,
                $"{ms / 3600000:00}:{ms / 60000 % 60:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
        return string.Create(CultureInfo.InvariantCulture, $"{ms / 60000:00}:{ms / 1000 % 60:00}.{ms % 1000:000}");
    }

    internal bool CanSaveTo(string destination)
    {
        var target = Path.GetFullPath(destination);
        bool Same(string? path) => !string.IsNullOrWhiteSpace(path) &&
            string.Equals(Path.GetFullPath(path), target, StringComparison.OrdinalIgnoreCase);
        bool Related(string? path) => !string.IsNullOrWhiteSpace(path) &&
            (Same(path) || Same(Path.ChangeExtension(path, ".zh.lrc")) ||
             Same(Path.ChangeExtension(path, ".romaji.lrc")) || Same(Path.ChangeExtension(path, ".roma.lrc")));

        if (!Extension.Equals(Path.GetExtension(target), StringComparison.OrdinalIgnoreCase) ||
            Same(AudioPath) || Same(Cue?.Sheet) || Related(SidecarPath) || Related(LinkedPath)) return false;
        // Embedded lyrics can be exported as a new sidecar. Existing alternate
        // sources, including a whole disc shared with other tracks, stay untouched.
        if (!File.Exists(target)) return true;
        if (Related(Path.ChangeExtension(AudioPath, ".lrc"))) return false;
        if (Cue is null || Format == LyricExportFormat.Text) return true;
        // Also protect a different cut's numbered lyrics on the same disc.
        var stem = Path.ChangeExtension(target, null);
        if (Path.GetExtension(stem).ToLowerInvariant() is ".zh" or ".romaji" or ".roma")
            stem = Path.ChangeExtension(stem, null);
        var number = Path.GetExtension(stem).TrimStart('.');
        if (number.Length < 2 || !int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out _)) return true;
        var suffix = $".{number}.lrc";
        return !Related(Path.ChangeExtension(AudioPath, suffix)) && !Related(Path.ChangeExtension(Cue.Sheet, suffix));
    }

    internal bool Save(string destination)
    {
        if (!CanSaveTo(destination)) return false;
        var temporary = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(destination))!, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temporary, Render(), new UTF8Encoding(false));
            File.Move(temporary, destination, overwrite: true);
            return true;
        }
        finally { File.Delete(temporary); }
    }
}

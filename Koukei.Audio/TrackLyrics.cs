using System.Text;

namespace Koukei.Audio;

internal static class TrackLyrics
{
    internal static async Task<(AudioLyricsDocument Document, string? Path)> LoadAsync(
        string audioPath, CueTrack? cue, string? embedded, string? linked, AudioLyricsSource source,
        string? selectedPath, AudioLyricsEncoding encoding, CancellationToken token = default,
        Func<string, CancellationToken, Task<AudioLyricsEncoding>>? encodingForFile = null)
    {
        token.ThrowIfCancellationRequested();
        var albumPath = Path.ChangeExtension(audioPath, ".lrc");
        if (source == AudioLyricsSource.Sidecar)
        {
            var path = selectedPath ?? albumPath;
            var document = await SidecarAsync(path).ConfigureAwait(false);
            if (document.Lines.Count == 0) throw new InvalidDataException("No lyrics for this track.");
            return (document, path);
        }

        if (source == AudioLyricsSource.None)
        {
            var candidates = new[]
            {
                linked,
                cue == null ? null : Path.ChangeExtension(audioPath, $".{cue.Number:00}.lrc"),
                cue == null ? null : Path.ChangeExtension(cue.Sheet, $".{cue.Number:00}.lrc"),
                albumPath
            };
            foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                if (!File.Exists(path)) continue;
                try
                {
                    var document = await SidecarAsync(path).ConfigureAwait(false);
                    if (document.Lines.Count != 0) return (document, path);
                }
                catch (Exception ex) when (Unreadable(ex))
                {
                    // An unavailable automatic candidate should not hide a usable source.
                }
            }
        }

        var lyrics = AudioLyricsLoader.Parse(embedded);
        lyrics = await WithCompanionsAsync(lyrics, albumPath).ConfigureAwait(false);
        return (Slice(lyrics, cue), null);

        async Task<AudioLyricsDocument> ReadAsync(string path, AudioLyricsEncoding fallback)
        {
            var codec = encodingForFile == null ? fallback : await encodingForFile(path, token).ConfigureAwait(false);
            return await AudioLyricsLoader.LoadSelectedAsync(path, codec, token).ConfigureAwait(false);
        }

        async Task<AudioLyricsDocument> SidecarAsync(string path)
        {
            var document = await ReadAsync(path, encoding).ConfigureAwait(false);
            document = await WithCompanionsAsync(document, path).ConfigureAwait(false);
            // Only a physical file's own sidecar uses its clock. Numbered and manually
            // associated lyrics already use the local clock of the selected song.
            return ForTrack(document, audioPath, path, cue);
        }

        async Task<AudioLyricsDocument> WithCompanionsAsync(AudioLyricsDocument original, string path)
        {
            if (!original.IsSynchronized) return original;
            var translated = await MergeAsync(original, Path.ChangeExtension(path, ".zh.lrc"), false).ConfigureAwait(false);
            var romanized = await MergeAsync(translated, Path.ChangeExtension(path, ".romaji.lrc"), true).ConfigureAwait(false);
            return ReferenceEquals(romanized, translated)
                ? await MergeAsync(translated, Path.ChangeExtension(path, ".roma.lrc"), true).ConfigureAwait(false)
                : romanized;
        }

        async Task<AudioLyricsDocument> MergeAsync(AudioLyricsDocument original, string companion, bool romanization)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(companion)) return original;
            try
            {
                // Match before slicing so a companion a few milliseconds early is retained.
                var document = await ReadAsync(companion, AudioLyricsEncoding.Auto).ConfigureAwait(false);
                return AudioLyricsLoader.MergeCompanion(original, document, romanization);
            }
            catch (Exception ex) when (Unreadable(ex))
            {
                return original;
            }
        }
    }

    private static bool Unreadable(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException;

    // A preview must show this track, even when the source is an entire disc.
    internal static AudioLyricsDocument ForTrack(AudioLyricsDocument document, string audioPath, string path, CueTrack? cue)
    {
        if (cue is null) return document;
        var audio = Path.GetFullPath(audioPath);
        var file = Path.GetFullPath(path);
        return file.Equals(Path.ChangeExtension(audio, ".lrc"), StringComparison.OrdinalIgnoreCase) ||
               file.Equals(Path.ChangeExtension(audio, ".zh.lrc"), StringComparison.OrdinalIgnoreCase) ||
               file.Equals(Path.ChangeExtension(audio, ".romaji.lrc"), StringComparison.OrdinalIgnoreCase) ||
               file.Equals(Path.ChangeExtension(audio, ".roma.lrc"), StringComparison.OrdinalIgnoreCase)
            ? Slice(document, cue) : document;
    }

    private static AudioLyricsDocument Slice(AudioLyricsDocument document, CueTrack? cue)
    {
        if (cue == null || !document.IsSynchronized || cue is { Start: 0, End: null }) return document;
        static TimeSpan At(int frame) => TimeSpan.FromTicks(((long)frame * TimeSpan.TicksPerSecond + 37) / 75);
        var start = At(cue.Start);
        var end = cue.End is { } next ? At(next) : TimeSpan.MaxValue;
        var lines = document.Lines
            .Where(line => line.Timestamp >= start && line.Timestamp < end)
            .Select(line => line.Shift(-start))
            .ToArray();
        return lines.Length == 0 ? AudioLyricsDocument.Empty : document with { Lines = lines };
    }
}

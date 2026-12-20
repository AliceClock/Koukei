namespace Koukei.Video;

public static class VideoSubtitleSidecar
{
    private static readonly string[] Extensions =
        [".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup"];

    public static IReadOnlyList<string> SupportedExtensions => Extensions;

    public static string? FindMatch(string mediaFilePath)
        => FindMatches(mediaFilePath).FirstOrDefault();

    /// <summary>Returns every subtitle sidecar belonging to a local video file.</summary>
    public static IReadOnlyList<string> FindMatches(string mediaFilePath) => FindMatches(mediaFilePath, false);

    internal static IReadOnlyList<string> FindMatches(string mediaFilePath, bool includeFolders)
    {
        var adjacent = InDirectory(mediaFilePath, null);
        if (!includeFolders) return adjacent;
        return adjacent.Concat(InDirectory(mediaFilePath, "Subs")).Concat(InDirectory(mediaFilePath, "Subtitles"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<string> InDirectory(string mediaFilePath, string? folder)
    {
        if (string.IsNullOrWhiteSpace(mediaFilePath))
        {
            return [];
        }

        try
        {
            var directoryPath = Path.GetDirectoryName(mediaFilePath);
            var mediaName = Path.GetFileNameWithoutExtension(mediaFilePath);
            if (string.IsNullOrWhiteSpace(directoryPath) ||
                string.IsNullOrWhiteSpace(mediaName) ||
                !Directory.Exists(directoryPath))
            {
                return [];
            }

            if (folder != null)
            {
                directoryPath = Path.Combine(directoryPath, folder);
                if (!Directory.Exists(directoryPath)) return [];
            }
            var languagePrefix = $"{mediaName}.";
            return Directory
                .EnumerateFiles(directoryPath, "*", SearchOption.TopDirectoryOnly)
                .Where(path => Extensions.Contains(
                    Path.GetExtension(path),
                    StringComparer.OrdinalIgnoreCase))
                .Where(path => string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    mediaName,
                    StringComparison.OrdinalIgnoreCase) ||
                    Path.GetFileNameWithoutExtension(path).StartsWith(
                        languagePrefix,
                        StringComparison.OrdinalIgnoreCase))
                // Existing playback expects an exact sibling such as
                // movie.srt before language-qualified variants.  Import uses
                // every match, but retains this deterministic priority for
                // the legacy single-subtitle caller.
                .OrderBy(path => !string.Equals(
                    Path.GetFileNameWithoutExtension(path),
                    mediaName,
                    StringComparison.OrdinalIgnoreCase))
                .ThenBy(path => Array.FindIndex(
                    Extensions,
                    extension => string.Equals(
                        extension,
                        Path.GetExtension(path),
                        StringComparison.OrdinalIgnoreCase)))
                .ThenBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(Path.GetFullPath)
                .ToArray();
        }
        catch (Exception ex) when (ex is
            ArgumentException or
            IOException or
            NotSupportedException or
            UnauthorizedAccessException)
        {
            return [];
        }
    }
}

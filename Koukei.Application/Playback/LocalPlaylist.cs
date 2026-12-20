using System.Globalization;
using System.Text;

namespace Koukei.Application.Playback;

internal static class LocalPlaylist
{
    internal static readonly string[] Extensions = [".m3u8", ".m3u"];
    internal static bool Supports(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    // Only expand local media once. Do not follow network paths, HLS segments or nested lists.
    internal static string[] Read(string path, Func<string, bool> supported, out int skipped, Dictionary<int, int>? cueNumbers = null)
    {
        skipped = 0;
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var bytes = File.ReadAllBytes(path);
        string text;
        try { text = new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException) when (Path.GetExtension(path).Equals(".m3u", StringComparison.OrdinalIgnoreCase))
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            text = Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.ANSICodePage).GetString(bytes);
        }

        var files = new List<string>();
        int? track = null;
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            var value = line.Trim();
            if (value.StartsWith("#EXT-X-", StringComparison.OrdinalIgnoreCase))
            {
                skipped++;
                return [];
            }
            if (value.StartsWith("#KOUKEI-TRACK:", StringComparison.Ordinal) && int.TryParse(value[14..], out var number)) track = number;
            if (value.Length == 0 || value.StartsWith('#')) continue;
            var pending = track;
            track = null;
            value = value.Trim('"').Replace('/', '\\');
            if (value.StartsWith(@"\\", StringComparison.Ordinal) || value.Contains("://") ||
                value.IndexOf(':', Math.Min(2, value.Length)) >= 0 ||
                (value.Contains(':') && !Path.IsPathFullyQualified(value)) || value.IndexOfAny(['*', '?', '<', '>', '|', '"', '\0']) >= 0)
            {
                skipped++;
                continue;
            }
            try
            {
                var file = Path.GetFullPath(value, folder);
                if (!Supports(file) && supported(file))
                {
                    if (cueNumbers != null && pending is { } n) cueNumbers[files.Count] = n;
                    files.Add(file);
                }
                else skipped++;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                skipped++;
            }
        }
        return files.ToArray();
    }

    internal static void Write(string path, IEnumerable<string> files, IReadOnlyDictionary<int, int>? cueNumbers = null)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var buffer = new StringBuilder("#EXTM3U\r\n");
        int index = 0;
        foreach (var file in files)
        {
            if (cueNumbers != null && cueNumbers.TryGetValue(index, out var n)) buffer.AppendLine($"#KOUKEI-TRACK:{n}");
            index++;
            var entry = Path.GetRelativePath(folder, file);
            if (entry.StartsWith('#')) buffer.Append(@".\");
            buffer.AppendLine(entry);
        }
        var temp = Path.Combine(folder, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(temp, buffer.ToString(), new UTF8Encoding(false));
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static bool Matches(PlaybackQueueItem item, string query) =>
        item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
        item.FilePath.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Artist?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true ||
        item.Album?.Contains(query, StringComparison.CurrentCultureIgnoreCase) == true;
}

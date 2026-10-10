namespace Koukei.Data;

public static class PathNormalizer
{
    /// <summary>Returns a lexical file location below a filesystem root, without requiring the file to be online.</summary>
    public static bool TryGetRelativeFilePath(string rootPath, string filePath, out string relativePath)
    {
        relativePath = string.Empty;
        if (string.IsNullOrWhiteSpace(rootPath) || string.IsNullOrWhiteSpace(filePath) ||
            !Path.IsPathFullyQualified(rootPath) || !Path.IsPathFullyQualified(filePath)) return false;
        try
        {
            var relative = Path.GetRelativePath(Path.GetFullPath(rootPath), Path.GetFullPath(filePath));
            if (relative == "." || Path.IsPathRooted(relative) ||
                relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(part => part == "..")) return false;
            relativePath = relative;
            return true;
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        { return false; }
    }

    public static string? NormalizeNullable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        return Normalize(path);
    }

    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        var normalized = path.Trim();

        if (Uri.TryCreate(normalized, UriKind.Absolute, out var uri) && !uri.IsFile)
        {
            return uri.AbsoluteUri.TrimEnd('/').ToUpperInvariant();
        }

        try
        {
            normalized = Path.GetFullPath(normalized);
        }
        catch (ArgumentException)
        {
            normalized = normalized.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        }
        catch (NotSupportedException)
        {
            normalized = normalized.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
        }

        normalized = Path.TrimEndingDirectorySeparator(normalized);
        return OperatingSystem.IsWindows()
            ? normalized.ToUpperInvariant()
            : normalized;
    }
}

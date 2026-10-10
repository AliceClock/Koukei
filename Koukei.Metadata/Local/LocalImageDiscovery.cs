using Koukei.Metadata.Models;

namespace Koukei.Metadata.Local;

public sealed record LocalImageDiscoveryOptions(
    long MaximumFileBytes = 30 * 1024 * 1024,
    int MaximumImages = 40,
    IReadOnlyList<string>? Extensions = null)
{
    public IReadOnlyList<string> EffectiveExtensions => Extensions ?? [".jpg", ".jpeg", ".png", ".webp"];
}

public sealed class LocalImageDiscovery
{
    private readonly LocalImageDiscoveryOptions _options;

    public LocalImageDiscovery(LocalImageDiscoveryOptions? options = null)
    {
        _options = options ?? new LocalImageDiscoveryOptions();
        if (_options.MaximumFileBytes <= 0 || _options.MaximumImages <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    public ValueTask<IReadOnlyList<MetadataImageCandidate>> DiscoverAsync(
        MetadataLookup lookup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(lookup.Path))
        {
            return ValueTask.FromResult<IReadOnlyList<MetadataImageCandidate>>([]);
        }

        var fullPath = Path.GetFullPath(lookup.Path);
        var isDirectory = Directory.Exists(fullPath) || Path.GetExtension(fullPath).Length == 0;
        var directory = isDirectory ? fullPath : Path.GetDirectoryName(fullPath);
        if (directory is null || !Directory.Exists(directory))
        {
            return ValueTask.FromResult<IReadOnlyList<MetadataImageCandidate>>([]);
        }

        var stem = isDirectory ? Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar)) : Path.GetFileNameWithoutExtension(fullPath);
        var patterns = Patterns(stem);
        var extensions = _options.EffectiveExtensions
            .Select(extension => extension.StartsWith('.') ? extension : $".{extension}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<MetadataImageCandidate>();
        foreach (var filePath in Directory.EnumerateFiles(directory, "*", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!extensions.Contains(Path.GetExtension(filePath)))
            {
                continue;
            }

            var info = new FileInfo(filePath);
            if (info.Length <= 0 || info.Length > _options.MaximumFileBytes)
            {
                continue;
            }

            var fileStem = Path.GetFileNameWithoutExtension(filePath);
            var match = patterns.FirstOrDefault(pattern => pattern.Names.Contains(fileStem, StringComparer.OrdinalIgnoreCase));
            if (match is null)
            {
                continue;
            }

            var normalizedPath = Path.GetFullPath(filePath);
            if (!string.Equals(Path.GetDirectoryName(normalizedPath), directory, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            candidates.Add(new MetadataImageCandidate(
                match.Type,
                new Uri(normalizedPath),
                "local-image",
                FileSize: info.Length,
                IsLocal: true));
            if (candidates.Count >= _options.MaximumImages)
            {
                break;
            }
        }

        return ValueTask.FromResult<IReadOnlyList<MetadataImageCandidate>>(candidates
            .OrderBy(candidate => candidate.Type)
            .ThenBy(candidate => ExtensionRank(candidate.Uri.LocalPath))
            .ThenBy(candidate => candidate.Uri.LocalPath, StringComparer.OrdinalIgnoreCase)
            .ToArray());
    }

    private static IReadOnlyList<ImagePattern> Patterns(string? mediaStem)
    {
        var stem = string.IsNullOrWhiteSpace(mediaStem) ? "__no_media_stem__" : mediaStem;
        return
        [
            new ImagePattern(MetadataImageType.Primary, [stem, $"{stem}-poster", "poster", "folder", "cover", "default"]),
            new ImagePattern(MetadataImageType.Backdrop, [$"{stem}-fanart", $"{stem}-backdrop", "fanart", "backdrop", "background"]),
            new ImagePattern(MetadataImageType.Thumb, [$"{stem}-thumb", "thumb", "landscape"]),
            new ImagePattern(MetadataImageType.Logo, [$"{stem}-logo", "logo", "clearlogo"]),
            new ImagePattern(MetadataImageType.Banner, [$"{stem}-banner", "banner"])
        ];
    }

    private static int ExtensionRank(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" => 0,
        ".jpeg" => 1,
        ".png" => 2,
        ".webp" => 3,
        _ => 10
    };

    private sealed record ImagePattern(MetadataImageType Type, IReadOnlyList<string> Names);
}

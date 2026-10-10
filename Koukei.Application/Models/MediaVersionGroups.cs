namespace Koukei.Application.Models;

/// <summary>Groups version parts by identity; labels never identify a version.</summary>
public static class MediaVersionGroups
{
    public static IReadOnlyList<MediaFileSummary> DefaultFiles(IEnumerable<MediaFileSummary> files, Guid? preferredFileId)
    {
        var groups = FromFiles(files);
        return groups.FirstOrDefault(group => group.Any(file => file.Id == preferredFileId))
            ?? groups.FirstOrDefault(group => group.Any(file => file.IsPreferred))
            ?? groups.FirstOrDefault() ?? Array.Empty<MediaFileSummary>();
    }

    public static IReadOnlyList<IReadOnlyList<MediaFileSummary>> FromFiles(IEnumerable<MediaFileSummary> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        return files.GroupBy(file => (file.VersionId, StandaloneFileId: file.VersionId is null ? file.Id : Guid.Empty))
            .Select(group => (IReadOnlyList<MediaFileSummary>)group
                .OrderBy(file => file.PartIndex ?? int.MaxValue)
                .ThenBy(file => file.VersionPartId ?? file.Id)
                .ToArray())
            .ToArray();
    }
}

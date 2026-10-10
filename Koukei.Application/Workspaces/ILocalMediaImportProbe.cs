using Koukei.Application.Models;
using Koukei.Metadata.Local;
namespace Koukei.Application.Workspaces;
public interface ILocalMediaImportProbe { Task<LocalMediaImportProbeResult> ProbeAsync(string path, CancellationToken cancellationToken = default); }
public sealed class LocalMediaImportProbeResult
{
    public ImportLocalMetadata LocalMetadata { get; init; } = new();
    public MediaLibraryItemKind DetectedKind { get; init; }

    public string SuggestedTitle { get; init; } = string.Empty;

    public string? SuggestedArtist { get; init; }

    public string? SuggestedAlbum { get; init; }

    public required MediaFileProbeResult File { get; init; }
}

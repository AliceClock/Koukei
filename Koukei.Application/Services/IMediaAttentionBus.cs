using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IMediaAttentionBus
{
    Task<MediaAttentionSummary> GetSummaryAsync(
        MediaAttentionQuery? query = null,
        CancellationToken cancellationToken = default);

    Task<PagedResult<MediaAttentionItem>> SearchAsync(
        MediaAttentionQuery query,
        CancellationToken cancellationToken = default);

    Task RetryProbeAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default);

    Task ExcludeFilesAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default);

    /// <summary>Undoes an exclusion: files on disk become available again, others are marked missing.</summary>
    Task RestoreFilesAsync(
        IReadOnlyCollection<Guid> mediaFileIds,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();
}

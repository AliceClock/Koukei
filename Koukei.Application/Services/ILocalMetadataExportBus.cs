namespace Koukei.Application.Services;

public sealed record LocalMetadataExportResult(int ExportedCount, IReadOnlyList<string> Warnings);

/// <summary>Retries up to 60 committed local NFO export requests; no network access.</summary>
public interface ILocalMetadataExportBus
{
    Task<LocalMetadataExportResult> FlushAsync(CancellationToken cancellationToken = default);
}

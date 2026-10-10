using Koukei.Data.Dtos;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;

namespace Koukei.Application.Services;

internal sealed class ProbeArtworkPreparation(Koukei.Data.KoukeiDbContext context, ArtworkAssetStore assets, IMetadataImageStore? images = null)
{
    public Task<ArtworkPreparationScope> PrepareAsync(MediaProbeRequest request, CancellationToken token) => PrepareAsync([request], token);

    public async Task<ArtworkPreparationScope> PrepareAsync(IEnumerable<MediaProbeRequest> requests, CancellationToken token)
    {
        var batch = requests.ToArray();
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing probe images.");
        if (assets.HasTransaction && batch.Any(request => request.ArtworkFiles.Any(image => !image.IsDerived)))
            throw new InvalidOperationException("Prepare probe images before opening the write transaction.");
        ProbeDerivedArtworkPreparation.Prepare(context, batch, token);
        var scope = new ArtworkPreparationScope();
        try
        {
            foreach (var request in batch)
            foreach (var image in request.ArtworkFiles.Where(image => !image.IsDerived))
            {
                token.ThrowIfCancellationRequested();
                ArgumentException.ThrowIfNullOrWhiteSpace(image.Path);
                var stored = await (images ?? throw new InvalidOperationException("The persistent image store is unavailable."))
                    .StoreAsync(new MetadataImageCandidate(MetadataImageType.Primary,
                        new Uri(Path.GetFullPath(image.Path)), "local", IsLocal: true), token);
                image.PreparedAsset = scope.Add(await assets.PrepareAsync(stored.Path, stored.ContentType, stored.Width, stored.Height, token));
            }
            return scope;
        }
        catch { scope.Dispose(); throw; }
    }
}

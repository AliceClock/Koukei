using Koukei.Data.Dtos;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

/// <summary>Derived cache observations are values, not formal assets or business identities.</summary>
internal static class ProbeDerivedArtworkPreparation
{
    internal static void Prepare(KoukeiDbContext context, IEnumerable<MediaProbeRequest> requests, CancellationToken token)
    {
        var pending = requests.SelectMany(x => x.ArtworkFiles)
            .Where(x => x.IsDerived && x.PreparedDerivedObservation is null).ToArray();
        if (pending.Length == 0) return;
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before preparing derived images.");
        if (context.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Prepare derived image file facts before opening the write transaction.");
        foreach (var image in pending)
        {
            token.ThrowIfCancellationRequested();
            if (image.ImageType != LinkedImageType.Thumb || image.ImageIndex < 0)
                throw new ArgumentException("Derived probe images must be thumbnails with non-negative indexes.");
            image.PreparedDerivedObservation = ArtworkFileObservation.Capture(image.Path);
        }
    }
    internal static async Task ResolveImagesAsync(KoukeiDbContext context, Koukei.Data.Entities.MediaItem item, CancellationToken token)
    {
        foreach (var image in item.Images)
        {
            var observed = image.MediaFile ?? throw new InvalidOperationException("A derived image requires frozen file facts.");
            image.MediaFile = await ArtworkMediaFileInventory.ResolvePreparedAsync(context, ArtworkFileObservation.FromFile(observed), token);
            image.MediaFileId = image.MediaFile.Id;
        }
    }
}

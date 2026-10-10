using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Services;

namespace Koukei.Core.Tests;

// Synthetic fixture facts only. Production callers must retain their original confirmation.
internal static class ProbeFixtureExtensions
{
    internal static async Task<PreparedProbeWrite> PrepareProbeFixtureAsync(this MediaFileService files,
        Guid fileId, MediaProbeRequest request, CancellationToken token = default)
    {
        var original = await files.ReadProbeConfirmationAsync(
            new(fileId, request.MediaItemId, request.ExistingAlbumId, request.NewAlbumDraftId), token);
        // Formal image leases belong to the fixture's surrounding using scopes.
        return await files.PrepareConfirmedProbeAsync(original, request, new BorrowedFixtureResources(), token);
    }

    internal static async Task<MediaItem> CompleteProbeFixtureAsync(this MediaFileService files,
        Guid fileId, MediaProbeRequest request, CancellationToken token = default)
    {
        using var prepared = await files.PrepareProbeFixtureAsync(fileId, request, token);
        return await files.CompletePreparedProbeAsync(prepared, token);
    }

    internal static async Task<MediaFile> RegisterFileFixtureAsync(this MediaFileService files,
        Guid itemId, string path, long revision, MediaFileAttachOptions options, CancellationToken token = default)
    {
        var original = await files.ReadFileRegistrationConfirmationAsync(itemId, path, revision, options, token);
        using var prepared = await files.PrepareFileRegistrationAsync(original, token);
        return (await files.CompleteFileRegistrationAsync(prepared, token)).File;
    }

    private sealed class BorrowedFixtureResources : IDisposable
    {
        public void Dispose() { }
    }
}

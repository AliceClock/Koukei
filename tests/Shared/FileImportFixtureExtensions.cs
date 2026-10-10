using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Tests.Shared;

/// <summary>Fixture creation from synthetic, already known facts; never used by production probing.</summary>
internal static class FileImportFixtureExtensions
{
    internal static async Task<MediaLibraryItem> ImportFileFixtureAsync(this IMediaFileBus files,
        MediaImportRequest request, bool rejectDuplicatePath = true, CancellationToken cancellationToken = default)
    {
        var original = await files.ReadFileImportConfirmationAsync(request.File.Path,
            existingAlbumId: request.ExistingAlbumId, newAlbumDraftId: request.NewAlbumDraftId, cancellationToken: cancellationToken);
        return await files.ImportFileAsync(original, request, rejectDuplicatePath, cancellationToken);
    }
    internal static async Task<IReadOnlyList<ConfirmedFileImport>> ConfirmFixtureAsync(IMediaFileBus files,
        IReadOnlyList<MediaImportRequest> requests, CancellationToken token)
    {
        var result = new List<ConfirmedFileImport>();
        foreach (var request in requests)
            result.Add(new() { Original = await files.ReadFileImportConfirmationAsync(request.File.Path,
                existingAlbumId: request.ExistingAlbumId, newAlbumDraftId: request.NewAlbumDraftId, cancellationToken: token),
                Request = request, DuplicatePolicy = FileImportDuplicatePolicy.Skip });
        return result;
    }
    internal static async Task<MediaLibraryImportResult> ImportFilesFixtureAsync(this IMediaFileBus files,
        IReadOnlyList<MediaImportRequest> requests, CancellationToken cancellationToken = default) =>
        await files.ImportFilesAsync(await ConfirmFixtureAsync(files, requests, cancellationToken), cancellationToken);

    internal static async Task<MediaLibraryImportResult> ImportFilesFixtureAsync(this IMediaLifecycleBus lifecycle,
        IMediaFileBus files, IReadOnlyList<MediaImportRequest> requests, CancellationToken cancellationToken = default) =>
        await lifecycle.ImportFilesAsync(await ConfirmFixtureAsync(files, requests, cancellationToken), cancellationToken);
}

using Koukei.Application.Models;
using Koukei.Application.Services;

namespace Koukei.Tests.Shared;

// Synthetic fixture setup only; production retains the original user/request version.
internal static class FileRegistrationFixtureExtensions
{
    internal static async Task<MediaFileSummary> RegisterFileFixtureAsync(this IMediaFileBus bus,
        IMediaLibraryBus library, Guid itemId, string path, MediaFileRole role, Guid? parentFileId = null,
        CancellationToken cancellationToken = default)
    {
        var detail = await library.GetDetailAsync(itemId, cancellationToken)
            ?? throw new InvalidOperationException("Fixture media is missing.");
        var original = await bus.ReadFileRegistrationConfirmationAsync(itemId, detail.Revision, path, role, parentFileId, cancellationToken);
        return await bus.RegisterFileAsync(original, cancellationToken);
    }
}

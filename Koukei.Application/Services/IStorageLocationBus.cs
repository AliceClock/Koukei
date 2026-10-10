using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface IStorageLocationBus
{
    Task<StorageLocationPage> GetAsync(StorageLocationCursor? cursor = null, CancellationToken cancellationToken = default);
    Task<StorageLocation> RegisterAsync(string path, CancellationToken cancellationToken = default);
    Task<StorageRelocationConfirmation> ConfirmRelocationAsync(StorageRelocationSource original, string path, CancellationToken cancellationToken = default);
    Task<StorageLocation> RelocateAsync(StorageRelocationConfirmation original, CancellationToken cancellationToken = default);
}

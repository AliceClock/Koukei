using Koukei.Application.Models;
namespace Koukei.Application.Workspaces;
public interface IApplicationText { string GetString(string key); string CategoryName(MediaLibraryCategory category, MediaLibraryItemKind family); Task<string?> CreateVideoThumbnailAsync(string path, CancellationToken cancellationToken); }

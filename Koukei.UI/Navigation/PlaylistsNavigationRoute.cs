using Koukei.Application.Models;

namespace Koukei.UI.Navigation;

/// <summary>
/// The playlists tab of the 视频 or 音频 page. Playlists are listed under the family most
/// of their items belong to (<see cref="PlaylistSummary.BelongsTo"/>).
/// </summary>
public sealed record PlaylistsNavigationRoute(MediaLibraryItemKind Family);

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Koukei.Application.Models;

namespace Koukei.Application.Workspaces;

/// <summary>
/// Collects the media and owning collection records whose metadata may have
/// changed during a managed-library scan. Moves and unchanged files are
/// deliberately excluded by the scan coordinator before reaching this type.
/// </summary>
internal sealed class MetadataRefreshCandidateTracker
{
    private readonly ConcurrentDictionary<Guid, byte> _itemIds = [];

    public IReadOnlyList<Guid> ItemIds => _itemIds.Keys
        .Order()
        .ToArray();

    public void Track(MediaLibraryItem item)
    {
        ArgumentNullException.ThrowIfNull(item);

        _itemIds.TryAdd(item.Id, 0);
        if (item.CollectionId is { } collectionId)
        {
            _itemIds.TryAdd(collectionId, 0);
        }

        if (item.SeasonId is { } seasonId)
        {
            _itemIds.TryAdd(seasonId, 0);
        }
    }
}

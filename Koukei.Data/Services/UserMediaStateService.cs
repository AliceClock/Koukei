using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed class UserMediaStateService(KoukeiDbContext context)
{
    public Task<UserMediaState> SetFavoriteAsync(Guid itemId, bool isFavorite, CancellationToken cancellationToken = default) =>
        WriteAsync(() => SetFavoriteCoreAsync(itemId, isFavorite, cancellationToken), cancellationToken);

    public Task<UserMediaState> SetUserRatingAsync(Guid itemId, int? rating, CancellationToken cancellationToken = default) =>
        WriteAsync(() => SetUserRatingCoreAsync(itemId, rating, cancellationToken), cancellationToken);

    public Task<UserMediaVersionState> SetPartPlaybackPositionAsync(Guid itemId, Guid versionPartId,
        TimeSpan? position, CancellationToken cancellationToken = default) =>
        WriteAsync(() => SetPartPlaybackPositionCoreAsync(itemId, versionPartId, position, cancellationToken), cancellationToken);

    public Task<UserMediaState> RecordPlayedAsync(Guid itemId, DateTimeOffset? playedAt = null,
        CancellationToken cancellationToken = default) =>
        WriteAsync(() => RecordPlayedCoreAsync(itemId, playedAt, cancellationToken), cancellationToken);

    public Task<UserMediaVersionState> RecordPartPlayedAsync(Guid itemId, Guid versionPartId,
        TimeSpan? position = null, DateTimeOffset? playedAt = null, CancellationToken cancellationToken = default) =>
        WriteAsync(() => RecordPartPlayedCoreAsync(itemId, versionPartId, position, playedAt, cancellationToken), cancellationToken);

    public Task<bool> DeleteAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        WriteAsync(() => DeleteCoreAsync(itemId, cancellationToken), cancellationToken);

    private async Task<T> WriteAsync<T>(Func<Task<T>> write, CancellationToken token)
    {
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing user media state.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "user_state_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            var result = await write();
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
            return result;
        }
        catch
        {
            if (owned is not null) await transaction.RollbackAsync(CancellationToken.None);
            else
            {
                await transaction.RollbackToSavepointAsync(savepoint, CancellationToken.None);
                await transaction.ReleaseSavepointAsync(savepoint, CancellationToken.None);
            }
            throw;
        }
        finally { context.ChangeTracker.Clear(); }
    }

    public Task<UserMediaState?> GetAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        return context.UserMediaStates.AsNoTracking()
            .FirstOrDefaultAsync(state => state.ItemId == itemId, cancellationToken);
    }

    public async Task<IReadOnlyList<UserMediaState>> GetManyAsync(
        IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }

        var ids = itemIds.ToArray();
        return await context.UserMediaStates.AsNoTracking()
            .Where(state => ids.Contains(state.ItemId))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<UserMediaVersionState>> GetManyVersionStatesAsync(
        IReadOnlyCollection<Guid> versionIds,
        CancellationToken cancellationToken = default)
    {
        if (versionIds.Count == 0) return [];
        var ids = versionIds.ToArray();
        return await context.UserMediaVersionStates.AsNoTracking()
            .Where(state => ids.Contains(state.VersionId))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<UserMediaState>> GetRecentlyOpenedAsync(
        int take,
        CancellationToken cancellationToken = default)
    {
        var resultCount = Math.Clamp(take, 1, 50);
        return await context.UserMediaStates.AsNoTracking()
            .Where(state => state.LastOpenedAt != null)
            .OrderByDescending(state => state.LastOpenedAt)
            .ThenBy(state => state.ItemId)
            .Take(resultCount)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
    }

    private async Task<UserMediaState> SetFavoriteCoreAsync(
        Guid itemId,
        bool isFavorite,
        CancellationToken cancellationToken = default)
    {
        var state = await GetOrCreateAsync(itemId, cancellationToken);
        state.IsFavorite = isFavorite;
        await context.SaveChangesAsync(cancellationToken);
        return state;
    }

    private async Task<UserMediaState> SetUserRatingCoreAsync(
        Guid itemId,
        int? rating,
        CancellationToken cancellationToken = default)
    {
        if (rating is < 0 or > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), "User rating must be between 0 and 5.");
        }

        var state = await GetOrCreateAsync(itemId, cancellationToken);
        state.UserRating = rating is 0 ? null : rating;
        await context.SaveChangesAsync(cancellationToken);
        return state;
    }

    private async Task<UserMediaVersionState> SetPartPlaybackPositionCoreAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position,
        CancellationToken cancellationToken = default)
    {
        var part = await ResolvePartAsync(itemId, versionPartId, cancellationToken);
        var versionState = await GetOrCreateVersionAsync(part.VersionId, part.Id, cancellationToken);
        long? ticks = position is null ? null : Math.Max(0L, position.Value.Ticks);
        versionState.PartId = part.Id;
        versionState.PlaybackPositionTicks = ticks;
        versionState.LastOpenedAt = DateTimeOffset.UtcNow;
        versionState.DateModified = versionState.LastOpenedAt.Value;

        var aggregate = await GetOrCreateAsync(itemId, cancellationToken);

        aggregate.LastOpenedAt = versionState.LastOpenedAt;
        await context.SaveChangesAsync(cancellationToken);
        return versionState;
    }

    private async Task<UserMediaState> RecordPlayedCoreAsync(
        Guid itemId,
        DateTimeOffset? playedAt = null,
        CancellationToken cancellationToken = default)
    {
        var state = await GetOrCreateAsync(itemId, cancellationToken);
        state.PlayCount++;
        state.LastPlayedAt = playedAt ?? DateTimeOffset.UtcNow;
        state.LastOpenedAt = state.LastPlayedAt;

        await context.SaveChangesAsync(cancellationToken);
        return state;
    }

    private async Task<UserMediaVersionState> RecordPartPlayedCoreAsync(
        Guid itemId,
        Guid versionPartId,
        TimeSpan? position = null,
        DateTimeOffset? playedAt = null,
        CancellationToken cancellationToken = default)
    {
        var part = await ResolvePartAsync(itemId, versionPartId, cancellationToken);
        var timestamp = playedAt ?? DateTimeOffset.UtcNow;
        var versionState = await GetOrCreateVersionAsync(part.VersionId, part.Id, cancellationToken);
        versionState.PlayCount++;
        versionState.LastPlayedAt = timestamp;
        versionState.LastOpenedAt = timestamp;
        versionState.DateModified = timestamp;
        if (versionState.PartId != part.Id) versionState.PlaybackPositionTicks = null;
        versionState.PartId = part.Id;
        if (position is not null) versionState.PlaybackPositionTicks = Math.Max(0L, position.Value.Ticks);

        var aggregate = await GetOrCreateAsync(itemId, cancellationToken);
        aggregate.PlayCount++;
        aggregate.LastPlayedAt = timestamp;
        aggregate.LastOpenedAt = timestamp;

        await context.SaveChangesAsync(cancellationToken);
        return versionState;
    }

    private async Task<bool> DeleteCoreAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        var state = await context.UserMediaStates
            .FirstOrDefaultAsync(state => state.ItemId == itemId, cancellationToken);
        if (state is null)
        {
            return false;
        }

        context.UserMediaStates.Remove(state);
        await context.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<UserMediaState> GetOrCreateAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var state = await context.UserMediaStates
            .FirstOrDefaultAsync(state => state.ItemId == itemId, cancellationToken);
        if (state is not null)
        {
            return state;
        }

        var itemExists = await context.MediaItems.AnyAsync(item => item.Id == itemId, cancellationToken);
        if (!itemExists)
        {
            throw new InvalidOperationException($"Item '{itemId}' does not exist.");
        }

        state = new UserMediaState { ItemId = itemId };
        context.UserMediaStates.Add(state);
        return state;
    }

    private async Task<UserMediaVersionState> GetOrCreateVersionAsync(Guid versionId, Guid partId, CancellationToken token)
    {
        var state = await context.UserMediaVersionStates.SingleOrDefaultAsync(value => value.VersionId == versionId, token);
        if (state is not null) return state;
        state = new UserMediaVersionState { VersionId = versionId, PartId = partId };
        context.UserMediaVersionStates.Add(state);
        return state;
    }

    private async Task<VersionPart> ResolvePartAsync(Guid itemId, Guid versionPartId, CancellationToken token)
    {
        var parts = await context.VersionParts.AsNoTracking()
            .Where(part => part.Id == versionPartId && part.Version.ItemId == itemId).Take(2).ToListAsync(token);
        if (parts.Count != 1)
            throw new InvalidOperationException("Playback requires one unambiguous version part belonging to this media item.");
        return parts[0];
    }
}

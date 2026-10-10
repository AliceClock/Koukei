using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record AudioLyricsPreferenceValue(string? PreferredLyricsPath = null, int OffsetMilliseconds = 0);

/// <summary>File-specific user state, independent of media metadata revisions.</summary>
internal sealed class AudioLyricsPreferenceStore(KoukeiDbContext context)
{
    public async Task<AudioLyricsPreferenceValue> GetAsync(Guid fileId, CancellationToken token = default)
    {
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        await ValidateFileAsync(fileId, token);
        var state = await context.UserMediaFileStates.AsNoTracking().SingleOrDefaultAsync(x => x.MediaFileId == fileId, token);
        var result = new AudioLyricsPreferenceValue(state?.PreferredLyricsPath, state?.LyricsOffsetMilliseconds ?? 0);
        if (owned is not null) await owned.CommitAsync(token);
        return result;
    }

    public async Task SaveAsync(Guid fileId, AudioLyricsPreferenceValue value, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (value.OffsetMilliseconds is < -30000 or > 30000) throw new ArgumentOutOfRangeException(nameof(value));
        var path = string.IsNullOrWhiteSpace(value.PreferredLyricsPath) ? null : Path.GetFullPath(value.PreferredLyricsPath);
        if (context.HasPendingChanges) throw new InvalidOperationException("Save pending edits before changing lyrics preferences.");
        context.ChangeTracker.Clear();
        await using var owned = context.Database.CurrentTransaction is null ? await context.Database.BeginTransactionAsync(token) : null;
        var transaction = owned ?? context.Database.CurrentTransaction!;
        var savepoint = "lyrics_" + Guid.NewGuid().ToString("N");
        if (owned is null) await transaction.CreateSavepointAsync(savepoint, token);
        try
        {
            await ValidateFileAsync(fileId, token);
            var state = await context.UserMediaFileStates.SingleOrDefaultAsync(x => x.MediaFileId == fileId, token);
            if (state is null) context.UserMediaFileStates.Add(state = new UserMediaFileState { MediaFileId = fileId });
            state.PreferredLyricsPath = path;
            state.LyricsOffsetMilliseconds = value.OffsetMilliseconds;
            await context.SaveChangesAsync(token);
            if (owned is not null) await transaction.CommitAsync(token);
            else await transaction.ReleaseSavepointAsync(savepoint, token);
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

    private async Task ValidateFileAsync(Guid id, CancellationToken token)
    {
        if (!await context.VersionParts.AnyAsync(x => x.FileId == id && x.Version.Item is Entities.Audio.Audio, token))
            throw new InvalidOperationException("Lyrics preferences require a playable audio file.");
    }
}

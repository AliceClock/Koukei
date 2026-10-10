using Koukei.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Koukei.Data.Services;

internal sealed record ArtworkCleanupResult(int Removed, int Deferred, int Recovered, int OrphanFiles);

/// <summary>Bounded collection of registered, unreferenced assets; never traverses external media or cache roots.</summary>
internal sealed class ArtworkMaintenanceService(KoukeiDbContext context)
{
    internal static readonly TimeSpan GracePeriod = TimeSpan.FromDays(7);

    public async Task<ArtworkCleanupResult> CollectAsync(CancellationToken token = default)
    {
        if (context.Database.CurrentTransaction is not null || context.HasPendingChanges)
            throw new InvalidOperationException("Asset maintenance requires an independent unit of work.");
        var store = new ArtworkAssetStore(context);
        await using var lifecycle = await AssetLifecycleLease.AcquireAsync(Path.GetDirectoryName(store.Root)!, token);
        var quarantine = Path.Combine(store.Root, ".gc");
        EnsureUnlinked(store.Root, quarantine);
        var recovered = await RecoverAsync(store, quarantine, token);
        var cutoff = DateTimeOffset.UtcNow - GracePeriod;
        var candidates = await Eligible(cutoff).OrderBy(x => x.UnreferencedSince).ThenBy(x => x.Id)
            .Select(x => x.Id).Take(64).ToArrayAsync(token);
        var removed = 0; var deferred = 0;
        foreach (var id in candidates)
        {
            token.ThrowIfCancellationRequested();
            // SQLite's immediate write transaction excludes new reference commits until the final check and removal finish.
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            string? original = null; string? staged = null;
            try
            {
                var asset = await Eligible(cutoff).SingleOrDefaultAsync(x => x.Id == id, token);
                if (asset is null) { await transaction.RollbackAsync(token); continue; }
                original = store.ResolvePath(asset.RelativePath);
                EnsureUnlinked(store.Root, original);
                if (File.Exists(original))
                {
                    EnsureUnlinked(store.Root, quarantine);
                    Directory.CreateDirectory(quarantine);
                    staged = Path.Combine(quarantine, $"{id:N}.{Guid.NewGuid():N}.bin");
                    // A preparation read lease forbids this move on Windows until its save/preview has ended.
                    File.Move(original, staged);
                }
                var count = await Eligible(cutoff).Where(x => x.Id == id).ExecuteDeleteAsync(token);
                if (count != 1) throw new InvalidOperationException("Artwork reference state changed during collection.");
                await transaction.CommitAsync(token);
                removed++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Restore(original, staged); deferred++; continue;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Restore(original, staged); throw;
            }
            // Publication of a replacement at the original path cannot race this deletion: only the quarantined file is removed.
            if (staged is not null && !TryDelete(store.Root, staged)) deferred++;
        }
        var orphans = await CollectOrphansAsync(store, quarantine, cutoff, token);
        return new(removed, deferred + orphans.Deferred, recovered, orphans.Removed);
    }

    private async Task<(int Removed, int Deferred)> CollectOrphansAsync(
        ArtworkAssetStore store, string quarantine, DateTimeOffset cutoff, CancellationToken token)
    {
        var images = Path.Combine(store.Root, "Images");
        EnsureUnlinked(store.Root, images);
        if (!Directory.Exists(images)) return (0, 0);
        EnsureUnlinked(store.Root, quarantine);
        Directory.CreateDirectory(quarantine);
        var cursorPath = Path.Combine(quarantine, "orphan.cursor");
        EnsureUnlinked(store.Root, cursorPath);
        var cursor = File.Exists(cursorPath) && new FileInfo(cursorPath).Length <= 1024
            ? await File.ReadAllTextAsync(cursorPath, token) : string.Empty;
        var offset = int.TryParse(cursor, out var parsed) && parsed >= 0 ? parsed : 0;
        var removed = 0; var deferred = 0; var inspected = 0;
        foreach (var path in Directory.EnumerateFiles(images, "*", SearchOption.TopDirectoryOnly).Skip(offset).Take(64))
        {
            token.ThrowIfCancellationRequested();
            inspected++;
            // Only the image store's content-addressed publication names belong to orphan collection.
            var hash = Path.GetFileNameWithoutExtension(path);
            if (hash.Length != 64 || hash.Any(character => character is not (>= '0' and <= '9' or >= 'a' and <= 'f')) ||
                Path.GetExtension(path) is not (".jpg" or ".jpeg" or ".png" or ".webp" or ".avif")) continue;
            string? staged = null;
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            try
            {
                EnsureUnlinked(store.Root, path);
                var info = new FileInfo(path);
                if (!info.Exists || info.CreationTimeUtc > cutoff.UtcDateTime || info.LastWriteTimeUtc > cutoff.UtcDateTime)
                    continue;
                var relative = "Images/" + info.Name;
                if (await context.ArtworkAssets.AnyAsync(x => x.RelativePath == relative || x.ContentHash == hash, token)) continue;
                EnsureUnlinked(store.Root, quarantine);
                Directory.CreateDirectory(quarantine);
                staged = Path.Combine(quarantine, $"{Guid.NewGuid():N}.{Guid.NewGuid():N}.bin");
                File.Move(path, staged);
                await transaction.CommitAsync(token);
                if (TryDelete(store.Root, staged)) removed++; else deferred++;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Restore(path, staged); deferred++;
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                Restore(path, staged); throw;
            }
        }
        EnsureUnlinked(store.Root, cursorPath);
        // Constant-memory enumeration resumes across launches and wraps. Directory changes may defer a file to the next sweep.
        var next = inspected == 64 && offset <= int.MaxValue - 64 ? offset + 64 : 0;
        await File.WriteAllTextAsync(cursorPath, next.ToString(System.Globalization.CultureInfo.InvariantCulture), token);
        return (removed, deferred);
    }

    private IQueryable<ArtworkAsset> Eligible(DateTimeOffset cutoff) => context.ArtworkAssets.AsNoTracking()
        .Where(asset => asset.UnreferencedSince != null && asset.UnreferencedSince <= cutoff &&
            !context.MediaArtwork.Any(x => x.AssetId == asset.Id) &&
            !context.PersonArtwork.Any(x => x.AssetId == asset.Id) &&
            !context.StudioArtwork.Any(x => x.AssetId == asset.Id));

    private async Task<int> RecoverAsync(ArtworkAssetStore store, string quarantine, CancellationToken token)
    {
        if (!Directory.Exists(quarantine)) return 0;
        var recovered = 0;
        foreach (var staged in Directory.EnumerateFiles(quarantine, "*.bin", SearchOption.TopDirectoryOnly).Take(64))
        {
            token.ThrowIfCancellationRequested();
            var parts = Path.GetFileName(staged).Split('.');
            if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out var id) || !Guid.TryParseExact(parts[1], "N", out _)) continue;
            await using var transaction = await context.Database.BeginTransactionAsync(token);
            var asset = await context.ArtworkAssets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, token);
            try
            {
                EnsureUnlinked(store.Root, staged);
                if (asset is null)
                {
                    if (TryDelete(store.Root, staged)) recovered++;
                }
                else
                {
                    var original = store.ResolvePath(asset.RelativePath);
                    EnsureUnlinked(store.Root, original);
                    if (!File.Exists(original))
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(original)!);
                        File.Move(staged, original); recovered++;
                    }
                }
                await transaction.CommitAsync(token);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                await transaction.RollbackAsync(CancellationToken.None);
            }
        }
        return recovered;
    }

    private static void Restore(string? original, string? staged)
    {
        if (original is null || staged is null) return;
        try { if (File.Exists(staged) && !File.Exists(original)) File.Move(staged, original); }
        catch (IOException) { /* RecoverAsync retries after a crash or transient sharing violation. */ }
        catch (UnauthorizedAccessException) { }
    }

    private static bool TryDelete(string root, string path)
    {
        try { EnsureUnlinked(root, path); File.Delete(path); return true; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void EnsureUnlinked(string root, string path)
    {
        root = Path.GetFullPath(root); path = Path.GetFullPath(path);
        var relative = Path.GetRelativePath(root, path);
        if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar).Any(x => x == ".."))
            throw new IOException("Asset cleanup must stay inside the managed asset directory.");
        var current = root;
        Check(current);
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar)) { current = Path.Combine(current, segment); Check(current); }
        static void Check(string candidate)
        {
            if ((File.Exists(candidate) || Directory.Exists(candidate)) && (File.GetAttributes(candidate) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Asset cleanup cannot follow filesystem links.");
        }
    }
}

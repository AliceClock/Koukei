using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Playback;
using KoukeiSonar.Exchange;

namespace Koukei.UI.Services;

internal sealed record RecentFile(string Path, long? PositionTicks, DateTimeOffset LastPlayedAt)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

internal sealed class PlayerHistory(PlaybackExchange exchange, IPlayerOptions options, string directory) : IPlaybackHistory
{
    private sealed record Session(Guid Id, DateTimeOffset StartedAt, long Sequence, bool Completed);
    private readonly Dictionary<Guid, Session> _sessions = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string HistoryPath => Path.Combine(directory, "recent-files.json");
    private Guid? _recording;
    private string? _recordingPath;

    public IReadOnlyList<RecentFile> ReadRecent()
    {
        try
        {
            return File.Exists(HistoryPath)
                ? JsonSerializer.Deserialize<RecentFile[]>(File.ReadAllText(HistoryPath), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine(ex);
            return [];
        }
    }

    public Task ClearRecentAsync() => RemoveAsync(_ => true);
    public Task ForgetAsync(string path) => RemoveAsync(item => PathEquals(path, item.Path));

    public async Task RemoveUnavailableAsync()
    {
        // A disconnected share or removable disk must not wipe its history.
        var files = ReadRecent();
        var missing = await Task.Run(() => files.Where(item => IsMissing(item.Path)).ToHashSet());
        await RemoveAsync(missing.Contains);
    }

    private static bool IsMissing(string path)
    {
        try { File.GetAttributes(path); return false; }
        catch (FileNotFoundException) { return true; }
        catch (DirectoryNotFoundException) { return Directory.Exists(Path.GetPathRoot(path)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private async Task RemoveAsync(Func<RecentFile, bool> remove)
    {
        await _gate.WaitAsync();
        try
        {
            var before = ReadRecent();
            var after = before.Where(item => !remove(item)).ToArray();
            if (after.Length != before.Count) await PlaybackExchange.WriteAsync(HistoryPath, after);
            if (_recordingPath is { } path && !after.Any(item => PathEquals(path, item.Path)))
                _recording = null;
        }
        finally { _gate.Release(); }
    }

    public async Task ChangeTrackingAsync(Action update)
    {
        await _gate.WaitAsync();
        try
        {
            update();
            if (!options.Current.RecordHistory) _recording = null;
        }
        finally { _gate.Release(); }
    }

    public Task StartedAsync(PlaybackQueueEntry entry, TimeSpan? position) => SaveAsync(entry, position, UpdateKind.Started);

    public Task PositionChangedAsync(PlaybackQueueEntry entry, TimeSpan? position, bool completed) =>
        SaveAsync(entry, position, completed ? UpdateKind.Completed : UpdateKind.Position);

    private async Task SaveAsync(PlaybackQueueEntry entry, TimeSpan? position, UpdateKind kind)
    {
        await _gate.WaitAsync();
        try
        {
            if (entry.RequestId is { } request && entry.VersionPartId is not null)
            {
                if (kind == UpdateKind.Started)
                {
                    _sessions.Clear();
                    _sessions[entry.QueueEntryId] = new(Guid.NewGuid(), DateTimeOffset.UtcNow, 0, false);
                }

                if (!_sessions.TryGetValue(entry.QueueEntryId, out var session) || session.Completed) return;
                var next = session with { Sequence = session.Sequence + 1, Completed = kind == UpdateKind.Completed };
                await exchange.WriteUpdateAsync(new(PlaybackExchange.Version, request, entry.QueueEntryId, next.Id,
                    next.Sequence, next.StartedAt, kind, position?.Ticks));
                _sessions[entry.QueueEntryId] = next;
            }
            else if (entry.RequestId is null)
            {
                if (!options.Current.RecordHistory) return;
                if (kind == UpdateKind.Started)
                {
                    _recording = entry.QueueEntryId;
                    _recordingPath = entry.FilePath;
                }
                // A late timer, EOF or shutdown save cannot resurrect a deleted entry.
                if (_recording != entry.QueueEntryId) return;
                var ticks = position?.Ticks;
                var records = ReadRecent();
                var previous = records.FirstOrDefault(item => PathEquals(item.Path, entry.FilePath));
                var date = kind == UpdateKind.Started ? DateTimeOffset.UtcNow : previous?.LastPlayedAt ?? DateTimeOffset.UtcNow;
                var next = records.Where(item => !PathEquals(item.Path, entry.FilePath))
                    .Append(new RecentFile(entry.FilePath, ticks, date))
                    .OrderByDescending(item => item.LastPlayedAt).Take(200).ToArray();
                await PlaybackExchange.WriteAsync(HistoryPath, next);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static bool PathEquals(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

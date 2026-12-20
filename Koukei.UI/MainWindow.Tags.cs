using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Audio;
using Koukei.Mpv;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    // Cache only text for the active queue and recent files, never a playlist's embedded pictures.
    private readonly Dictionary<string, LocalTrackTags> _localTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _probedPaths = new(StringComparer.OrdinalIgnoreCase);
    private string[] _recentMusic = [];
    private bool _scanningTags;
    private bool _tagsPending;

    private async void ScheduleLocalTags()
    {
        _tagsPending = true;
        if (_scanningTags) return;
        _scanningTags = true;
        var token = _artworkLifetime.Token;
        try
        {
            var reader = new MpvAudioMetadataService(App.Services.GetRequiredService<IMpvMediaProbe>(), includeAttachedPictures: false);
            while (_tagsPending && !token.IsCancellationRequested)
            {
                _tagsPending = false;
                var rows = _player.PlaybackQueue.Where(row => row.ReadFileTags && !row.IsOffline).ToArray();
                var paths = rows.OrderByDescending(r => r.IsCurrent).Select(r => r.FilePath)
                    .Concat(_recentMusic).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _probedPaths.IntersectWith(paths);
                foreach (var stale in _localTags.Keys.Where(path => !paths.Contains(path)).ToArray()) _localTags.Remove(stale);
                var batch = new Dictionary<string, LocalTrackTags>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in paths)
                {
                    if (!_probedPaths.Add(path)) continue;
                    try
                    {
                        var tags = await Task.Run(() => reader.GetMetadataAsync(path, token), token);
                        token.ThrowIfCancellationRequested();
                        batch[path] = new(tags.Title, tags.Artist, tags.Album);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException) { Debug.WriteLine(ex); }
                    if (_tagsPending || batch.Count >= 32 || (batch.Count > 0 && _localTags.Count == 0)) break;
                }
                foreach (var pair in batch) _localTags[pair.Key] = pair.Value;
                if (_localTags.Count > 0)
                {
                    foreach (var row in _recentRows)
                        if (batch.TryGetValue(row.Path, out var tags)) row.UpdateTags(tags);
                    if (_player.Snapshot.CurrentItem == null && _heroPath != null && batch.ContainsKey(_heroPath) &&
                        _history.ReadRecent().FirstOrDefault() is { } recent && PathEquals(_heroPath, recent.Path))
                        UpdateHero(_options.Current.ResumeAudio && _options.Current.RecordHistory ? recent : recent with { PositionTicks = null }, null);
                    _player.ApplyLocalTags(_localTags);
                }
                if (paths.Count > _probedPaths.Count) _tagsPending = true;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { App.WriteStartupDiagnostic("Local tag scan failed.", ex); }
        finally { _scanningTags = false; }
    }
}

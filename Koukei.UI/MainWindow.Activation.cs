using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Audio;
using Koukei.Mpv;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Koukei.Video;
using Microsoft.Extensions.DependencyInjection;
using KoukeiSonar.Exchange;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.AppLifecycle;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Koukei.UI;

public sealed partial class MainWindow
{
    private static readonly string[] AudioExtensions = [".aac", ".aif", ".aiff", ".alac", ".ape", ".dsf", ".dff",
        ".flac", ".m4a", ".mka", ".mp3", ".oga", ".ogg", ".opus", ".wav", ".wma", ".wv"];
    private static readonly string[] VideoExtensions = [".avi", ".flv", ".m2ts", ".m4v", ".mkv", ".mov", ".mp4",
        ".mpeg", ".mpg", ".mts", ".ogv", ".rmvb", ".ts", ".vob", ".webm", ".wmv"];

    private readonly SemaphoreSlim _requests = new(1, 1);
    private readonly HashSet<Guid> _requestsAccepted = [];

    private bool _dropOverlayShown;

    internal async void AcceptActivation(AppActivationArguments activation)
    {
        if (_closing || _closed) return;
        try
        {
            var initial = !_activated;
            _activated = true;
            switch (activation.Data)
            {
                case IFileActivatedEventArgs files:
                    Activate();
                    await PlayLocalAsync(files.Files.OfType<StorageFile>().Select(file => file.Path));
                    break;
                case IProtocolActivatedEventArgs protocol when PlaybackExchange.TryReadActivation(protocol.Uri, out var id):
                    Activate();
                    await RunAsync(() => PlayRequestAsync(id));
                    break;
                case IProtocolActivatedEventArgs:
                    ReportError(new InvalidDataException(T("InvalidRequest")));
                    break;
                case ILaunchActivatedEventArgs stream when LocalLaunch.ParseNetwork(stream.Arguments) is { } command:
                    if (initial || !command.Append && !command.Replace) Activate();
                    await RunAsync(() => AcceptStreamAsync(command));
                    break;
                case ILaunchActivatedEventArgs launch when LocalLaunch.Parse(launch.Arguments) is { Paths.Length: > 0 } local:
                    if (!local.Append || initial) Activate();
                    if (local.Append) await PlayLocalAsync(local.Paths, append: true);
                    else await OpenDroppedFilesAsync(local.Paths, _player.Snapshot);
                    break;
                default:
                    Activate();
                    if (initial && _options.Current.RestoreQueue && _player.PlaybackQueue.Count == 0 && ReadState<string[]>("queue") is { Length: > 0 } saved)
                    {
                        _restoringQueue = true;
                        try { await PlayLocalAsync(saved, append: true, restore: true); }
                        finally { _restoringQueue = false; }
                    }
                    break;
            }
        }
        catch (FormatException) { ReportError(new InvalidDataException(T("InvalidRequest"))); }
        catch (Exception ex) { ReportError(ex); }
    }

    private async Task PlayRequestAsync(Guid id, PlaybackExchange? exchange = null)
    {
        if (_requestsAccepted.Contains(id)) return;
        var request = await (exchange ?? _exchange).ConsumeRequestAsync(id);
        var entries = request.Items.Select((item, index) => (item, index)).Where(pair => pair.item.Network != null || File.Exists(pair.item.Path)).ToArray();
        if (entries.Length == 0)
            throw new FileNotFoundException(T("FilesUnavailable"));

        var start = Array.FindIndex(entries, pair => pair.index >= request.StartIndex);
        if (start < 0) start = entries.Length - 1;
        var playable = new List<PlaybackQueueEntry>();
        foreach (var (item, _) in entries)
        {
            NetworkMedia? source = null;
            var kind = (MediaLibraryItemKind)item.Kind;
            if (item.Network is { } input)
            {
                try
                {
                    source = new NetworkMedia(item.Path, input.UserAgent ?? "", input.Referer ?? "", input.Headers ?? "",
                        input.Live, input.Live && item.Kind == MediaKind.Audio, item.Title, input.Subtitle);
                }
                catch (FormatException) { throw new InvalidDataException(T("InvalidRequest")); }
                if (input.ReplaceRequestId is { } original)
                {
                    await ReplaceStreamAsync(item.EntryId, original, source);
                    _requestsAccepted.Add(id);
                    return;
                }
                var audio = await source.ResolveAudioAsync(input.AutoDetect ? null : item.Kind == MediaKind.Audio, _networkLifetime.Token);
                kind = audio ? MediaLibraryItemKind.Audio : MediaLibraryItemKind.Video;
            }
            playable.Add(new PlaybackQueueEntry(item.Part?.MediaId, item.Title, source?.Key ?? item.Path,
                kind, item.Artist, item.Album, item.Artwork, ToPosition(item.PositionTicks),
                item.Attachment, item.AudioTrack, item.SubtitleTrack, item.DisableSubtitles, item.Part?.FileId,
                item.Subtitles, item.Part?.PartId, item.Part?.VersionId, item.SequenceId)
            { QueueEntryId = item.EntryId, RequestId = request.Id, Network = source });
        }
        if (request.Append) await _player.EnqueuePlaylistAsync(playable);
        else await _player.PlayPlaylistAsync(playable, start);
        _requestsAccepted.Add(id);
        if (entries.Length != request.Items.Length)
            ShowNotice(string.Format(CultureInfo.CurrentCulture, T("FilesSkipped"), request.Items.Length - entries.Length),
                InfoBarSeverity.Warning, offerOpen: true);
    }

    private Task PlayLocalAsync(IEnumerable<string> paths, bool append = false, bool restore = false) => RunAsync(async () =>
    {
        var selected = restore ? paths.ToArray() : paths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var context = restore ? ReadState<LocalQueueContext>("queue-context") : null;
        var (entries, skipped, start) = await Task.Run(() => ReadLocalEntries(selected, append, restore, context));
        if (_closing) return;
        if (restore)
        {
            if (!_options.Current.RestoreQueue) return;
            _player.RestoreLocalQueue(entries, context);
        }
        else if (entries.Count == 0) throw new FileNotFoundException(T("FilesUnavailable"));
        else if (append) await _player.EnqueuePlaylistAsync(entries);
        else
        {
            var first = start >= 0 && !entries[start].IsOffline ? start : entries.FindIndex(item => !item.IsOffline);
            if (first >= 0) await _player.PlayPlaylistAsync(entries, first);
            else if (_player.PlaybackQueue.Count == 0) await _player.EnqueuePlaylistAsync(entries);
            else throw new FileNotFoundException(T("FilesUnavailable"));
        }
        var offline = entries.Count(item => item.IsOffline);
        if (offline + skipped > 0)
        {
            var notices = new List<string>();
            if (offline > 0) notices.Add(string.Format(CultureInfo.CurrentCulture, T("OfflineCount"), offline));
            if (skipped > 0) notices.Add(string.Format(CultureInfo.CurrentCulture, T("FilesSkipped"), skipped));
            ShowNotice(string.Join(" ", notices), InfoBarSeverity.Warning, offerOpen: false);
        }
    });

    private (List<PlaybackQueueEntry>, int, int) ReadLocalEntries(string[] paths, bool append, bool restore, LocalQueueContext? context)
    {
        var entries = new List<PlaybackQueueEntry>();
        var start = -1;
        var sheets = new Dictionary<string, IReadOnlyList<(string Path, CueTrack Track)>>(StringComparer.OrdinalIgnoreCase);
        var restoredCues = context?.Cues != null && context.Fingerprint == LocalQueueContext.Identify(paths)
            ? context.Cues : null;
        var ordinal = -1;
        var skipped = 0;
        var options = _options.Current;
        var recent = options.RecordHistory
            ? _history.ReadRecent().ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase)
            : null;
        foreach (var path in restore ? paths.AsEnumerable() : ExpandLocalFiles(paths, !append && options.NextEpisode))
        {
            ordinal++;
            if (string.IsNullOrWhiteSpace(path)) continue;
            if (!restore && IsCue(path)) AddSheet(path, null);
            else if (!restore && LocalPlaylist.Supports(path))
            {
                var numbers = new Dictionary<int, int>();
                var files = LocalPlaylist.Read(path, IsPlayable, out var invalid, numbers);
                skipped += invalid;
                for (int i = 0; i < files.Length; i++)
                {
                    if (IsCue(files[i])) AddSheet(files[i], numbers.TryGetValue(i, out int n) ? n : null);
                    else AddEntry(files[i], retainOffline: true);
                }
            }
            else AddEntry(path, restore, restoredCues?.GetValueOrDefault(ordinal));
        }
        return (entries, skipped, start);

        void AddSheet(string sheet, int? track)
        {
            if (!sheets.TryGetValue(sheet, out var tracks))
            {
                try { sheets[sheet] = tracks = CueSheet.Read(sheet); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
                {
                    if (paths.Length == 1 && IsCue(paths[0])) throw new InvalidDataException(T("CueInvalid"), ex);
                    skipped++;
                    return;
                }
            }
            int previous = entries.Count;
            foreach (var (file, part) in tracks)
                if ((track == null || track == part.Number) && !IsCue(file) && IsAudio(file))
                    AddEntry(file, true, part);
            if (entries.Count == previous) skipped++;
        }

        void AddEntry(string path, bool retainOffline, CueTrack? cue = null)
        {
            var ext = Path.GetExtension(path);
            var kind = AudioExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Audio
                : VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Video : MediaLibraryItemKind.Unknown;
            var offline = !File.Exists(path);
            if (kind == MediaLibraryItemKind.Unknown || (offline && !retainOffline)) { skipped++; return; }
            var history = options.Resume(kind) ? recent?.GetValueOrDefault(cue?.Sheet ?? path) : null;
            var position = history?.CueNumber == cue?.Number ? ToPosition(history?.PositionTicks) : null;
            if (cue != null && !restore && !append && paths.Length == 1 && IsCue(paths[0]) && history?.CueNumber == cue.Number)
                start = entries.Count;
            entries.Add(new(null, cue?.Title ?? Path.GetFileNameWithoutExtension(path), path, kind, cue?.Artist,
                cue?.Album, PlaybackPosition: position) { IsOffline = offline, IsLocalFile = true, Cue = cue });
        }
    }

    private static bool IsPlayable(string path) => IsAudio(path) ||
        VideoExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    private static TimeSpan? ToPosition(long? ticks) => ticks is > 0 ? TimeSpan.FromTicks(ticks.Value) : null;

    private async Task RunAsync(Func<Task> operation)
    {
        await _requests.WaitAsync();
        try
        {
            if (_closing || _closed) return;
            Notice.IsOpen = false;
            DeferArtworkForPlayback();
            await operation();
            RefreshDashboard();
        }
        catch (OperationCanceledException) when (_closing) { }
        catch (Exception ex) { ReportError(ex); }
        finally { _requests.Release(); }
    }

    private static List<string> ExpandLocalFiles(string[] paths, bool includeEpisodes)
    {
        static bool Video(string p) => VideoExtensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase);
        var files = new List<string>();
        foreach (var path in paths)
        {
            if (Directory.Exists(path))
            {
                files.AddRange(LocalMediaFiles.InFolder(path, p => Video(p) || IsAudio(p) && !IsCue(p)));
                continue;
            }
            files.Add(path);
            if (!includeEpisodes || paths.Length != 1 || !File.Exists(path) || !Video(path)) continue;
            try
            {
                files.AddRange(LocalMediaFiles.InFolder(Path.GetDirectoryName(path)!,
                    p => Video(p) && LocalMediaFiles.LaterEpisode(path, p)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                App.WriteStartupDiagnostic("Episode discovery unavailable.", ex);
            }
        }
        return files;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs args) => OpenFolder();

    private async void OpenFolder()
    {
        try
        {
            var picker = new FolderPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            picker.FileTypeFilter.Add("*");
            if (await picker.PickSingleFolderAsync() is { } folder) await PlayLocalAsync(new[] { folder.Path });
        }
        catch (Exception ex) { ReportError(ex); }
    }

    internal async void OpenFiles(bool append = false)
    {
        if (_closing) return;
        try
        {
            var picker = new FileOpenPicker();
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            foreach (var ext in AudioExtensions.Concat(VideoExtensions).Concat(LocalPlaylist.Extensions)) picker.FileTypeFilter.Add(ext);
            picker.FileTypeFilter.Add(".cue");
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) await PlayLocalAsync(files.Select(file => file.Path), append);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenFiles();
    private void OpenFiles_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (SettingsFrame.Content is not Pages.SettingsPage { EditingShortcut: true }) OpenFiles();
    }

    private void Root_DragOver(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.AcceptedOperation = DataPackageOperation.Copy;
        e.Handled = true;
        SetDropOverlay(true);
    }

    private void DropOverlay_DragLeave(object sender, DragEventArgs e) => SetDropOverlay(false);

    private async void Root_Drop(object sender, DragEventArgs e)
    {
        SetDropOverlay(false);
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;
        e.Handled = true;
        var target = _player.Snapshot;
        try
        {
            var paths = (await e.DataView.GetStorageItemsAsync()).Select(file => file.Path).ToArray();
            await OpenDroppedFilesAsync(paths, target);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async Task OpenDroppedFilesAsync(string[] paths, PlaybackSnapshot target)
    {
        if (paths.Length == 1)
        {
            var path = paths[0];
            var ext = Path.GetExtension(path);
            var lyrics = ext.Equals(".lrc", StringComparison.OrdinalIgnoreCase) || ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
            if (lyrics || VideoSubtitleSidecar.SupportedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            {
                if (target.CurrentItem is not { } item || target.SessionId != _player.Snapshot.SessionId ||
                    (lyrics ? target.Audio is null : target.Video is null))
                {
                    ShowNotice(T(lyrics ? "DropNeedsAudio" : "DropNeedsVideo"), InfoBarSeverity.Warning, false);
                    return;
                }
                if (!File.Exists(path)) throw new FileNotFoundException(T("FilesUnavailable"));
                if (lyrics)
                {
                    var store = App.Services.GetRequiredService<AudioLyricsPreferenceStore>();
                    try
                    {
                        await TrackLyrics.LoadAsync(item.FilePath, item.Cue, null, null, AudioLyricsSource.Sidecar,
                            path, AudioLyricsEncoding.Auto, encodingForFile: store.GetEncodingAsync);
                    }
                    catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
                    {
                        ShowNotice(_resources.GetString("AudioPage_LyricsReadError"), InfoBarSeverity.Error, false);
                        return;
                    }
                    if (_player.Snapshot.SessionId != target.SessionId || _player.Snapshot.QueueEntryId != item.QueueEntryId) return;
                    await store.SaveAsync(item.FilePath, new(path), item.Cue);
                }
                else
                    await _player.ChooseTrackAsync(target.SessionId, VideoTrackType.Subtitle, null, path);
                return;
            }
        }
        await PlayLocalAsync(paths);
    }

    private void SetDropOverlay(bool visible)
    {
        if (_dropOverlayShown == visible) return;
        _dropOverlayShown = visible;
        _ = visible
            ? MotionHelper.ShowAsync(DropOverlay, MotionPreset.Fast, MotionDirection.None, distance: 0)
            : MotionHelper.HideAsync(DropOverlay, MotionPreset.Fast, MotionDirection.None, distance: 0);
    }
}

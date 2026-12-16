using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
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
                default:
                    Activate();
                    if (initial && _options.Current.RestoreQueue && _player.PlaybackQueue.Count == 0 && ReadState<string[]>("queue") is { Length: > 0 } saved)
                        await PlayLocalAsync(saved, append: true, restore: true);
                    break;
            }
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private async Task PlayRequestAsync(Guid id)
    {
        if (_requestsAccepted.Contains(id)) return;
        var request = await _exchange.ReadRequestAsync(id);
        var entries = request.Items.Select((item, index) => (item, index)).Where(pair => File.Exists(pair.item.Path)).ToArray();
        if (entries.Length == 0)
            throw new FileNotFoundException(T("FilesUnavailable"));

        var start = Array.FindIndex(entries, pair => pair.index >= request.StartIndex);
        if (start < 0) start = entries.Length - 1;
        var playable = entries.Select(pair =>
        {
            var item = pair.item;
            return new PlaybackQueueEntry(item.Part?.MediaId, item.Title, item.Path,
                (MediaLibraryItemKind)item.Kind, item.Artist, item.Album, item.Artwork, ToPosition(item.PositionTicks),
                item.Attachment, item.AudioTrack, item.SubtitleTrack, item.DisableSubtitles, item.Part?.FileId,
                item.Subtitles, item.Part?.PartId, item.Part?.VersionId, item.SequenceId)
            { QueueEntryId = item.EntryId, RequestId = request.Id };
        }).ToArray();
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
        var entries = await Task.Run(() => ReadLocalEntries(selected, append));
        if (_closing) return;
        if (entries.Count == 0)
        {
            if (restore) return;
            throw new FileNotFoundException(T("FilesUnavailable"));
        }
        if (append) await _player.EnqueuePlaylistAsync(entries);
        else await _player.PlayPlaylistAsync(entries);
    });

    private List<PlaybackQueueEntry> ReadLocalEntries(string[] paths, bool append)
    {
        var entries = new List<PlaybackQueueEntry>();
        var options = _options.Current;
        var recent = options.RecordHistory
            ? _history.ReadRecent().ToDictionary(item => item.Path, StringComparer.OrdinalIgnoreCase)
            : null;
        foreach (var path in ExpandLocalFiles(paths, !append && options.NextEpisode))
        {
            var ext = Path.GetExtension(path);
            var kind = AudioExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Audio
                : VideoExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase) ? MediaLibraryItemKind.Video : MediaLibraryItemKind.Unknown;
            if (kind == MediaLibraryItemKind.Unknown || !File.Exists(path)) continue;
            var position = recent is not null && options.Resume(kind) &&
                recent.TryGetValue(path, out var item) ? ToPosition(item.PositionTicks) : null;
            entries.Add(new(null, Path.GetFileNameWithoutExtension(path), path, kind, PlaybackPosition: position));
        }
        return entries;
    }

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
                files.AddRange(LocalMediaFiles.InFolder(path, p => Video(p) || IsAudio(p)));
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
            foreach (var ext in AudioExtensions.Concat(VideoExtensions)) picker.FileTypeFilter.Add(ext);
            var files = await picker.PickMultipleFilesAsync();
            if (files.Count > 0) await PlayLocalAsync(files.Select(file => file.Path), append);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Open_Click(object sender, RoutedEventArgs e) => OpenFiles();
    private void OpenFiles_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        OpenFiles();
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
        try { await PlayLocalAsync((await e.DataView.GetStorageItemsAsync()).Select(file => file.Path)); }
        catch (Exception ex) { ReportError(ex); }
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

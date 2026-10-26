using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace Koukei.UI.Pages;

/// <summary>
/// The 文件 view: a maintenance entry for files that cannot be handled under a media item — missing,
/// unreadable, unlinked or excluded. Changes apply right away; excluding and unlinking never delete files.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private string? _fileCursor;
    private int _fileTotal;
    private CancellationTokenSource? _fileLoadCts;
    private MediaFileSummary? _activeFile;
    private MediaItemDetail? _activeFileOwner;
    private Func<Task>? _fileUndo;
    private bool _filesLoaded;
    private readonly Dictionary<ManagementFileFilter, int> _fileCounts = [];

    public ObservableCollection<ManagementFileListRowViewModel> ManagementFiles { get; } = [];

    public ObservableCollection<ManagementFileRowViewModel> ManagementFileAttachments { get; } = [];

    private bool IsFileEditing => _management.Area == MediaManagementArea.Files && _management.ActiveFileId is not null;

    /* ---- 列表 ---- */

    private MediaFileSearchQuery FileQuery(ManagementFileFilter filter, string? cursor, int take) => new()
    {
        NeedsAttention = filter == ManagementFileFilter.Attention,
        Availability = filter switch
        {
            ManagementFileFilter.Missing => MediaAvailability.Missing,
            ManagementFileFilter.Excluded => MediaAvailability.Excluded,
            _ => null
        },
        OnlyUnassigned = filter == ManagementFileFilter.Unlinked,
        SearchText = string.IsNullOrWhiteSpace(ManagementFileSearch.Text) ? null : ManagementFileSearch.Text.Trim(),
        Cursor = cursor, Take = take
    };

    private async Task LoadFilesAsync(bool reset)
    {
        if (Services is null || !reset && _fileCursor is null) return;
        if (reset) { _fileLoadCts?.Cancel(); _fileCursor = null; }
        var request = reset ? new CancellationTokenSource() : _fileLoadCts ?? new CancellationTokenSource();
        _fileLoadCts = request;
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var page = await bus.SearchFilesAsync(FileQuery(_management.FileFilter, _fileCursor, PageSize), request.Token);
            var owners = await LoadOwnerNamesAsync(scope, page.Items.Select(file => file.MediaItemId).OfType<Guid>().ToArray());
            if (request.IsCancellationRequested) return;
            if (reset) ManagementFiles.Clear();
            foreach (var file in page.Items) ManagementFiles.Add(CreateFileRow(file, file.MediaItemId is { } owner ? owners.GetValueOrDefault(owner) : null));
            _fileCursor = page.NextCursor;
            _fileTotal = page.TotalCount;
            _filesLoaded = true;
            if (reset) await RefreshFileCountsAsync(bus, request.Token);
            UpdateFileListState();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowStatus(Text("Management_FilesLoadFailed", "Files could not be loaded"), error.Message, InfoBarSeverity.Error);
        }
    }

    private async Task<Dictionary<Guid, string>> LoadOwnerNamesAsync(IServiceScope scope, IReadOnlyCollection<Guid> ids)
    {
        var names = new Dictionary<Guid, string>();
        if (ids.Count == 0) return names;
        var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
        foreach (var batch in ids.Distinct().Chunk(PageSize))
            foreach (var item in (await organization.SearchInboxAsync(new MediaOrganizationQuery { ItemIds = batch, IncludeAllPlayable = true, IncludeResolved = true, Take = PageSize })).Items)
                names[item.ItemId] = item.Name;
        return names;
    }

    private async Task RefreshFileCountsAsync(IMediaFileBus bus, CancellationToken token)
    {
        foreach (var filter in Enum.GetValues<ManagementFileFilter>())
            _fileCounts[filter] = (await bus.SearchFilesAsync(FileQuery(filter, null, 1), token)).TotalCount;
    }

    private void UpdateFileListState()
    {
        foreach (var (chip, count, filter) in new[]
        {
            (ManagementFilesAttentionChip, ManagementFilesAttentionCount, ManagementFileFilter.Attention),
            (ManagementFilesMissingChip, ManagementFilesMissingCount, ManagementFileFilter.Missing),
            (ManagementFilesUnlinkedChip, ManagementFilesUnlinkedCount, ManagementFileFilter.Unlinked),
            (ManagementFilesExcludedChip, ManagementFilesExcludedCount, ManagementFileFilter.Excluded),
            (ManagementFilesAllChip, ManagementFilesAllCount, ManagementFileFilter.All)
        })
        {
            var value = _fileCounts.GetValueOrDefault(filter);
            chip.IsChecked = _management.FileFilter == filter;
            count.Text = value.ToString(CultureInfo.CurrentCulture);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(chip, string.Format(CultureInfo.CurrentCulture,
                Text("Management_ChipNameFormat", "{0}, {1} items"), FileFilterName(filter), value));
        }
        ManagementFilesAttentionGlyph.Visibility = _fileCounts.GetValueOrDefault(ManagementFileFilter.Attention) > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileCountText.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_FileCountFormat", "Showing {0} of {1} files"), ManagementFiles.Count, _fileTotal);
        ManagementFilesMore.Visibility = _fileCursor is null ? Visibility.Collapsed : Visibility.Visible;
        var empty = ManagementFiles.Count == 0;
        ManagementFileList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ManagementFilesEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ManagementFilesEmpty.Title = _management.FileFilter == ManagementFileFilter.Attention
            ? Text("Management_FilesHealthyTitle", "No files need attention")
            : Text("Management_FilesEmptyTitle", "No files here");
        ManagementFilesEmpty.Description = Text("Management_FilesEmptyBody", "Missing, unreadable and unlinked files appear here.");
        UpdateAreaSwitch();
    }

    private string FileFilterName(ManagementFileFilter filter) => filter switch
    {
        ManagementFileFilter.Attention => Text("Management_ChipAttentionName", "Needs attention"),
        ManagementFileFilter.Missing => Text("Management_FileMissing", "File missing"),
        ManagementFileFilter.Unlinked => Text("Management_FileUnlinked", "Not linked"),
        ManagementFileFilter.Excluded => Text("UnassignedFiles_Excluded", "Excluded"),
        _ => Text("Management_ChipAllName", "All")
    };

    private ManagementFileListRowViewModel CreateFileRow(MediaFileSummary file, string? owner)
    {
        var (status, attention) = FileStatus(file);
        var role = file.Roles.Count > 0 ? file.Roles[0] : file.Role;
        var meta = string.Join(Separator, new[]
        {
            role == MediaFileRole.Playable ? Text("Management_FileRoleMedia", "Media file") : RoleName(role),
            file.FileSize is > 0 and var bytes ? MediaInfoFormatter.FormatFileSize(bytes) : null,
            owner is not null ? string.Format(CultureInfo.CurrentCulture, Text("Management_FileOwnedByFormat", "Belongs to {0}"), owner)
                : file.MediaItemId is null && !file.Roles.Any() ? Text("Management_FileNoOwner", "Not linked to any media") : null
        }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var reason = file.Availability == MediaAvailability.Missing
            ? string.Format(CultureInfo.CurrentCulture, Text("Management_FileLastLocationFormat", "Last seen in {0}"), Path.GetDirectoryName(file.Path))
            : file.ProbeStatus is MediaFileProbeStatus.Failed or MediaFileProbeStatus.Unsupported ? file.ProbeError ?? string.Empty : string.Empty;
        return new ManagementFileListRowViewModel(file, FileGlyph(file), FileNameOf(file), meta, status, attention, reason);
    }

    private (string Status, bool Attention) FileStatus(MediaFileSummary file) =>
        file.Availability == MediaAvailability.Missing ? (Text("Management_FileMissing", "File missing"), true)
        : file.Availability == MediaAvailability.Excluded ? (Text("UnassignedFiles_Excluded", "Excluded"), false)
        : file.ProbeStatus is MediaFileProbeStatus.Failed or MediaFileProbeStatus.Unsupported ? (Text("Management_FileUnreadable", "Unreadable"), true)
        : file.MediaItemId is null && file.Roles.Count == 0 ? (Text("Management_FileUnlinked", "Not linked"), true)
        : (string.Empty, false);

    private static string FileGlyph(MediaFileSummary file) => (file.Roles.Count > 0 ? file.Roles[0] : file.Role) switch
    {
        MediaFileRole.Subtitle => "",
        MediaFileRole.Lyrics => "",
        MediaFileRole.Artwork => "",
        MediaFileRole.Metadata => "",
        _ => file.Streams.Any(stream => stream.Kind == MediaLibraryStreamKind.Video) || file.Streams.Count == 0 ? "" : ""
    };

    private async void ManagementFileChip_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag && Enum.TryParse<ManagementFileFilter>(tag, out var filter))
        {
            _management.FileFilter = filter;
            await LoadFilesAsync(true);
            await PersistManagementAsync();
        }
    }

    private async void ManagementFileSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var text = sender.Text;
        await Task.Delay(300);
        if (text == sender.Text) await LoadFilesAsync(true);
    }

    private async void ManagementFilesRefresh_Click(object sender, RoutedEventArgs e) => await LoadFilesAsync(true);

    private async void ManagementFilesMore_Click(object sender, RoutedEventArgs e) => await LoadFilesAsync(false);

    /* ---- 文件编辑区 ---- */

    private async void ManagementFileOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ManagementFileListRowViewModel row }) await OpenFileAsync(row.File.Id);
    }

    private async Task OpenFileAsync(Guid fileId)
    {
        if (ManagementWriteBusy) return;
        if (!(IsFileEditing && _management.ActiveFileId == fileId) && !await ConfirmLeaveAsync()) return;
        if (!await PersistManagementAsync()) return;
        _management.Area = MediaManagementArea.Files;
        _management.View = MediaManagementView.List;
        _management.ActiveFileId = fileId;
        _fileUndo = null;
        ManagementFileNotice.IsOpen = false;
        FileEditorTabs.SelectedIndex = 0;
        if (!_filesLoaded) await LoadFilesAsync(true);
        await PopulateFileEditorAsync();
        UpdateManagementUi();
    }

    private async Task PopulateFileEditorAsync()
    {
        if (_management.ActiveFileId is not { } fileId || Services is null) return;
        try
        {
            using var scope = Services.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var technical = await files.GetTechnicalDetailsAsync(fileId);
            var listed = ManagementFiles.FirstOrDefault(row => row.File.Id == fileId)?.File;
            var file = technical ?? listed ?? throw new KeyNotFoundException(Text("Management_FileGone", "The file no longer exists."));
            var ownerId = listed?.MediaItemId ?? file.MediaItemId;
            _activeFileOwner = ownerId is { } owner ? await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(owner) : null;
            var ownerFile = _activeFileOwner?.Files.FirstOrDefault(value => value.Id == fileId);
            _activeFile = ownerFile is null ? file : file.Roles.Count > 0 || listed is null ? file : listed;
            if (ownerFile is not null) _activeFile = MergeFile(file, ownerFile);
            PopulateFileEditor(_activeFile);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_FilesLoadFailed", "Files could not be loaded"), error.Message, InfoBarSeverity.Error);
        }
    }

    /// <summary>Technical details carry streams; the owner's file list carries the role and owner file.</summary>
    private static MediaFileSummary MergeFile(MediaFileSummary technical, MediaFileSummary owned) => new()
    {
        Id = technical.Id, Path = technical.Path, FileName = technical.FileName, Container = technical.Container, FileSize = technical.FileSize,
        Availability = technical.Availability, ProbeStatus = technical.ProbeStatus, LastProbeAt = technical.LastProbeAt, ProbeError = technical.ProbeError,
        Streams = technical.Streams, Role = owned.Role, Roles = owned.Roles, OwnerFileId = owned.OwnerFileId, MediaItemId = owned.MediaItemId ?? technical.MediaItemId,
        VersionId = owned.VersionId, VersionLabel = owned.VersionLabel, IsPreferred = owned.IsPreferred
    };

    private void PopulateFileEditor(MediaFileSummary file)
    {
        var (status, attention) = FileStatus(file);
        var missing = file.Availability == MediaAvailability.Missing;
        var excluded = file.Availability == MediaAvailability.Excluded;
        var unreadable = file.ProbeStatus is MediaFileProbeStatus.Failed or MediaFileProbeStatus.Unsupported;
        var owned = _activeFileOwner is not null;
        ManagementFileHeading.Text = FileNameOf(file);
        ManagementFileFolderText.Text = Path.GetDirectoryName(file.Path) ?? string.Empty;
        ManagementFileGlyph.Glyph = FileGlyph(file);
        ManagementFileTag.Visibility = attention ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileTagText.Text = status;

        ManagementFileViewName.Text = FileNameOf(file);
        ManagementFileViewPath.Text = Path.GetDirectoryName(file.Path) ?? file.Path;
        ManagementFileViewFormat.Text = FileDetail(file);
        ManagementFileViewStatus.Text = string.IsNullOrEmpty(status) ? AvailabilityName(file.Availability) : status;
        ManagementFileRevealButton.Visibility = missing ? Visibility.Collapsed : Visibility.Visible;

        ManagementFileAlert.IsOpen = missing || unreadable || excluded || !owned;
        ManagementFileAlert.Severity = excluded ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
        (ManagementFileAlert.Title, ManagementFileAlert.Message) = missing
            ? (Text("Management_FileMissingAlertTitle", "This file cannot be found"),
               string.Format(CultureInfo.CurrentCulture, Text("Management_FileMissingAlertBody", "It was last in {0}. It may have been moved or renamed, or its drive is not connected."), ManagementFileViewPath.Text))
            : unreadable ? (Text("Management_FileUnreadableTitle", "This file cannot be read"), file.ProbeError ?? Text("Management_FileUnreadableBody", "The media information could not be read; the file may be damaged."))
            : excluded ? (Text("UnassignedFiles_Excluded", "Excluded"), Text("Management_FileExcludedBody", "Scans skip this file."))
            : (Text("Management_FileUnlinkedTitle", "This file does not belong to any media"), Text("Management_FileUnlinkedBody", "A scan found it, but no media item uses it."));
        ManagementFileRelocateButton.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileRetryButton.Visibility = unreadable ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileLinkJump.Visibility = !owned && !missing && !excluded ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileRestoreButton.Visibility = excluded ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileExcludeButton.Visibility = excluded ? Visibility.Collapsed : Visibility.Visible;

        ManagementFileOwnerPanel.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileUnlinkButton.Visibility = owned ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileUnownedPanel.Visibility = owned ? Visibility.Collapsed : Visibility.Visible;
        ManagementFileOwnerLink.Content = _activeFileOwner?.Name;
        var role = file.Roles.Count > 0 ? file.Roles[0] : file.Role;
        ManagementFileRoleText.Text = role == MediaFileRole.Playable
            ? string.Join(Separator, new[] { Text("Management_FileRoleMedia", "Media file"), file.VersionLabel }.Where(value => !string.IsNullOrWhiteSpace(value)))
            : RoleName(role);
        ManagementFileUnownedTitle.Text = unreadable ? Text("Management_FileUnreadableNotAdded", "Unreadable files are not added") : Text("Management_FileUnlinkedTitle", "This file does not belong to any media");
        ManagementFileUnownedBody.Text = unreadable
            ? Text("Management_FileUnreadableHint", "After it is analysed successfully it appears as media; you can also link it to an item now.")
            : Text("Management_FileUnlinkedHint", "Link it to media to make it a version of that item, or add it as a new item.");

        ManagementFileAttachments.Clear();
        _managementOwnerFileId = role == MediaFileRole.Playable && owned ? file.Id : null;
        var attachments = _activeFileOwner?.Files.Where(value => value.OwnerFileId == file.Id).ToArray() ?? [];
        foreach (var attachment in attachments)
        {
            var isMissing = attachment.Availability == MediaAvailability.Missing;
            ManagementFileAttachments.Add(new ManagementFileRowViewModel(attachment, RoleGlyph(attachment.Role), FileNameOf(attachment),
                RoleName(attachment.Role) + Separator + FileDetail(attachment), isMissing ? Text("Management_FileMissing", "File missing") : null, isMissing,
                string.Format(CultureInfo.CurrentCulture, Text("Management_MoreActionsFormat", "More actions: {0}"), FileNameOf(attachment))));
        }
        ManagementFileAttachTab.IsEnabled = role == MediaFileRole.Playable;
        ManagementFileAttachmentList.Visibility = attachments.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementFileAttachmentsNote.Text = role != MediaFileRole.Playable
            ? Text("Management_FileIsAttachment", "This file is itself an attachment and has no attachments of its own.")
            : owned ? Text("Management_AttachmentsFootNote", "You can also drag files here · unlinking never deletes files")
                : Text("Management_FileAttachmentsNeedOwner", "Link the file to media before managing its attachments.");

        var video = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Video);
        var audio = file.Streams.FirstOrDefault(stream => stream.Kind == MediaLibraryStreamKind.Audio);
        ManagementProbeContainer.Text = (file.Container ?? Path.GetExtension(file.Path).TrimStart('.')).ToUpperInvariant();
        ManagementProbeVideo.Text = video is null ? "—" : string.Join(Separator, new[] { video.Codec?.ToUpperInvariant(), video.Width is > 0 && video.Height is > 0 ? $"{video.Width} × {video.Height}" : null }.Where(value => !string.IsNullOrWhiteSpace(value)));
        ManagementProbeAudio.Text = audio is null ? "—" : string.Join(Separator, new[] { audio.Codec?.ToUpperInvariant(), audio.Language }.Where(value => !string.IsNullOrWhiteSpace(value)));
        ManagementProbeLast.Text = file.LastProbeAt?.ToLocalTime().ToString("g", CultureInfo.CurrentCulture) ?? Text("MetadataWorkbench_NotRefreshed", "Not refreshed");
        ManagementFileProbeButton.IsEnabled = !missing;
        ManagementFileScanFolder.Text = Path.GetDirectoryName(file.Path) ?? file.Path;
        ManagementFileScanExclude.Visibility = excluded ? Visibility.Collapsed : Visibility.Visible;
        ManagementFileScanRestore.Visibility = excluded ? Visibility.Visible : Visibility.Collapsed;
        BuildBreadcrumb(ManagementFileBreadcrumb, FilePath(file));
    }

    private IEnumerable<(string Text, Func<Task>? Go)> FilePath(MediaFileSummary file)
    {
        if (_activeFileOwner is { } owner) yield return (owner.Name, () => OpenMediaAsync(owner.Id));
        else yield return (FileStatus(file).Status is { Length: > 0 } status ? status : Text("Management_FileNoOwner", "Not linked to any media"), null);
        yield return (FileNameOf(file), null);
    }

    private async void ManagementFileClose_Click(object sender, RoutedEventArgs e)
    {
        _management.ActiveFileId = null;
        _activeFile = null;
        _activeFileOwner = null;
        await PersistManagementAsync();
        UpdateManagementUi();
    }

    private void ManagementFileReveal_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is { } file) Reveal(file.Path);
    }

    private void ManagementFileLinkJump_Click(object sender, RoutedEventArgs e) => FileEditorTabs.SelectedItem = ManagementFileLinkTab;

    private async void ManagementFileOwner_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFileOwner is { } owner) await OpenMediaAsync(owner.Id);
    }

    private async void ManagementFileRelocate_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file) return;
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.VideosLibrary };
        picker.FileTypeFilter.Add(Path.GetExtension(file.Path) is { Length: > 0 } extension ? extension : "*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, WindowHandle());
        if (await picker.PickSingleFileAsync() is not { } picked) return;
        await EditFileAsync(async scope =>
        {
            await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().RelocateFileAsync(file.Id, picked.Path);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentRelocatedFormat", "{0} located"), picked.Name),
                Text("Management_FileRelocatedBody", "Links to media and attachments are kept; it will be analysed again."), null);
        });
    }

    private async void ManagementFileExclude_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file) return;
        await EditFileAsync(async scope =>
        {
            await scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>().ExcludeFilesAsync([file.Id]);
            // In the add window, an excluded file's media is also left out of the add.
            Preview?.ExcludeFile(file.Path);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_FileExcludedFormat", "{0} excluded"), FileNameOf(file)),
                Text("Management_FileExcludedNotice", "Scans skip it. The file itself was not deleted."),
                async () =>
                {
                    using var undo = Services!.CreateScope();
                    await undo.ServiceProvider.GetRequiredService<IMediaAttentionBus>().RestoreFilesAsync([file.Id]);
                    if (Preview is { } preview) await preview.RestoreFileAsync(file.Path);
                });
        });
    }

    private async void ManagementFileRestore_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file) return;
        await EditFileAsync(async scope =>
        {
            await scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>().RestoreFilesAsync([file.Id]);
            if (Preview is { } preview) await preview.RestoreFileAsync(file.Path);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_FileRestoredFormat", "{0} restored"), FileNameOf(file)), string.Empty,
                async () =>
                {
                    using var undo = Services!.CreateScope();
                    await undo.ServiceProvider.GetRequiredService<IMediaAttentionBus>().ExcludeFilesAsync([file.Id]);
                    Preview?.ExcludeFile(file.Path);
                });
        });
    }

    private async void ManagementFileRetry_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file) return;
        await EditFileAsync(async scope =>
        {
            // In the add window the add reads the file again itself; media it can read now appears in the preview.
            if (Preview is { } preview) await preview.RetryFileAsync(file.Path);
            else await scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>().RetryProbeAsync([file.Id]);
            return (Text("Management_FileRetryQueued", "Analysis requested"), Text("Management_FileRetryBody", "The result appears here once analysis finishes."), null);
        });
    }

    private async void ManagementFileUnlink_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file || _activeFileOwner is not { } owner) return;
        var role = file.Roles.Count > 0 ? file.Roles[0] : file.Role;
        await EditFileAsync(async scope =>
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            if (role == MediaFileRole.Playable)
            {
                await bus.DetachFileAsync(owner.Id, file.Id, owner.Revision);
                return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentUnlinkedFormat", "{0} unlinked"), FileNameOf(file)),
                    Text("Management_AttachmentUnlinkedBody", "The file itself was not deleted."),
                    async () =>
                    {
                        using var undo = Services!.CreateScope();
                        var library = await undo.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(owner.Id);
                        await undo.ServiceProvider.GetRequiredService<IMediaFileBus>().AttachFileAsync(owner.Id, file.Id, library?.Revision ?? owner.Revision);
                    });
            }
            if (file.OwnerFileId is not { } ownerFileId) throw new InvalidOperationException(Text("Management_FileGone", "The file no longer exists."));
            await bus.RemoveAttachmentAsync(await bus.GetAttachmentEditStateAsync(ownerFileId), file.Id);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_AttachmentUnlinkedFormat", "{0} unlinked"), FileNameOf(file)),
                Text("Management_AttachmentUnlinkedBody", "The file itself was not deleted."),
                async () =>
                {
                    using var undo = Services!.CreateScope();
                    var undoBus = undo.ServiceProvider.GetRequiredService<IMediaFileBus>();
                    await undoBus.AddAttachmentAsync(await undoBus.GetAttachmentEditStateAsync(ownerFileId), role, file.Path);
                });
        });
    }

    private async void ManagementFileAttach_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFile is not { } file) return;
        var picked = await PickMediaAsync(Text("Management_LinkToMediaTitle", "Link to media"), MediaLibraryItemKind.Unknown, multiple: false);
        if (picked.FirstOrDefault() is not { } target) return;
        await EditFileAsync(async scope =>
        {
            var detail = await scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(target.ItemId)
                ?? throw new KeyNotFoundException(Text("MetadataEditor_NotFound", "The media item no longer exists."));
            await scope.ServiceProvider.GetRequiredService<IMediaFileBus>().AttachFileAsync(target.ItemId, file.Id, detail.Revision);
            return (string.Format(CultureInfo.CurrentCulture, Text("Management_FileLinkedFormat", "Linked to {0}"), target.Name),
                Text("Management_FileLinkedBody", "It is now a version of that item."),
                async () =>
                {
                    using var undo = Services!.CreateScope();
                    var current = await undo.ServiceProvider.GetRequiredService<IMediaLibraryBus>().GetDetailAsync(target.ItemId);
                    await undo.ServiceProvider.GetRequiredService<IMediaFileBus>().DetachFileAsync(target.ItemId, file.Id, current?.Revision ?? detail.Revision);
                });
        });
    }

    private async void ManagementFileImport_Click(object sender, RoutedEventArgs e)
    {
        // In the add window, files are imported by adding their folder as another source.
        if (Preview is { } preview) { await preview.AddSourcesAsync(true); return; }
        if (_activeFile is not { } file || Services is null || XamlRoot is null || Path.GetDirectoryName(file.Path) is not { } folder) return;
        try
        {
            var result = await Services.GetRequiredService<MediaImportDialogService>().ScanFolderAsync(XamlRoot, folder);
            if (result.HasChanges) await ReloadAfterMediaChangeAsync();
        }
        catch (Exception error)
        {
            ShowStatus(Text("LibraryPage_FailedToAddFilesDialog_Title", "Failed to add files"), error.Message, InfoBarSeverity.Error);
        }
    }

    private async Task EditFileAsync(Func<IServiceScope, Task<(string Title, string Body, Func<Task>? Undo)>> edit)
    {
        if (Services is null || ManagementWriteBusy) return;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            var (title, body, undo) = await edit(scope);
            _fileUndo = undo;
            ManagementFileNotice.Title = title;
            ManagementFileNotice.Message = body;
            ((Button)ManagementFileNotice.ActionButton).Visibility = undo is null ? Visibility.Collapsed : Visibility.Visible;
            ManagementFileNotice.IsOpen = true;
            FileEditorTabs.SelectedIndex = 0;
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_FileChangeFailed", "The file was not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
        await ReloadAfterMediaChangeAsync();
    }

    private async void ManagementFileUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_fileUndo is not { } undo || ManagementWriteBusy) return;
        _fileUndo = null;
        ManagementFileNotice.IsOpen = false;
        SetBusy(true);
        try { await undo(); }
        catch (Exception error) { ShowStatus(Text("Management_UndoFailed", "The change could not be undone"), error.Message, InfoBarSeverity.Error); }
        finally { SetBusy(false); }
        await ReloadAfterMediaChangeAsync();
    }

    /// <summary>After an immediate change, reloads whatever is on screen: the media editor, a collection or a file.</summary>
    private async Task ReloadAfterMediaChangeAsync()
    {
        switch (_management.Area)
        {
            case MediaManagementArea.Files:
                await LoadFilesAsync(true);
                await PopulateFileEditorAsync();
                break;
            case MediaManagementArea.Collections:
                if (_management.ActiveItemId is { } collectionId && IsCollectionEditing)
                {
                    await EnsureCollectionItemAsync(collectionId);
                    await LoadMembersAsync();
                    await ReloadCurrentMetadataAsync();
                }
                await LoadCollectionsAsync();
                break;
            default:
                await ReloadCurrentMetadataAsync();
                break;
        }
        UpdateManagementUi();
    }
}

public sealed class ManagementFileListRowViewModel(
    MediaFileSummary file, string glyph, string title, string meta, string status, bool attention, string reason)
{
    public MediaFileSummary File { get; } = file;
    public string Glyph { get; } = glyph;
    public string Title { get; } = title;
    public string Meta { get; } = meta;
    public string Path => File.Path;
    public string Status { get; } = status;
    public string StatusGlyph => "";
    public string Reason { get; } = reason;
    public Visibility NormalStatusVisibility => string.IsNullOrEmpty(Status) || attention ? Visibility.Collapsed : Visibility.Visible;
    public Visibility AttentionStatusVisibility => !string.IsNullOrEmpty(Status) && attention ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ReasonVisibility => string.IsNullOrEmpty(Reason) ? Visibility.Collapsed : Visibility.Visible;
    public string AutomationName => string.Join("; ", new[] { Title, Status, Meta, Reason }.Where(value => !string.IsNullOrEmpty(value)));

    public override string ToString() => AutomationName;
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Dialogs;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koukei.UI.Pages;

/// <summary>
/// The 集合 view: series, seasons and albums are edited with the same editor as media (信息 / 图片 / 高级),
/// and their third section lists members instead of files. Member order, merging and moving go through
/// the grouping commit, so each change is recorded in 历史与撤销.
/// </summary>
public sealed partial class MediaOrganizationPage
{
    private static readonly MediaCollectionKind[] TopLevelCollectionKinds =
        [MediaCollectionKind.TvSeries, MediaCollectionKind.MovieSeries, MediaCollectionKind.MusicAlbum, MediaCollectionKind.AudioBookSeries, MediaCollectionKind.Radio];

    private readonly List<MediaCollectionSummary> _collections = [];
    private readonly Dictionary<Guid, IReadOnlyList<MediaCollectionSummary>> _collectionChildren = [];
    private readonly HashSet<Guid> _expandedCollections = [];
    private CancellationTokenSource? _collectionLoadCts;
    private MediaCollectionDetail? _activeCollection;
    private List<MediaOrganizationInboxItem> _memberSources = [];
    private List<MediaCollectionSummary> _memberCollections = [];
    private bool _collectionsLoaded;

    public ObservableCollection<ManagementCollectionRowViewModel> ManagementCollections { get; } = [];

    public ObservableCollection<ManagementMemberRowViewModel> ManagementMembers { get; } = [];

    private bool IsCollectionEditing => _management.Area == MediaManagementArea.Collections && _management.View == MediaManagementView.Item;

    /* ---- 列表 ---- */

    private void InitializeCollectionKinds()
    {
        _isUpdatingControls = true;
        ManagementCollectionKindFilter.ItemsSource = TopLevelCollectionKinds
            .Select(kind => new OrganizationEnumOption<MediaCollectionKind>(CollectionKindName(kind), kind)).ToArray();
        ManagementCollectionKindFilter.SelectedItem = ((IEnumerable<OrganizationEnumOption<MediaCollectionKind>>)ManagementCollectionKindFilter.ItemsSource)
            .FirstOrDefault(option => option.Value == _management.CollectionKind);
        _isUpdatingControls = false;
    }

    /// <summary>Collections are few compared with media, so the whole kind is loaded and filtered here.</summary>
    private async Task LoadCollectionsAsync()
    {
        if (Services is null) return;
        _collectionLoadCts?.Cancel();
        using var request = new CancellationTokenSource();
        _collectionLoadCts = request;
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var loaded = new List<MediaCollectionSummary>();
            string? cursor = null;
            do
            {
                var page = await bus.SearchAsync(new MediaCollectionQuery
                {
                    Kind = _management.CollectionKind,
                    SearchText = string.IsNullOrWhiteSpace(ManagementCollectionSearch.Text) ? null : ManagementCollectionSearch.Text.Trim(),
                    Cursor = cursor, Take = 200
                }, request.Token);
                loaded.AddRange(page.Items);
                cursor = page.NextCursor;
            } while (cursor is not null && loaded.Count < 5000);
            _collectionChildren.Clear();
            foreach (var id in _expandedCollections.Where(id => loaded.Any(collection => collection.Id == id)).ToArray())
                _collectionChildren[id] = await LoadChildCollectionsAsync(bus, id, request.Token);
            if (request.IsCancellationRequested) return;
            _collections.Clear();
            _collections.AddRange(loaded);
            _collectionsLoaded = true;
            RebuildCollectionRows();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            ShowStatus(Text("Management_CollectionsLoadFailed", "Collections could not be loaded"), error.Message, InfoBarSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_collectionLoadCts, request)) _collectionLoadCts = null;
        }
    }

    private static async Task<IReadOnlyList<MediaCollectionSummary>> LoadChildCollectionsAsync(IMediaCollectionBus bus, Guid parentId, CancellationToken token)
    {
        var page = await bus.SearchAsync(new MediaCollectionQuery
        {
            Kind = MediaCollectionKind.TvSeason, ParentCollectionId = parentId, Take = 200,
            SortField = MediaLibrarySortField.SortName
        }, token);
        return page.Items.OrderBy(season => season.IndexNumber ?? int.MaxValue).ThenBy(season => season.Name).ToArray();
    }

    private static bool IsEmptyCollection(MediaCollectionSummary collection) => collection.ItemCount == 0 && collection.ChildCollectionCount == 0;

    private void RebuildCollectionRows()
    {
        ManagementCollections.Clear();
        var shown = _management.OnlyEmptyCollections ? _collections.Where(IsEmptyCollection) : _collections;
        foreach (var collection in shown)
        {
            ManagementCollections.Add(CreateCollectionRow(collection, child: false));
            if (_expandedCollections.Contains(collection.Id) && _collectionChildren.TryGetValue(collection.Id, out var children))
                foreach (var child in children) ManagementCollections.Add(CreateCollectionRow(child, child: true));
        }
        var attention = _collections.Count(IsEmptyCollection);
        ManagementCollectionsAllCount.Text = _collections.Count.ToString(CultureInfo.CurrentCulture);
        ManagementCollectionsAttentionCount.Text = attention.ToString(CultureInfo.CurrentCulture);
        ManagementCollectionsAttentionGlyph.Visibility = attention > 0 ? Visibility.Visible : Visibility.Collapsed;
        ManagementCollectionsAllChip.IsChecked = !_management.OnlyEmptyCollections;
        ManagementCollectionsAttentionChip.IsChecked = _management.OnlyEmptyCollections;
        var chipName = Text("Management_ChipNameFormat", "{0}, {1} items");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ManagementCollectionsAllChip, string.Format(CultureInfo.CurrentCulture, chipName, Text("Management_ChipAllName", "All"), _collections.Count));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ManagementCollectionsAttentionChip, string.Format(CultureInfo.CurrentCulture, chipName, Text("Management_ChipAttentionName", "Needs attention"), attention));
        ManagementCollectionCountText.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_CollectionCountFormat", "Showing {0} of {1} collections"), shown.Count(), _collections.Count);
        var empty = ManagementCollections.Count == 0;
        ManagementCollectionList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ManagementCollectionsEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ManagementCollectionsEmpty.Title = Text("Management_CollectionsEmptyTitle", "No collections here");
        ManagementCollectionsEmpty.Description = Text("Management_CollectionsEmptyBody", "Collections appear when media is grouped into a series, season or album.");
        UpdateAreaSwitch();
    }

    private ManagementCollectionRowViewModel CreateCollectionRow(MediaCollectionSummary collection, bool child)
    {
        var empty = IsEmptyCollection(collection);
        var meta = collection.Kind switch
        {
            MediaCollectionKind.TvSeries => string.Format(CultureInfo.CurrentCulture, Text("Management_SeriesMetaFormat", "Series · {0} seasons · {1} episodes"), collection.ChildCollectionCount, collection.ItemCount),
            MediaCollectionKind.TvSeason => string.Format(CultureInfo.CurrentCulture, Text("Management_SeasonMetaFormat", "{0} episodes"), collection.ItemCount),
            _ => string.Format(CultureInfo.CurrentCulture, Text("Management_CollectionMetaFormat", "{0} · {1} items"), CollectionKindName(collection.Kind), collection.ItemCount)
        };
        // In the preview, a series or album says whether adding creates it or joins one already in the library.
        if (collection.Kind != MediaCollectionKind.TvSeason && PreviewCollectionTag(collection.Id) is { } tag)
            meta += Text("MediaImport_SummarySeparator", " · ") + tag;
        var thumbnail = collection.PosterPath ?? collection.ThumbnailPaths.FirstOrDefault();
        return new ManagementCollectionRowViewModel(collection, meta,
            empty ? Text("Management_Conflict", "Needs attention") : string.Empty,
            empty ? Text("Management_EmptyCollectionReason", "No members; it may be a duplicate.") : string.Empty,
            child, collection.Kind == MediaCollectionKind.TvSeries && collection.ChildCollectionCount > 0,
            _expandedCollections.Contains(collection.Id),
            Text("Management_ExpandFormat", "Expand {0}"), Text("Management_CollapseFormat", "Collapse {0}"),
            CreateRowThumbnail(thumbnail));
    }

    private static BitmapImage? CreateRowThumbnail(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return new BitmapImage { DecodePixelWidth = 96, UriSource = new Uri(System.IO.Path.GetFullPath(path)) }; }
        catch { return null; }
    }

    private async void ManagementCollectionExpand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ManagementCollectionRowViewModel row } || Services is null) return;
        if (!_expandedCollections.Remove(row.Id))
        {
            _expandedCollections.Add(row.Id);
            using var scope = Services.CreateScope();
            _collectionChildren[row.Id] = await LoadChildCollectionsAsync(scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), row.Id, CancellationToken.None);
        }
        RebuildCollectionRows();
    }

    private async void ManagementCollectionOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: ManagementCollectionRowViewModel row }) await OpenCollectionAsync(row.Id);
    }

    private async void ManagementCollectionChip_Click(object sender, RoutedEventArgs e)
    {
        _management.OnlyEmptyCollections = (sender as FrameworkElement)?.Tag as string == "Attention";
        RebuildCollectionRows();
        await PersistManagementAsync();
    }

    private async void ManagementCollectionKind_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isUpdatingControls || ManagementCollectionKindFilter.SelectedItem is not OrganizationEnumOption<MediaCollectionKind> option) return;
        _management.CollectionKind = option.Value;
        _expandedCollections.Clear();
        await LoadCollectionsAsync();
        await PersistManagementAsync();
    }

    private async void ManagementCollectionSearch_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        var text = sender.Text;
        await Task.Delay(300);
        if (text == sender.Text) await LoadCollectionsAsync();
    }

    private async void ManagementCollectionsRefresh_Click(object sender, RoutedEventArgs e) => await LoadCollectionsAsync();

    private void ManagementCollectionsMore_Click(object sender, RoutedEventArgs e) { }

    /* ---- 打开集合 ---- */

    /// <summary>Opens a collection in the shared editor; leaving the current object asks first.</summary>
    private async Task OpenCollectionAsync(Guid collectionId, bool keepSection = false)
    {
        if (ManagementWriteBusy || Services is null) return;
        var reopening = IsCollectionEditing && _management.ActiveItemId == collectionId;
        if (!reopening && !await ConfirmLeaveAsync()) return;
        if (!await PersistManagementAsync()) return;
        if (!await EnsureCollectionItemAsync(collectionId)) return;
        _management.Area = MediaManagementArea.Collections;
        _management.ActiveFileId = null;
        _management.Open(collectionId);
        if (!_collectionsLoaded) await LoadCollectionsAsync();
        // Following a member or the path keeps the section, so a season opens on its members.
        if (!keepSection) MetadataTabs.SelectedItem = MetadataBasicTab;
        await RefreshEditorAsync();
        UpdateManagementUi();
    }

    /// <summary>The editor works on organization items; a collection is represented by one built from its detail.</summary>
    private async Task<bool> EnsureCollectionItemAsync(Guid collectionId)
    {
        if (Services is null) return false;
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var detail = await bus.GetAsync(collectionId) ?? throw new KeyNotFoundException(Text("Management_CollectionGone", "The collection no longer exists."));
            var parent = detail.ParentCollectionId is { } parentId ? await bus.GetAsync(parentId) : null;
            var (family, category) = CollectionCategory(detail.Kind);
            _activeCollection = detail;
            var item = new MediaOrganizationItemViewModel(new MediaOrganizationInboxItem
            {
                ItemId = detail.Id, Name = detail.Name, Family = family, Category = category,
                CollectionId = parent?.Id, CollectionName = parent?.Name, ThumbnailPath = detail.PosterPath ?? detail.ThumbnailPaths.FirstOrDefault()
            }, CategoryName);
            _itemCache[detail.Id] = item;
            return true;
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_CollectionsLoadFailed", "Collections could not be loaded"), error.Message, InfoBarSeverity.Error);
            return false;
        }
    }

    private static (MediaLibraryItemKind Family, MediaLibraryCategory Category) CollectionCategory(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.MusicAlbum => (MediaLibraryItemKind.Audio, MediaLibraryCategory.Music),
        MediaCollectionKind.AudioBookSeries => (MediaLibraryItemKind.Audio, MediaLibraryCategory.AudioBook),
        MediaCollectionKind.Radio => (MediaLibraryItemKind.Audio, MediaLibraryCategory.RadioEpisode),
        MediaCollectionKind.MovieSeries => (MediaLibraryItemKind.Video, MediaLibraryCategory.Movie),
        _ => (MediaLibraryItemKind.Video, MediaLibraryCategory.TvEpisode)
    };

    private string CollectionKindName(MediaCollectionKind kind) => kind switch
    {
        MediaCollectionKind.TvSeries => Text("Management_LabelSeries", "Series"),
        MediaCollectionKind.TvSeason => Text("Management_LabelSeason", "Season"),
        MediaCollectionKind.MovieSeries => Text("Management_KindMovieSeries", "Movie series"),
        MediaCollectionKind.MusicAlbum => Text("Management_LabelAlbum", "Album"),
        MediaCollectionKind.AudioBookSeries => Text("Management_KindAudioBookSeries", "Audiobook series"),
        MediaCollectionKind.Radio => Text("Management_LabelShow", "Show"),
        _ => kind.ToString()
    };

    /// <summary>Switches the shared editor between media (分类与归属, 文件) and a collection (类型与上级, 成员).</summary>
    private void ApplyObjectMode()
    {
        var collection = IsCollectionEditing;
        ManagementGroupingCard.Visibility = collection ? Visibility.Collapsed : Visibility.Visible;
        ManagementCollectionCard.Visibility = collection ? Visibility.Visible : Visibility.Collapsed;
        ManagementMediaFilesPanel.Visibility = collection ? Visibility.Collapsed : Visibility.Visible;
        ManagementMembersPanel.Visibility = collection ? Visibility.Visible : Visibility.Collapsed;
        ManagementFilesTab.Header = collection ? Text("Management_MembersTab", "Members") : Text("Management_FilesTabName", "Files");
        if (!collection || _activeCollection is not { } detail) return;
        ManagementCollectionKindText.Text = CollectionKindName(detail.Kind);
        var parent = _itemCache.GetValueOrDefault(detail.Id)?.Source.CollectionName;
        ManagementCollectionParentLink.Content = parent;
        ManagementCollectionParentLink.Visibility = parent is null ? Visibility.Collapsed : Visibility.Visible;
        ManagementCollectionTopLevelText.Visibility = parent is null ? Visibility.Visible : Visibility.Collapsed;
        var numbered = detail.Kind is MediaCollectionKind.TvSeason;
        ManagementCollectionNumberBox.Visibility = numbered ? Visibility.Visible : Visibility.Collapsed;
        ManagementCollectionNumberBox.Header = Text("Management_LabelSeasonNumber", "Season number");
        ManagementCollectionCaption.Text = detail.Kind == MediaCollectionKind.TvSeason
            ? Text("Management_SeasonCaption", "Which series this season belongs to and its number")
            : Text("Management_TopLevelCaption", "A top-level collection; its members are listed under Members");
    }

    private async void ManagementCollectionParent_Click(object sender, RoutedEventArgs e)
    {
        if (_itemCache.GetValueOrDefault(_management.ActiveItemId ?? Guid.Empty)?.Source.CollectionId is { } parentId) await OpenCollectionAsync(parentId);
    }

    /* ---- 成员 ---- */

    private async Task LoadMembersAsync()
    {
        ManagementMembers.Clear();
        _memberSources = [];
        _memberCollections = [];
        if (_activeCollection is not { } detail || Services is null) return;
        try
        {
            using var scope = Services.CreateScope();
            var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var series = detail.Kind == MediaCollectionKind.TvSeries;
            if (series)
            {
                _memberCollections = (await LoadChildCollectionsAsync(collections, detail.Id, CancellationToken.None)).ToList();
            }
            else
            {
                var ids = new List<Guid>();
                string? cursor = null;
                do
                {
                    var page = await collections.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = detail.Id, Cursor = cursor, Take = 200 });
                    ids.AddRange(page.Items.Select(item => item.Id));
                    cursor = page.NextCursor;
                } while (cursor is not null && ids.Count < 5000);
                var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
                foreach (var batch in ids.Chunk(PageSize))
                {
                    var page = await organization.SearchInboxAsync(new MediaOrganizationQuery { ItemIds = batch, IncludeAllPlayable = true, IncludeResolved = true, Take = PageSize });
                    _memberSources.AddRange(page.Items);
                }
                _memberSources = _memberSources.OrderBy(item => item.IndexNumber ?? int.MaxValue).ThenBy(item => item.Name, StringComparer.CurrentCulture).ToList();
            }
            RebuildMemberRows(series);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_MembersLoadFailed", "Members could not be loaded"), error.Message, InfoBarSeverity.Error);
        }
    }

    private void RebuildMemberRows(bool series)
    {
        ManagementMembers.Clear();
        var up = Text("Management_MoveUpFormat", "Move {0} up");
        var down = Text("Management_MoveDownFormat", "Move {0} down");
        var remove = Text("Management_RemoveMemberFormat", "Remove {0} from this collection");
        var open = Text("Management_OpenMemberFormat", "Edit {0}");
        if (series)
        {
            foreach (var season in _memberCollections)
                ManagementMembers.Add(new ManagementMemberRowViewModel(season.Id, true, season.IndexNumber, season.Name,
                    string.Format(CultureInfo.CurrentCulture, Text("Management_SeasonMetaFormat", "{0} episodes"), season.ItemCount),
                    false, false, false, open, up, down, remove));
        }
        else
        {
            for (var index = 0; index < _memberSources.Count; index++)
            {
                var member = _memberSources[index];
                ManagementMembers.Add(new ManagementMemberRowViewModel(member.ItemId, false, member.IndexNumber, member.Name,
                    member.Issues.Count > 0 ? Text("Management_Conflict", "Needs attention") : string.Empty,
                    true, index > 0, index < _memberSources.Count - 1, open, up, down, remove));
            }
        }
        var count = ManagementMembers.Count;
        var empty = count == 0;
        ManagementMemberList.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
        ManagementMembersEmpty.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        ManagementMembersTitle.Text = string.Format(CultureInfo.CurrentCulture, series
            ? Text("Management_MembersSeriesTitle", "Members · {0} seasons")
            : Text("Management_MembersTitle", "Members · {0}"), count);
        ManagementMembersCaption.Text = series
            ? Text("Management_MembersSeriesCaption", "A series contains seasons; open a season to edit its episodes")
            : Text("Management_MembersCaption", "Move items up or down, then renumber to apply the order. Open any item to edit it in the media view.");
        ManagementNewSeasonButton.Visibility = series ? Visibility.Visible : Visibility.Collapsed;
        ManagementAddMemberButton.Visibility = series ? Visibility.Collapsed : Visibility.Visible;
        ManagementRenumberButton.Visibility = series || empty ? Visibility.Collapsed : Visibility.Visible;
        ManagementItemAlert.IsOpen = empty;
        if (empty)
        {
            ManagementItemAlert.Title = Text("Management_EmptyCollectionTitle", "Empty collection");
            ManagementItemAlert.Message = Text("Management_EmptyCollectionBody", "It has no members and may be a duplicate.");
            ManagementItemAlertAction.Content = Text("Management_ShowMembers", "View members");
        }
    }

    private async void ManagementMemberOpen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ManagementMemberRowViewModel row }) return;
        if (row.IsCollection) await OpenCollectionAsync(row.Id, keepSection: true);
        else await OpenMediaAsync(row.Id);
    }

    /// <summary>Opens a media item in the media view, from a collection member, a path segment or a file's owner.</summary>
    private async Task OpenMediaAsync(Guid itemId)
    {
        if (ManagementWriteBusy) return;
        if (!await ConfirmLeaveAsync() || !await PersistManagementAsync()) return;
        _management.Area = MediaManagementArea.Media;
        _management.ActiveFileId = null;
        _management.Open(itemId);
        await HydrateEditingItemsAsync();
        MetadataTabs.SelectedItem = MetadataBasicTab;
        await RefreshEditorAsync();
        UpdateManagementUi();
    }

    private async void ManagementMemberUp_Click(object sender, RoutedEventArgs e) => await MoveMemberAsync(sender, -1);

    private async void ManagementMemberDown_Click(object sender, RoutedEventArgs e) => await MoveMemberAsync(sender, 1);

    /// <summary>Order is the members' numbers, so moving swaps the two numbers.</summary>
    private async Task MoveMemberAsync(object sender, int offset)
    {
        if (sender is not FrameworkElement { DataContext: ManagementMemberRowViewModel row }) return;
        var index = _memberSources.FindIndex(member => member.ItemId == row.Id);
        var other = index + offset;
        if (index < 0 || other < 0 || other >= _memberSources.Count) return;
        var first = _memberSources[index];
        var second = _memberSources[other];
        var firstNumber = second.IndexNumber ?? other + 1;
        var secondNumber = first.IndexNumber ?? index + 1;
        await CommitCollectionChangeAsync(
            [MemberAssignment(first, firstNumber), MemberAssignment(second, secondNumber)],
            string.Format(CultureInfo.CurrentCulture, Text("Management_MemberMovedFormat", "{0} moved"), first.Name));
    }

    private async void ManagementRenumber_Click(object sender, RoutedEventArgs e)
    {
        if (_memberSources.Count == 0) return;
        await CommitCollectionChangeAsync(
            _memberSources.Select((member, index) => MemberAssignment(member, index + 1)).ToArray(),
            string.Format(CultureInfo.CurrentCulture, Text("Management_RenumberedFormat", "{0} items renumbered"), _memberSources.Count));
    }

    private async void ManagementMemberRemove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ManagementMemberRowViewModel row } ||
            _memberSources.FirstOrDefault(member => member.ItemId == row.Id) is not { } member) return;
        await CommitCollectionChangeAsync([new MediaOrganizationAssignment
        {
            ItemId = member.ItemId, ExpectedRevision = member.Revision, ExpectedEvidenceFingerprint = member.EvidenceFingerprint,
            TargetCategory = member.Category, IndexNumber = member.IndexNumber, ParentIndexNumber = member.ParentIndexNumber,
            Resolution = MediaOrganizationResolutionKind.Applied
        }], string.Format(CultureInfo.CurrentCulture, Text("Management_MemberRemovedFormat", "{0} removed from this collection"), member.Name));
    }

    /// <summary>Keeps a member where it is and changes only its number.</summary>
    private static MediaOrganizationAssignment MemberAssignment(MediaOrganizationInboxItem member, int number) => new()
    {
        ItemId = member.ItemId, ExpectedRevision = member.Revision, ExpectedEvidenceFingerprint = member.EvidenceFingerprint,
        TargetCategory = member.Category,
        CollectionTarget = member.CollectionId is { } collection ? new MediaOrganizationTargetRef { ExistingId = collection } : null,
        SeasonTarget = member.SeasonId is { } season ? new MediaOrganizationTargetRef { ExistingId = season } : null,
        IndexNumber = number, ParentIndexNumber = member.ParentIndexNumber, Resolution = MediaOrganizationResolutionKind.Applied
    };

    /// <summary>Previews and commits a grouping change made from the collection editor, then offers undo.</summary>
    private async Task<bool> CommitCollectionChangeAsync(
        IReadOnlyList<MediaOrganizationAssignment> assignments, string done,
        IReadOnlyList<MediaOrganizationDraftTarget>? targets = null)
    {
        if (Services is null || ManagementWriteBusy || assignments.Count == 0) return false;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            var request = new MediaOrganizationPreviewRequest
            {
                Assignments = assignments, DraftTargets = targets ?? [],
                Description = Text("Management_CollectionChangeDescription", "Collection change")
            };
            var preview = await bus.PreviewAsync(request);
            if (preview.Items.FirstOrDefault(item => !item.IsValid) is { } invalid)
            {
                ShowStatus(Text("Management_CollectionChangeFailed", "The collection was not changed"),
                    OrganizationConflictText(invalid.ConflictMessage ?? invalid.ConflictKind.ToString()), InfoBarSeverity.Warning);
                return false;
            }
            var result = await bus.CommitAsync(new MediaOrganizationCommitRequest { PreviewToken = preview.PreviewToken, PreviewRequest = request });
            var operation = result.OperationId;
            ShowMediaNotice(ManagementFilesNotice, done, Text("Management_CollectionChangeBody", "Recorded in History and undo."),
                operation is null ? null : async () =>
                {
                    using var undoScope = Services.CreateScope();
                    var undoBus = undoScope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
                    var undo = await undoBus.PreviewUndoAsync(operation.Value);
                    await undoBus.UndoAsync(new MediaOrganizationUndoRequest
                    {
                        PreviewToken = undo.PreviewToken, OperationId = undo.OperationId, ItemIds = undo.SelectedItemIds,
                        Description = Text("MediaOrganization_UndoDescription", "Undo media organization")
                    });
                });
            return true;
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_CollectionChangeFailed", "The collection was not changed"), error.Message, InfoBarSeverity.Error);
            return false;
        }
        finally
        {
            SetBusy(false);
            await ReloadAfterMediaChangeAsync();
        }
    }

    private async void ManagementAddMember_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCollection is not { } detail || Services is null || XamlRoot is null) return;
        var picked = await PickMediaAsync(Text("Management_AddMemberTitle", "Add to this collection"), CollectionCategory(detail.Kind).Family, multiple: true);
        if (picked.Count == 0) return;
        var season = detail.Kind == MediaCollectionKind.TvSeason;
        var collectionId = season ? _itemCache.GetValueOrDefault(detail.Id)?.Source.CollectionId : detail.Id;
        var next = (_memberSources.Max(member => member.IndexNumber) ?? 0) + 1;
        var assignments = picked.Select((item, index) => new MediaOrganizationAssignment
        {
            ItemId = item.ItemId, ExpectedRevision = item.Revision, ExpectedEvidenceFingerprint = item.EvidenceFingerprint,
            TargetCategory = CollectionCategory(detail.Kind).Category,
            CollectionTarget = collectionId is { } id ? new MediaOrganizationTargetRef { ExistingId = id } : null,
            SeasonTarget = season ? new MediaOrganizationTargetRef { ExistingId = detail.Id } : null,
            IndexNumber = next + index, ParentIndexNumber = season ? detail.IndexNumber : item.ParentIndexNumber,
            Resolution = MediaOrganizationResolutionKind.Applied
        }).ToArray();
        await CommitCollectionChangeAsync(assignments,
            string.Format(CultureInfo.CurrentCulture, Text("Management_MembersAddedFormat", "{0} items added"), assignments.Length));
    }

    private async void ManagementNewSeason_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCollection is not { } detail || Services is null || XamlRoot is null) return;
        var name = new TextBox { Header = Text("MediaOrganization_NewSeasonNameHeader", "Season name") };
        var number = new NumberBox { Header = Text("Management_LabelSeasonNumber", "Season number"), Minimum = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            Value = (_memberCollections.Max(season => season.IndexNumber) ?? 0) + 1 };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = Text("Management_NewSeasonTitle", "New season"),
            Content = new StackPanel { Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"], Children = { name, number } },
            PrimaryButtonText = Text("Management_Create", "Create"), CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        name.Text = string.Format(CultureInfo.CurrentCulture, Text("Management_SeasonNameFormat", "Season {0}"), (int)number.Value);
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(name.Text)) return;
        SetBusy(true);
        try
        {
            using var scope = Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>().CreateAsync(MediaCollectionKind.TvSeason, name.Text.Trim(), null,
                detail.Id, double.IsNaN(number.Value) ? null : (int)number.Value, detail.Revision);
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_CollectionChangeFailed", "The collection was not changed"), error.Message, InfoBarSeverity.Error);
        }
        finally { SetBusy(false); }
        await ReloadAfterMediaChangeAsync();
    }

    /// <summary>
    /// Moves every member into another collection of the same kind, then removes this one. Seasons follow
    /// their numbers: episodes join the target's season with the same number, or a new one.
    /// </summary>
    private async void ManagementMergeCollection_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCollection is not { } detail || Services is null || XamlRoot is null) return;
        var category = CollectionCategory(detail.Kind).Category;
        if (!MediaCollectionPickerDialog.IsSupportedCategory(category)) return;
        MediaCollectionPickerSelection? selection;
        using (var scope = Services.CreateScope())
        {
            var picker = new MediaCollectionPickerDialog(scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>(), category,
                Math.Max(1, detail.ItemCount), canRemove: false) { XamlRoot = XamlRoot };
            selection = await picker.ShowPickerAsync();
        }
        if (selection?.ExistingCollectionId is not { } targetId || targetId == detail.Id ||
            detail.Kind == MediaCollectionKind.TvSeason && selection.ExistingSeasonId == detail.Id)
        {
            if (selection is not null) ShowStatus(Text("Management_MergeNeedsTarget", "Choose another existing collection to merge into"), null, InfoBarSeverity.Warning);
            return;
        }

        var sources = new List<MediaOrganizationInboxItem>();
        var targets = new List<MediaOrganizationDraftTarget>();
        var assignments = new List<MediaOrganizationAssignment>();
        using (var scope = Services.CreateScope())
        {
            var collections = scope.ServiceProvider.GetRequiredService<IMediaCollectionBus>();
            var organization = scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>();
            async Task<List<MediaOrganizationInboxItem>> MembersOf(Guid id)
            {
                var ids = new List<Guid>();
                string? cursor = null;
                do
                {
                    var page = await collections.GetItemsAsync(new MediaCollectionItemsQuery { CollectionId = id, Cursor = cursor, Take = 200 });
                    ids.AddRange(page.Items.Select(item => item.Id));
                    cursor = page.NextCursor;
                } while (cursor is not null);
                var found = new List<MediaOrganizationInboxItem>();
                foreach (var batch in ids.Chunk(PageSize))
                    found.AddRange((await organization.SearchInboxAsync(new MediaOrganizationQuery { ItemIds = batch, IncludeAllPlayable = true, IncludeResolved = true, Take = PageSize })).Items);
                return found;
            }
            sources = await MembersOf(detail.Id);
            if (detail.Kind == MediaCollectionKind.TvSeries)
            {
                var targetSeasons = await LoadChildCollectionsAsync(collections, targetId, CancellationToken.None);
                foreach (var member in sources)
                {
                    var number = member.ParentIndexNumber;
                    var existing = targetSeasons.FirstOrDefault(season => season.IndexNumber == number);
                    var key = $"merge-season-{number?.ToString(CultureInfo.InvariantCulture) ?? "none"}";
                    if (existing is null && targets.All(target => target.DraftKey != key))
                        targets.Add(new MediaOrganizationDraftTarget
                        {
                            DraftKey = key, Kind = MediaCollectionKind.TvSeason, IndexNumber = number,
                            Name = member.SeasonName ?? string.Format(CultureInfo.CurrentCulture, Text("Management_SeasonNameFormat", "Season {0}"), number ?? 1),
                            Parent = new MediaOrganizationTargetRef { ExistingId = targetId }
                        });
                    assignments.Add(new MediaOrganizationAssignment
                    {
                        ItemId = member.ItemId, ExpectedRevision = member.Revision, ExpectedEvidenceFingerprint = member.EvidenceFingerprint,
                        TargetCategory = member.Category, CollectionTarget = new MediaOrganizationTargetRef { ExistingId = targetId },
                        SeasonTarget = existing is not null ? new MediaOrganizationTargetRef { ExistingId = existing.Id } : new MediaOrganizationTargetRef { DraftKey = key },
                        IndexNumber = member.IndexNumber, ParentIndexNumber = number, Resolution = MediaOrganizationResolutionKind.Applied
                    });
                }
            }
            else
            {
                var season = detail.Kind == MediaCollectionKind.TvSeason;
                assignments.AddRange(sources.Select(member => new MediaOrganizationAssignment
                {
                    ItemId = member.ItemId, ExpectedRevision = member.Revision, ExpectedEvidenceFingerprint = member.EvidenceFingerprint,
                    TargetCategory = member.Category, CollectionTarget = new MediaOrganizationTargetRef { ExistingId = targetId },
                    SeasonTarget = season && selection.ExistingSeasonId is { } seasonId ? new MediaOrganizationTargetRef { ExistingId = seasonId } : null,
                    IndexNumber = member.IndexNumber, ParentIndexNumber = member.ParentIndexNumber, Resolution = MediaOrganizationResolutionKind.Applied
                }));
            }
        }
        if (assignments.Count > 0 && !await CommitCollectionChangeAsync(assignments,
                string.Format(CultureInfo.CurrentCulture, Text("Management_MergedFormat", "{0} items moved"), assignments.Count), targets))
            return;
        if (await DeleteCollectionStructureAsync(detail, confirm: false))
            await OpenCollectionAsync(targetId);
    }

    private async void ManagementDeleteCollection_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCollection is not { } detail) return;
        if (await DeleteCollectionStructureAsync(detail, confirm: true))
        {
            _management.View = MediaManagementView.List;
            _management.ActiveItemId = null;
            await LoadCollectionsAsync();
            UpdateManagementUi();
        }
    }

    /// <summary>Deletes only the collection; its media stay in the library and become ungrouped.</summary>
    private async Task<bool> DeleteCollectionStructureAsync(MediaCollectionDetail detail, bool confirm)
    {
        if (Services is null || XamlRoot is null) return false;
        try
        {
            using var scope = Services.CreateScope();
            var lifecycle = scope.ServiceProvider.GetRequiredService<IMediaLifecycleBus>();
            var request = new MediaDeletionRequest { Operation = MediaDeletionOperation.CollectionStructure, Ids = [detail.Id] };
            var preview = await lifecycle.PreviewDeleteAsync(request);
            if (confirm)
            {
                var dialog = new ContentDialog
                {
                    XamlRoot = XamlRoot,
                    Title = string.Format(CultureInfo.CurrentCulture, Text("Management_DeleteCollectionTitle", "Delete \"{0}\"?"), detail.Name),
                    Content = string.Format(CultureInfo.CurrentCulture, Text("Management_DeleteCollectionBody", "Only the collection is deleted. Its {0} media items stay in the library and become ungrouped."), preview.PreservedMediaCount),
                    PrimaryButtonText = Text("Management_DeleteCollectionAction", "Delete collection"),
                    CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"), DefaultButton = ContentDialogButton.Close
                };
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return false;
            }
            await lifecycle.DeleteAsync(request, preview.Token);
            ShowStatus(string.Format(CultureInfo.CurrentCulture, Text("Management_CollectionDeletedFormat", "\"{0}\" deleted"), detail.Name), null, InfoBarSeverity.Success);
            return true;
        }
        catch (Exception error)
        {
            ShowStatus(Text("Management_CollectionChangeFailed", "The collection was not changed"), error.Message, InfoBarSeverity.Error);
            return false;
        }
    }

    /* ---- 选择媒体 ---- */

    /// <summary>A search dialog over media; used to add members and to link a file to media.</summary>
    private async Task<IReadOnlyList<MediaOrganizationInboxItem>> PickMediaAsync(string title, MediaLibraryItemKind family, bool multiple, string? confirm = null)
    {
        if (Services is null || XamlRoot is null) return [];
        var results = new ObservableCollection<MediaOrganizationInboxItem>();
        var list = new ListView
        {
            ItemsSource = results, SelectionMode = multiple ? ListViewSelectionMode.Multiple : ListViewSelectionMode.Single,
            Height = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataCandidateListMaxHeight"], DisplayMemberPath = nameof(MediaOrganizationInboxItem.Name)
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(list, Text("Management_PickMediaResults", "Matching media"));
        var search = new AutoSuggestBox { PlaceholderText = Text("MediaOrganization_SearchPlaceholder", "Search title or path"), QueryIcon = new SymbolIcon(Symbol.Find) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(search, Text("Management_PickMediaSearch", "Search media"));
        async Task SearchAsync()
        {
            using var scope = Services.CreateScope();
            var page = await scope.ServiceProvider.GetRequiredService<IMediaOrganizationBus>().SearchInboxAsync(new MediaOrganizationQuery
            {
                SearchText = string.IsNullOrWhiteSpace(search.Text) ? null : search.Text.Trim(),
                Family = family == MediaLibraryItemKind.Unknown ? null : family, IncludeAllPlayable = true, IncludeResolved = true, Take = 60
            });
            results.Clear();
            foreach (var item in page.Items) results.Add(item);
        }
        search.QuerySubmitted += async (_, _) => await SearchAsync();
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot, Title = title,
            Content = new StackPanel { Spacing = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiSpace12"], MinWidth = (double)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiManagementFlyoutWidth"], Children = { search, list } },
            PrimaryButtonText = confirm ?? Text("Management_PickMediaConfirm", "Add"), CloseButtonText = Text("Metadata_Common_Cancel", "Cancel"),
            DefaultButton = ContentDialogButton.Primary
        };
        await SearchAsync();
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? list.SelectedItems.OfType<MediaOrganizationInboxItem>().ToArray()
            : [];
    }
}

public sealed class ManagementCollectionRowViewModel(
    MediaCollectionSummary collection, string meta, string status, string reason, bool child, bool expandable, bool expanded,
    string expandFormat, string collapseFormat, BitmapImage? thumbnail)
{
    public Guid Id { get; } = collection.Id;
    public MediaCollectionSummary Collection { get; } = collection;
    public string Title { get; } = collection.Name;
    public string Meta { get; } = meta;
    public string Status { get; } = status;
    public string Reason { get; } = reason;
    public BitmapImage? Thumbnail { get; } = thumbnail;
    public Thickness Indent { get; } = child ? (Thickness)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiManagementChildIndent"] : default;
    public Visibility AttentionVisibility => string.IsNullOrEmpty(Status) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ExpanderVisibility => expandable ? Visibility.Visible : Visibility.Collapsed;
    public string ExpanderGlyph => expanded ? "" : "";
    public string ExpanderName => string.Format(CultureInfo.CurrentCulture, expanded ? collapseFormat : expandFormat, Title);
    public string AutomationName => string.Join("; ", new[] { Title, Meta, Status, Reason }.Where(value => !string.IsNullOrEmpty(value)));

    public override string ToString() => AutomationName;
}

public sealed class ManagementMemberRowViewModel(
    Guid id, bool isCollection, int? number, string title, string meta, bool editable, bool canMoveUp, bool canMoveDown,
    string openFormat, string upFormat, string downFormat, string removeFormat)
{
    public Guid Id { get; } = id;
    public bool IsCollection { get; } = isCollection;
    public string NumberText { get; } = number?.ToString(CultureInfo.CurrentCulture) ?? "—";
    public string Title { get; } = title;
    public string Meta { get; } = meta;
    public bool CanMoveUp { get; } = canMoveUp;
    public bool CanMoveDown { get; } = canMoveDown;
    public Visibility ActionsVisibility => editable ? Visibility.Visible : Visibility.Collapsed;
    public string OpenName => string.Format(CultureInfo.CurrentCulture, openFormat, Title);
    public string MoveUpName => string.Format(CultureInfo.CurrentCulture, upFormat, Title);
    public string MoveDownName => string.Format(CultureInfo.CurrentCulture, downFormat, Title);
    public string RemoveName => string.Format(CultureInfo.CurrentCulture, removeFormat, Title);

    public override string ToString() => string.IsNullOrEmpty(Meta) ? $"{NumberText} {Title}" : $"{NumberText} {Title}; {Meta}";
}

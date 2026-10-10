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
using Koukei.UI.Navigation;
using Koukei.UI.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Pages;

public sealed partial class MediaAttentionPage : Page
{
    private readonly ResourceLoader _resourceLoader = new();
    private CancellationTokenSource? _loadCancellation;
    private bool _filtersReady;
    private bool _busy;
    private int _totalCount;
    private string? _nextCursor;
    private string? _loadedSearch;
    private MediaAttentionGroup _loadedGroup;

    public MediaAttentionPage()
    {
        InitializeComponent();
        NavigationCacheMode = NavigationCacheMode.Required;
        InitializeFilters();
    }

    public ObservableCollection<MediaAttentionItemViewModel> Items { get; } = [];

    /// <summary>The loaded items grouped by problem type, as the list shows them.</summary>
    public ObservableCollection<MediaAttentionGroupViewModel> Groups { get; } = [];

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _ = LoadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _loadCancellation?.Cancel();
        base.OnNavigatedFrom(e);
    }

    private void InitializeFilters()
    {
        GroupFilter.ItemsSource = new[]
        {
            new AttentionGroupOption(MediaAttentionGroup.All, Text("MediaAttention_FilterAll", "All issues")),
            new AttentionGroupOption(MediaAttentionGroup.Files, Text("MediaAttention_FilterFiles", "File issues")),
            new AttentionGroupOption(MediaAttentionGroup.Organization, Text("MediaAttention_FilterOrganization", "Classification and grouping"))
        };
        GroupFilter.SelectedIndex = 0;
        _filtersReady = true;
    }

    private async Task LoadAsync(bool more = false)
    {
        if (_busy || App.Services is null || App.DataInitializationException is not null)
        {
            return;
        }

        if (more && _nextCursor is null) return;
        if (!more) _nextCursor = null;

        _loadCancellation?.Cancel();
        _loadCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _loadCancellation = cancellation;
        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
            var group = (GroupFilter.SelectedItem as AttentionGroupOption)?.Group ??
                MediaAttentionGroup.All;
            var search = more ? _loadedSearch : SearchBox.Text;
            if (more) group = _loadedGroup;
            var page = await bus.SearchAsync(new MediaAttentionQuery
            {
                SearchText = search,
                Group = group,
                Take = 60,
                Cursor = more ? _nextCursor : null
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (!more) Items.Clear();
            foreach (var item in page.Items)
            {
                Items.Add(new MediaAttentionItemViewModel(item, Describe(item), GroupName(item.Group)));
            }

            _nextCursor = page.NextCursor;
            _loadedSearch = search;
            _loadedGroup = group;
            _totalCount = page.TotalCount;
            CountTextBlock.Text = page.TotalCount.ToString(CultureInfo.CurrentCulture);
            RebuildGroups();
            EmptyPanel.Visibility = Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            AttentionList.Visibility = Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateActions();
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            ShowStatus(exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            if (ReferenceEquals(_loadCancellation, cancellation))
            {
                SetBusy(false);
            }
        }
    }

    private async Task RetrySelectedAsync()
    {
        if (_busy || App.Services is null)
        {
            return;
        }

        var selected = AttentionList.SelectedItems
            .OfType<MediaAttentionItemViewModel>()
            .ToArray();
        if (selected.Length == 0)
        {
            return;
        }

        SetBusy(true);
        var succeeded = 0;
        var failed = 0;
        foreach (var entry in selected)
        {
            using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
            try
            {
                if (entry.Source.MediaFileId is not { } fileId ||
                    string.IsNullOrWhiteSpace(entry.Source.Path))
                {
                    failed++;
                    continue;
                }

                using var scope = App.Services.CreateScope();
                var attention = scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>();
                var fileBus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
                await attention.RetryProbeAsync([fileId]);
                try
                {
                    var confirmation = await fileBus.ReadProbeConfirmationAsync(fileId);
                    var probed = await MediaLibraryPage.CreateMediaItemAsync(entry.Source.Path);
                    probed.Category = probed.Kind == MediaLibraryItemKind.Audio
                        ? MediaLibraryCategory.OtherAudio
                        : MediaLibraryCategory.OtherVideo;

                    var media = await fileBus.CompleteDiscoveredFileAsync(
                        confirmation,
                        MediaLibraryPage.CreateMediaImportRequest(probed));
                    await scope.ServiceProvider
                        .GetRequiredService<IMediaOrganizationSuggestionCoordinator>()
                        .EnqueueAsync(
                            MediaOrganizationSuggestionTrigger.Import,
                            [media.Id]);
                    succeeded++;
                }
                catch (Exception exception)
                {
                    await fileBus.SetFileProbeStatusAsync(
                        fileId,
                        exception is InvalidDataException
                            ? MediaFileProbeStatus.Unsupported
                            : MediaFileProbeStatus.Failed,
                        exception.Message);
                    throw;
                }
            }
            catch
            {
                failed++;
            }
        }

        SetBusy(false);
        ShowStatus(
            string.Format(
                Text("MediaAttention_RetryResult", "Retried {0}; failed {1}."),
                succeeded,
                failed),
            failed == 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning);
        await LoadAsync();
    }

    private async Task ExcludeSelectedAsync()
    {
        if (_busy || App.Services is null)
        {
            return;
        }

        var ids = AttentionList.SelectedItems
            .OfType<MediaAttentionItemViewModel>()
            .Select(item => item.Source.MediaFileId)
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        if (ids.Length == 0)
        {
            return;
        }

        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<IMediaAttentionBus>()
                .ExcludeFilesAsync(ids);
            ShowStatus(
                string.Format(Text("MediaAttention_ExcludedResult", "Excluded {0} files."), ids.Length),
                InfoBarSeverity.Success);
        }
        catch (Exception exception)
        {
            ShowStatus(exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }

        await LoadAsync();
    }

    private async Task AttachSelectedAsync()
    {
        var selected = AttentionList.SelectedItems
            .OfType<MediaAttentionItemViewModel>()
            .SingleOrDefault();
        if (_busy || App.Services is null || selected?.Source.MediaFileId is not Guid fileId)
        {
            return;
        }

        SetBusy(true);
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            using var scope = App.Services.CreateScope();
            var mediaBus = scope.ServiceProvider.GetRequiredService<IMediaLibraryBus>();
            var fileBus = scope.ServiceProvider.GetRequiredService<IMediaFileBus>();
            var page = await mediaBus.SearchAsync(new MediaLibraryQuery
            {
                Take = 500
            });
            var candidates = page.Items
                .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            if (candidates.Length == 0)
            {
                ShowStatus(
                    Text("MediaAttention_AttachEmpty", "No media in this library can receive the file."),
                    InfoBarSeverity.Warning);
                return;
            }

            var picker = new ListView
            {
                ItemsSource = candidates,
                DisplayMemberPath = nameof(MediaLibraryItem.Name),
                SelectionMode = ListViewSelectionMode.Single,
                MaxHeight = 420,
                MinWidth = 420
            };
            var dialog = new ContentDialog
            {
                Title = Text("MediaAttention_AttachTitle", "Attach to existing media"),
                Content = picker,
                PrimaryButtonText = Text("MediaAttention_AttachConfirm", "Attach"),
                CloseButtonText = Text("Common_Cancel", "Cancel"),
                DefaultButton = ContentDialogButton.Primary,
                IsPrimaryButtonEnabled = false,
                XamlRoot = XamlRoot
            };
            picker.SelectionChanged += (_, _) =>
                dialog.IsPrimaryButtonEnabled = picker.SelectedItem is MediaLibraryItem;
            if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
                picker.SelectedItem is not MediaLibraryItem media)
            {
                return;
            }

            await fileBus.AttachFileAsync(media.Id, fileId, media.Revision);
            ShowStatus(
                string.Format(
                    Text("MediaAttention_AttachedResult", "Attached the file to {0}."),
                    media.Name),
                InfoBarSeverity.Success);
        }
        catch (Exception exception)
        {
            ShowStatus(exception.Message, InfoBarSeverity.Error);
        }
        finally
        {
            SetBusy(false);
        }

        await LoadAsync();
    }

    private void OrganizeSelected()
    {
        var itemIds = AttentionList.SelectedItems
            .OfType<MediaAttentionItemViewModel>()
            .Select(item => item.Source.MediaItemId)
            .OfType<Guid>()
            .Distinct()
            .ToArray();
        if (itemIds.Length == 0)
        {
            return;
        }

        MediaOrganizationWindow.Show(new MediaOrganizationNavigationRoute(itemIds: itemIds));
    }

    private string Describe(MediaAttentionItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Message))
        {
            return item.Message;
        }

        return item.Kind switch
        {
            MediaAttentionKind.UnidentifiedFile => Text("MediaAttention_KindUnidentified", "The file is not linked to media."),
            MediaAttentionKind.ProbeFailed => Text("MediaAttention_KindProbeFailed", "Media probing failed."),
            MediaAttentionKind.UnsupportedFile => Text("MediaAttention_KindUnsupported", "This file format is unsupported."),
            MediaAttentionKind.UnconfirmedCategory => Text("MediaAttention_KindCategory", "Choose a media category."),
            MediaAttentionKind.LowConfidenceSuggestion => Text("MediaAttention_KindLowConfidence", "Review the low-confidence suggestion."),
            MediaAttentionKind.ConflictingSuggestion => Text("MediaAttention_KindConflict", "Conflicting organization evidence needs review."),
            MediaAttentionKind.IncompleteStructure => Text("MediaAttention_KindStructure", "Required series or season information is missing."),
            _ => string.Empty
        };
    }

    private void RebuildGroups()
    {
        Groups.Clear();
        foreach (var group in Items.GroupBy(item => item.Source.Group).OrderBy(group => group.Key))
        {
            Groups.Add(new MediaAttentionGroupViewModel(
                GroupName(group.Key),
                group.Key == MediaAttentionGroup.Files
                    ? Text("MediaAttention_GroupFilesDescription", "Files that could not be read or are no longer where they were.")
                    : Text("MediaAttention_GroupOrganizationDescription", "Media that still needs a category, series or album. It plays, but stays out of series and albums."),
                string.Format(CultureInfo.CurrentCulture, Text("MediaAttention_GroupCountFormat", "{0} items"), group.Count()),
                group.Key == MediaAttentionGroup.Files ? "\uE8B7" : "\uE8EC",
                group));
        }
    }

    private string GroupName(MediaAttentionGroup group) => group switch
    {
        MediaAttentionGroup.Files => Text("MediaAttention_FilterFiles", "File issues"),
        MediaAttentionGroup.Organization => Text("MediaAttention_FilterOrganization", "Classification and grouping"),
        _ => Text("MediaAttention_FilterAll", "All issues")
    };

    private void SetBusy(bool busy)
    {
        _busy = busy;
        LoadingRing.IsActive = busy;
        LoadMoreButton.IsEnabled = !busy && _nextCursor is not null;
        GroupFilter.IsEnabled = !busy;
        SearchBox.IsEnabled = !busy;
        UpdateActions();
    }

    private void UpdateActions()
    {
        var selected = AttentionList.SelectedItems
            .OfType<MediaAttentionItemViewModel>()
            .ToArray();
        RetryButton.IsEnabled = !_busy && selected.Length > 0 &&
            selected.All(item => item.Source.MediaFileId is not null);
        ExcludeButton.IsEnabled = !_busy && selected.Length > 0 &&
            selected.All(item => item.Source.MediaFileId is not null);
        AttachButton.IsEnabled = !_busy && selected.Length == 1 &&
            selected[0].Source.MediaFileId is not null;
        OrganizeButton.IsEnabled = !_busy && selected.Length > 0 &&
            selected.All(item => item.Source.MediaItemId is not null);
        FooterStatusBar.SetSummary(string.Format(
            CultureInfo.CurrentCulture,
            Text(
                selected.Length > 0
                    ? "Common_PageStatus_SummaryWithSelection"
                    : "Common_PageStatus_Summary",
                selected.Length > 0
                    ? "{0} shown / {1} total · {2} selected"
                    : "{0} shown / {1} total"),
            selected.Length > 0
                ? [Items.Count, _totalCount, selected.Length]
                : [Items.Count, _totalCount]));
    }

    private void ShowStatus(string message, InfoBarSeverity severity, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(StatusInfoBar, null, message, severity, operation: operation);
    }

    private string Text(string key, string fallback)
    {
        var value = _resourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }

    private void GroupFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_filtersReady)
        {
            _ = LoadAsync();
        }
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args) =>
        _ = LoadAsync();

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => _ = LoadAsync();
    private void LoadMoreButton_Click(object sender, RoutedEventArgs e) => _ = LoadAsync(more: true);

    private void AttentionList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        UpdateActions();

    private void RetryButton_Click(object sender, RoutedEventArgs e) => _ = RetrySelectedAsync();

    private void ExcludeButton_Click(object sender, RoutedEventArgs e) => _ = ExcludeSelectedAsync();

    private void AttachButton_Click(object sender, RoutedEventArgs e) => _ = AttachSelectedAsync();

    private void OrganizeButton_Click(object sender, RoutedEventArgs e) => OrganizeSelected();
}

public sealed record AttentionGroupOption(MediaAttentionGroup Group, string Name);

/// <summary>One problem type in the 需处理 list and its items.</summary>
public sealed class MediaAttentionGroupViewModel(
    string name,
    string description,
    string countText,
    string glyph,
    IEnumerable<MediaAttentionItemViewModel> items) : List<MediaAttentionItemViewModel>(items)
{
    public string Name { get; } = name;

    public string Description { get; } = description;

    public string CountText { get; } = countText;

    public string Glyph { get; } = glyph;

    public string Header => $"{Name}, {CountText}";
}

public sealed class MediaAttentionItemViewModel(
    MediaAttentionItem source,
    string description,
    string groupName)
{
    public MediaAttentionItem Source { get; } = source;

    public string Title => Source.Title;

    public string? Path => Source.Path;

    public string Description { get; } = description;

    public string GroupName { get; } = groupName;

    public string Glyph => Source.Group switch
    {
        MediaAttentionGroup.Files => "\uE8B7",
        MediaAttentionGroup.Organization => "\uE9D9",
        _ => "\uE7BA"
    };
}

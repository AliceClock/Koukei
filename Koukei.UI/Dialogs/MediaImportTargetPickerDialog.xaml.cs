using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

internal enum MediaImportTargetPickerMode
{
    Version,
    RelatedOwner
}

internal sealed record MediaImportTargetSelection(Guid Id, string Name);

internal sealed partial class MediaImportTargetPickerDialog : ContentDialog
{
    private readonly ObservableCollection<MediaImportTargetOption> _items = [];
    private readonly MediaImportTargetPickerMode _mode;
    private readonly MediaLibraryItemKind _family;
    private readonly MediaLibraryCategory? _category;
    private readonly ResourceLoader _resources = new();
    private CancellationTokenSource? _searchCancellation;
    private int _generation;
    private string? _mediaCursor;
    private string? _seasonCursor;
    private bool _busy;
    private bool _retryAppend;

    internal MediaImportTargetPickerDialog(
        MediaImportTargetPickerMode mode,
        MediaLibraryItemKind family,
        MediaLibraryCategory? category = null)
    {
        _mode = mode;
        _family = family;
        _category = category;
        InitializeComponent();
        TargetList.ItemsSource = _items;
        Title = GetString(
            mode == MediaImportTargetPickerMode.Version
                ? "MediaImportTargetPicker_VersionTitle"
                : "MediaImportTargetPicker_RelatedTitle",
            mode == MediaImportTargetPickerMode.Version ? "Choose version target" : "Choose related-video owner");
        PrimaryButtonText = GetString("MediaImportTargetPicker_Select", "Select");
        CloseButtonText = GetString("Common_CancelButton/Content", "Cancel");
        IsPrimaryButtonEnabled = false;
        Opened += Dialog_Opened;
        Closed += Dialog_Closed;
    }

    internal MediaImportTargetSelection? Selection { get; private set; }

    private void Dialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args) => _ = SearchAsync();

    private void Dialog_Closed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        ++_generation;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = null;
        Opened -= Dialog_Opened;
        Closed -= Dialog_Closed;
    }

    private async void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        await SearchAsync();
    }

    private async void More_Click(object sender, RoutedEventArgs e) => await SearchAsync(true);
    private async void Retry_Click(object sender, RoutedEventArgs e) => await SearchAsync(_retryAppend);

    private async Task SearchAsync(bool append = false)
    {
        if (append && (_busy || _mediaCursor is null && _seasonCursor is null)) return;
        _searchCancellation?.Cancel();
        _searchCancellation?.Dispose();
        _searchCancellation = new CancellationTokenSource();
        var cancellationToken = _searchCancellation.Token;
        var generation = ++_generation;
        _busy = true;
        _retryAppend = append;
        More.IsEnabled = false;
        Retry.Visibility = Visibility.Collapsed;
        LoadError.IsOpen = false;
        if (!append)
        {
            _mediaCursor = _seasonCursor = null;
            _items.Clear();
            More.Visibility = Visibility.Collapsed;
            IsPrimaryButtonEnabled = false;
        }
        LoadingRing.IsActive = true;
        LoadingRing.Visibility = Visibility.Visible;
        EmptyState.Visibility = Visibility.Collapsed;
        try
        {
            using var scope = App.Services.CreateScope();
            var searchText = string.IsNullOrWhiteSpace(SearchBox.Text) ? null : SearchBox.Text.Trim();
            var options = _mode == MediaImportTargetPickerMode.Version
                ? await LoadVersionTargetsAsync(scope.ServiceProvider, searchText, cancellationToken)
                : await LoadRelatedTargetsAsync(scope.ServiceProvider, searchText, append, cancellationToken);
            if (generation != _generation || cancellationToken.IsCancellationRequested) return;
            foreach (var option in options.Items)
                if (!_items.Any(existing => existing.Id == option.Id)) _items.Add(option);
            _mediaCursor = options.MediaCursor;
            _seasonCursor = options.SeasonCursor;
            More.Visibility = _mediaCursor is not null || _seasonCursor is not null ? Visibility.Visible : Visibility.Collapsed;
            EmptyState.Visibility = _items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (generation != _generation) return;
            LoadError.Message = exception.Message;
            LoadError.IsOpen = true;
            Retry.Visibility = Visibility.Visible;
        }
        finally
        {
            if (generation == _generation)
            {
                _busy = false;
                More.IsEnabled = true;
                LoadingRing.IsActive = false;
                LoadingRing.Visibility = Visibility.Collapsed;
            }
        }
    }

    private sealed record TargetPage(MediaImportTargetOption[] Items, string? MediaCursor, string? SeasonCursor);

    private async Task<TargetPage> LoadVersionTargetsAsync(
        IServiceProvider services,
        string? searchText,
        CancellationToken cancellationToken)
    {
        var page = await services.GetRequiredService<IMediaLibraryBus>().SearchAsync(
            new MediaLibraryQuery
            {
                SearchText = searchText,
                Kind = _family,
                Category = _category,
                PlayableOnly = true,
                SortField = MediaLibrarySortField.Name,
                SortDirection = SortDirection.Ascending,
                Cursor = _mediaCursor,
                Take = 60
            }, cancellationToken);
        return new(page.Items.Select(item => new MediaImportTargetOption(
            item.Id,
            item.Name,
            item.Category.ToString(),
            item.Kind == MediaLibraryItemKind.Video ? "\uE714" : "\uE8D6")).ToArray(), page.NextCursor, null);
    }

    private async Task<TargetPage> LoadRelatedTargetsAsync(
        IServiceProvider services,
        string? searchText,
        bool append,
        CancellationToken cancellationToken)
    {
        var moviesTask = append && _mediaCursor is null ? null : services.GetRequiredService<IMediaLibraryBus>().SearchAsync(
            new MediaLibraryQuery
            {
                SearchText = searchText,
                Kind = MediaLibraryItemKind.Video,
                Category = MediaLibraryCategory.Movie,
                PlayableOnly = true,
                SortField = MediaLibrarySortField.Name,
                SortDirection = SortDirection.Ascending,
                Cursor = _mediaCursor,
                Take = 60
            }, cancellationToken);
        var seasonsTask = append && _seasonCursor is null ? null : services.GetRequiredService<IMediaCollectionBus>().SearchAsync(
            new MediaCollectionQuery
            {
                SearchText = searchText,
                Kind = MediaCollectionKind.TvSeason,
                Cursor = _seasonCursor,
                Take = 60
            }, cancellationToken);
        await Task.WhenAll(new Task?[] { moviesTask, seasonsTask }.OfType<Task>());
        var movies = moviesTask is null ? [] : moviesTask.Result.Items.Select(item => new MediaImportTargetOption(
                item.Id, item.Name, GetString("MediaImportTargetPicker_Movie", "Movie"), "\uE8B2"))
            .ToArray();
        var seasons = seasonsTask is null ? [] : seasonsTask.Result.Items.Select(item => new MediaImportTargetOption(
                item.Id, item.Name, GetString("MediaImportTargetPicker_Season", "Season"), "\uE8B2")).ToArray();
        return new(movies.Concat(seasons)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray(), moviesTask?.Result.NextCursor, seasonsTask?.Result.NextCursor);
    }

    private void TargetList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        IsPrimaryButtonEnabled = TargetList.SelectedItem is MediaImportTargetOption;

    private void TargetList_ItemClick(object sender, ItemClickEventArgs e)
    {
        TargetList.SelectedItem = e.ClickedItem;
    }

    private void Dialog_PrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (TargetList.SelectedItem is not MediaImportTargetOption option)
        {
            args.Cancel = true;
            return;
        }
        Selection = new MediaImportTargetSelection(option.Id, option.Name);
    }

    private string GetString(string key, string fallback)
    {
        try
        {
            var value = _resources.GetString(key);
            return string.IsNullOrWhiteSpace(value) ? fallback : value;
        }
        catch
        {
            return fallback;
        }
    }
}

internal sealed record MediaImportTargetOption(Guid Id, string Name, string Description, string Glyph);

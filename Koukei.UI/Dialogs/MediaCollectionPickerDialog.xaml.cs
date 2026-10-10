using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Koukei.UI.Dialogs;

public enum MediaCollectionPickerChoiceKind
{
    None,
    Existing,
    CreateNew
}

public sealed record MediaCollectionPickerChoice(
    MediaCollectionPickerChoiceKind ChoiceKind,
    string DisplayName,
    Guid? Id = null, long Revision = 0);

public sealed record MediaCollectionPickerSelection(
    bool RemoveFromCollection,
    MediaLibraryCategory Category,
    Guid? ExistingCollectionId,
    string? NewCollectionName,
    Guid? ExistingSeasonId = null,
    string? NewSeasonName = null,
    int? NewSeasonNumber = null)
{
    public IReadOnlyDictionary<Guid, long> ExpectedRevisions { get; init; } = new Dictionary<Guid, long>();
    public bool CreatesCollection => !string.IsNullOrWhiteSpace(NewCollectionName);

    public bool CreatesSeason => !string.IsNullOrWhiteSpace(NewSeasonName);
}

public sealed partial class MediaCollectionPickerDialog : ContentDialog
{
    private const int CollectionPageSize = 200;
    private static readonly ResourceLoader ResourceLoader = new();
    private readonly IMediaCollectionBus _collections;
    private readonly MediaLibraryCategory _category;
    private readonly int _itemCount;
    private readonly Guid? _preferredCollectionId;
    private readonly Guid? _preferredSeasonId;
    private readonly bool _canRemove;
    private readonly bool _hasMixedMembership;
    private IReadOnlyList<MediaCollectionSummary> _seasons = [];
    private bool _isInitializing;

    public MediaCollectionPickerDialog(
        IMediaCollectionBus collections,
        MediaLibraryCategory category,
        int itemCount,
        Guid? preferredCollectionId = null,
        Guid? preferredSeasonId = null,
        bool canRemove = true,
        bool hasMixedMembership = false)
    {
        ArgumentNullException.ThrowIfNull(collections);
        if (!IsSupportedCategory(category))
        {
            throw new ArgumentOutOfRangeException(
                nameof(category),
                category,
                "The media category cannot be assigned to a collection.");
        }

        _collections = collections;
        _category = category;
        _itemCount = Math.Max(1, itemCount);
        _preferredCollectionId = preferredCollectionId;
        _preferredSeasonId = preferredSeasonId;
        _canRemove = canRemove;
        _hasMixedMembership = hasMixedMembership;

        InitializeComponent();
        Resources["ContentDialogMinWidth"] = 540d;
        Resources["ContentDialogMaxWidth"] = 620d;
        Resources["ContentDialogMaxHeight"] = 680d;

        var collectionType = GetCollectionTypeName(category);
        Title = string.Format(
            GetText("MediaStructurePicker_TitleFormat", "Change {0}"),
            collectionType);
        DescriptionTextBlock.Text = string.Format(
            GetText(
                "MediaCollectionPicker_Description",
                "Choose or create the {0} these {1} media item(s) belong to."),
            collectionType,
            _itemCount);
        AssignRadioButton.Content = string.Format(
            GetText("MediaStructurePicker_AssignFormat", "Assign {0}"),
            collectionType);
        RemoveRadioButton.Content = string.Format(
            GetText("MediaStructurePicker_RemoveFormat", "Clear current {0} assignment"),
            collectionType);
        RemoveRadioButton.Visibility = _canRemove
            ? Visibility.Visible
            : Visibility.Collapsed;
        if (_hasMixedMembership)
        {
            StatusInfoBar.Title = GetText(
                "MediaStructurePicker_MixedMembershipTitle",
                "Different current groupings");
            StatusInfoBar.Message = GetText(
                "MediaStructurePicker_MixedMembershipMessage",
                "The selected items currently belong to different groups. Applying a choice will move all of them to the same group.");
            StatusInfoBar.IsOpen = true;
        }
        CollectionPicker.Header = collectionType;
        CollectionPicker.PlaceholderText = string.Format(
            GetText(
                "MediaCollectionPicker_CollectionPlaceholder",
                "Choose a {0}"),
            collectionType);
        NewCollectionNameTextBox.Header = string.Format(
            GetText(
                "MediaStructurePicker_NewNameFormat",
                "New {0} name"),
            collectionType);

        var isTvEpisode = category == MediaLibraryCategory.TvEpisode;
        BasicCollectionPanel.Visibility = isTvEpisode
            ? Visibility.Collapsed
            : Visibility.Visible;
        TvCollectionPanel.Visibility = isTvEpisode
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public MediaCollectionPickerSelection? Selection { get; private set; }

    public async Task<MediaCollectionPickerSelection?> ShowPickerAsync(
        CancellationToken cancellationToken = default)
    {
        await LoadChoicesAsync(cancellationToken);
        return await ShowAsync() == ContentDialogResult.Primary
            ? Selection
            : null;
    }

    public static bool IsSupportedCategory(MediaLibraryCategory category) => category is
        MediaLibraryCategory.Music or
        MediaLibraryCategory.AudioBook or
        MediaLibraryCategory.RadioEpisode or
        MediaLibraryCategory.Movie or
        MediaLibraryCategory.TvEpisode;

    private async Task LoadChoicesAsync(CancellationToken cancellationToken)
    {
        _isInitializing = true;
        try
        {
            if (_category == MediaLibraryCategory.TvEpisode)
            {
                // MediaCollectionBus and its EF Core DbContext are scoped services.
                // Keep these queries sequential: a DbContext cannot execute two
                // database operations concurrently.
                var series = await LoadAllAsync(
                    MediaCollectionKind.TvSeries,
                    parentCollectionId: null,
                    cancellationToken);
                _seasons = await LoadAllAsync(
                    MediaCollectionKind.TvSeason,
                    parentCollectionId: null,
                    cancellationToken);
                var seriesChoices = CreateCollectionChoices(
                    series,
                    GetCollectionTypeName(_category));
                SeriesPicker.ItemsSource = seriesChoices;
                SeriesPicker.SelectedItem = FindPreferredChoice(
                    seriesChoices,
                    _preferredCollectionId);
                RefreshSeasonChoices();
                if (_preferredSeasonId is not null &&
                    SeasonPicker.ItemsSource is IEnumerable<MediaCollectionPickerChoice> seasonChoices)
                {
                    SeasonPicker.SelectedItem = FindPreferredChoice(
                        seasonChoices,
                        _preferredSeasonId,
                        MediaCollectionPickerChoiceKind.None);
                }
                else if (_hasMixedMembership && _preferredCollectionId is not null)
                {
                    // A shared series with different current seasons must not
                    // silently default to "no season". Require an explicit choice.
                    SeasonPicker.SelectedItem = null;
                }
            }
            else
            {
                var collectionType = GetCollectionTypeName(_category);
                var collections = await LoadAllAsync(
                    GetCollectionKind(_category),
                    parentCollectionId: null,
                    cancellationToken);
                var collectionChoices = CreateCollectionChoices(
                    collections,
                    collectionType);
                CollectionPicker.ItemsSource = collectionChoices;
                CollectionPicker.SelectedItem = FindPreferredChoice(
                    collectionChoices,
                    _preferredCollectionId);
            }
        }
        finally
        {
            _isInitializing = false;
            UpdateVisualState();
        }
    }

    private async Task<IReadOnlyList<MediaCollectionSummary>> LoadAllAsync(
        MediaCollectionKind kind,
        Guid? parentCollectionId,
        CancellationToken cancellationToken)
    {
        var items = new List<MediaCollectionSummary>();
        string? cursor = null;
        while (true)
        {
            var page = await _collections.SearchAsync(new MediaCollectionQuery
            {
                Kind = kind,
                ParentCollectionId = parentCollectionId,
                SortField = MediaLibrarySortField.SortName,
                SortDirection = SortDirection.Ascending,
                Cursor = cursor,
                Take = CollectionPageSize
            }, cancellationToken);
            items.AddRange(page.Items);
            cursor = page.NextCursor;

            if (page.Items.Count == 0 || cursor is null)
            {
                return items;
            }
        }
    }

    private IReadOnlyList<MediaCollectionPickerChoice> CreateCollectionChoices(
        IReadOnlyList<MediaCollectionSummary> collections,
        string collectionType)
    {
        var choices = collections
            .Select(collection => new MediaCollectionPickerChoice(
                MediaCollectionPickerChoiceKind.Existing,
                collection.Name,
                collection.Id, collection.Revision))
            .ToList();
        choices.Add(new MediaCollectionPickerChoice(
            MediaCollectionPickerChoiceKind.CreateNew,
            string.Format(
                GetText(
                    "MediaCollectionPicker_CreateNewFormat",
                    "Create new {0}…"),
                collectionType)));
        return choices;
    }

    private static MediaCollectionPickerChoice FindPreferredChoice(
        IEnumerable<MediaCollectionPickerChoice> choices,
        Guid? preferredId,
        MediaCollectionPickerChoiceKind fallbackKind =
            MediaCollectionPickerChoiceKind.CreateNew)
    {
        var choiceList = choices as IReadOnlyList<MediaCollectionPickerChoice> ??
            choices.ToList();
        return choiceList.FirstOrDefault(choice =>
                preferredId is not null && choice.Id == preferredId) ??
            choiceList.First(choice => choice.ChoiceKind == fallbackKind);
    }

    private void RefreshSeasonChoices()
    {
        var choices = new List<MediaCollectionPickerChoice>
        {
            new(
                MediaCollectionPickerChoiceKind.None,
                GetText(
                    "MediaCollectionPicker_NoSeason",
                    "Do not assign a season"))
        };

        if (SeriesPicker.SelectedItem is MediaCollectionPickerChoice
            {
                ChoiceKind: MediaCollectionPickerChoiceKind.Existing,
                Id: { } seriesId
            })
        {
            choices.AddRange(_seasons
                .Where(season => season.ParentCollectionId == seriesId)
                .OrderBy(season => season.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(season => new MediaCollectionPickerChoice(
                    MediaCollectionPickerChoiceKind.Existing,
                    season.Name,
                    season.Id, season.Revision)));
        }

        choices.Add(new MediaCollectionPickerChoice(
            MediaCollectionPickerChoiceKind.CreateNew,
            string.Format(
                GetText(
                    "MediaCollectionPicker_CreateNewFormat",
                    "Create new {0}…"),
                GetText("MediaCollection_Season", "season"))));
        SeasonPicker.ItemsSource = choices;
        SeasonPicker.SelectedItem = FindPreferredChoice(
            choices,
            null,
            MediaCollectionPickerChoiceKind.None);
    }

    private void ActionRadioButtons_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) => UpdateVisualState();

    private void CollectionPicker_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) => UpdateVisualState();

    private void SeriesPicker_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e)
    {
        if (!_isInitializing)
        {
            _isInitializing = true;
            try
            {
                RefreshSeasonChoices();
            }
            finally
            {
                _isInitializing = false;
            }
        }

        UpdateVisualState();
    }

    private void SeasonPicker_SelectionChanged(
        object sender,
        SelectionChangedEventArgs e) => UpdateVisualState();

    private void NameTextBox_TextChanged(
        object sender,
        TextChangedEventArgs e) => UpdateVisualState();

    private void NewSeasonNumberBox_ValueChanged(
        NumberBox sender,
        NumberBoxValueChangedEventArgs args) => UpdateVisualState();

    private void UpdateVisualState()
    {
        if (_isInitializing || AssignRadioButton is null)
        {
            return;
        }

        var isAssigning = AssignRadioButton.IsChecked == true;
        BasicCollectionPanel.IsHitTestVisible = isAssigning;
        BasicCollectionPanel.Opacity = isAssigning ? 1 : 0.55;
        TvCollectionPanel.IsHitTestVisible = isAssigning;
        TvCollectionPanel.Opacity = isAssigning ? 1 : 0.55;

        if (_category == MediaLibraryCategory.TvEpisode)
        {
            var seriesChoice = SeriesPicker.SelectedItem as MediaCollectionPickerChoice;
            NewSeriesNameTextBox.Visibility = isAssigning &&
                seriesChoice?.ChoiceKind == MediaCollectionPickerChoiceKind.CreateNew
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            var seasonChoice = SeasonPicker.SelectedItem as MediaCollectionPickerChoice;
            NewSeasonPanel.Visibility = isAssigning &&
                seasonChoice?.ChoiceKind == MediaCollectionPickerChoiceKind.CreateNew
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }
        else
        {
            var collectionChoice = CollectionPicker.SelectedItem as MediaCollectionPickerChoice;
            NewCollectionNameTextBox.Visibility = isAssigning &&
                collectionChoice?.ChoiceKind == MediaCollectionPickerChoiceKind.CreateNew
                    ? Visibility.Visible
                    : Visibility.Collapsed;
        }

        IsPrimaryButtonEnabled = IsSelectionValid();
    }

    private bool IsSelectionValid()
    {
        if (RemoveRadioButton.IsChecked == true)
        {
            return true;
        }

        if (AssignRadioButton.IsChecked != true)
        {
            return false;
        }

        if (_category != MediaLibraryCategory.TvEpisode)
        {
            return IsChoiceValid(
                CollectionPicker.SelectedItem as MediaCollectionPickerChoice,
                NewCollectionNameTextBox.Text);
        }

        if (!IsChoiceValid(
                SeriesPicker.SelectedItem as MediaCollectionPickerChoice,
                NewSeriesNameTextBox.Text) ||
            SeasonPicker.SelectedItem is not MediaCollectionPickerChoice seasonChoice)
        {
            return false;
        }

        if (seasonChoice.ChoiceKind != MediaCollectionPickerChoiceKind.CreateNew)
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(NewSeasonNameTextBox.Text) &&
            IsValidSeasonNumber(NewSeasonNumberBox.Value);
    }

    private static bool IsChoiceValid(
        MediaCollectionPickerChoice? choice,
        string newName) => choice?.ChoiceKind switch
        {
            MediaCollectionPickerChoiceKind.Existing => choice.Id is not null,
            MediaCollectionPickerChoiceKind.CreateNew =>
                !string.IsNullOrWhiteSpace(newName),
            _ => false
        };

    private static bool IsValidSeasonNumber(double value) =>
        double.IsNaN(value) ||
        (value >= 0 && value <= 9999 && value == Math.Truncate(value));

    private void ContentDialog_PrimaryButtonClick(
        ContentDialog sender,
        ContentDialogButtonClickEventArgs args)
    {
        if (!IsSelectionValid())
        {
            args.Cancel = true;
            return;
        }

        if (RemoveRadioButton.IsChecked == true)
        {
            Selection = new MediaCollectionPickerSelection(
                RemoveFromCollection: true,
                _category,
                ExistingCollectionId: null,
                NewCollectionName: null);
            return;
        }

        var collectionChoice = _category == MediaLibraryCategory.TvEpisode
            ? (MediaCollectionPickerChoice)SeriesPicker.SelectedItem
            : (MediaCollectionPickerChoice)CollectionPicker.SelectedItem;
        var newCollectionName = collectionChoice.ChoiceKind ==
            MediaCollectionPickerChoiceKind.CreateNew
                ? GetNormalizedText(_category == MediaLibraryCategory.TvEpisode
                    ? NewSeriesNameTextBox.Text
                    : NewCollectionNameTextBox.Text)
                : null;

        if (_category != MediaLibraryCategory.TvEpisode)
        {
            Selection = new MediaCollectionPickerSelection(
                RemoveFromCollection: false,
                _category,
                collectionChoice.Id,
                newCollectionName)
            { ExpectedRevisions = VersionMap(collectionChoice) };
            return;
        }

        var seasonChoice = (MediaCollectionPickerChoice)SeasonPicker.SelectedItem;
        Selection = new MediaCollectionPickerSelection(
            RemoveFromCollection: false,
            _category,
            collectionChoice.Id,
            newCollectionName,
            ExistingSeasonId: seasonChoice.ChoiceKind ==
                MediaCollectionPickerChoiceKind.Existing
                    ? seasonChoice.Id
                    : null,
            NewSeasonName: seasonChoice.ChoiceKind ==
                MediaCollectionPickerChoiceKind.CreateNew
                    ? GetNormalizedText(NewSeasonNameTextBox.Text)
                    : null,
            NewSeasonNumber: seasonChoice.ChoiceKind ==
                MediaCollectionPickerChoiceKind.CreateNew &&
                !double.IsNaN(NewSeasonNumberBox.Value)
                    ? (int)NewSeasonNumberBox.Value
                    : null)
        { ExpectedRevisions = VersionMap(collectionChoice, seasonChoice) };
    }

    private static IReadOnlyDictionary<Guid, long> VersionMap(params MediaCollectionPickerChoice[] choices) =>
        choices.Where(x => x.Id.HasValue).ToDictionary(x => x.Id!.Value, x => x.Revision);

    private static string? GetNormalizedText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static MediaCollectionKind GetCollectionKind(
        MediaLibraryCategory category) => category switch
        {
            MediaLibraryCategory.Music => MediaCollectionKind.MusicAlbum,
            MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries,
            MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio,
            MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries,
            MediaLibraryCategory.TvEpisode => MediaCollectionKind.TvSeries,
            _ => MediaCollectionKind.Unknown
        };

    private static string GetCollectionTypeName(
        MediaLibraryCategory category) => category switch
        {
            MediaLibraryCategory.Music => GetText(
                "MediaCollection_Album",
                "album"),
            MediaLibraryCategory.AudioBook => GetText(
                "MediaCollection_AudioBookSeriesSingle",
                "audiobook series"),
            MediaLibraryCategory.RadioEpisode => GetText(
                "MediaCollection_RadioShow",
                "radio show"),
            MediaLibraryCategory.Movie => GetText(
                "MediaCollection_MovieSeriesSingle",
                "movie series"),
            MediaLibraryCategory.TvEpisode => GetText(
                "MediaCollection_TvSeriesSingle",
                "TV series"),
            _ => GetText("MediaCollection_Collections", "collection")
        };

    private static string GetText(string key, string fallback)
    {
        var value = ResourceLoader.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}

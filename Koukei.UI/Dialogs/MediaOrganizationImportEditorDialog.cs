using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Koukei.UI.Dialogs;

/// <summary>
/// Edits the classification and structural assignment of a probed import batch
/// before any database row is created. The caller must preview the returned
/// request again and explicitly confirm that final diff before committing it.
/// </summary>
internal sealed class MediaOrganizationImportEditorDialog
{
    private readonly Func<string, string, string> _text;
    private readonly MediaOrganizationImportPreviewRequest _source;
    private readonly IReadOnlyList<MediaOrganizationTarget> _targets;
    private readonly Dictionary<string, MediaOrganizationDraftTarget> _sourceDrafts;
    private readonly List<ImportEditorItem> _items;
    private readonly ListView _itemList = new();
    private readonly ComboBox _suggestionEditor = new();
    private readonly ComboBox _categoryEditor = new();
    private readonly ComboBox _collectionEditor = new();
    private readonly TextBox _newCollectionNameEditor = new();
    private readonly ComboBox _seasonEditor = new();
    private readonly TextBox _newSeasonNameEditor = new();
    private readonly NumberBox _newSeasonNumberEditor = new();
    private readonly NumberBox _indexEditor = new();
    private readonly NumberBox _parentIndexEditor = new();
    private bool _updating;

    private MediaOrganizationImportEditorDialog(
        Func<string, string, string> text,
        MediaOrganizationImportPreviewRequest source,
        IReadOnlyDictionary<Guid, string> itemNames,
        IReadOnlyDictionary<Guid, IReadOnlyList<MediaOrganizationSuggestion>> suggestions,
        IReadOnlyList<MediaOrganizationTarget> targets)
    {
        _text = text;
        _source = source;
        _targets = targets;
        _sourceDrafts = source.Organization.DraftTargets.ToDictionary(
            value => value.DraftKey,
            StringComparer.Ordinal);
        var assignments = source.Organization.Assignments.ToDictionary(value => value.ItemId);
        _items = source.Items.Select(item => new ImportEditorItem(
                item,
                itemNames.GetValueOrDefault(item.ItemId, item.Item.Media.Name),
                assignments[item.ItemId],
                ResolveDraft(assignments[item.ItemId].CollectionTarget),
                ResolveDraft(assignments[item.ItemId].SeasonTarget),
                suggestions.GetValueOrDefault(item.ItemId, [])))
            .ToList();

        ConfigureControls();
    }

    public static async Task<MediaOrganizationImportPreviewRequest?> ShowAsync(
        XamlRoot xamlRoot,
        Func<string, string, string> text,
        MediaOrganizationImportPreviewRequest source,
        IReadOnlyDictionary<Guid, string> itemNames,
        IReadOnlyDictionary<Guid, IReadOnlyList<MediaOrganizationSuggestion>> suggestions,
        IReadOnlyList<MediaOrganizationTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(xamlRoot);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(source);
        var editor = new MediaOrganizationImportEditorDialog(
            text,
            source,
            itemNames,
            suggestions,
            targets);
        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            Title = text(
                "MediaOrganization_ImportEditorTitle",
                "Organize imported media"),
            Content = editor.CreateContent(),
            PrimaryButtonText = text(
                "MediaOrganization_ImportReviewChanges",
                "Review changes"),
            CloseButtonText = text("MediaCollection_CancelAction", "Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            IsPrimaryButtonEnabled = editor._items.Count > 0
        };
        AutomationProperties.SetAutomationId(dialog, "MediaOrganizationImportEditor");
        return await dialog.ShowAsync() == ContentDialogResult.Primary
            ? editor.BuildRequest()
            : null;
    }

    private MediaOrganizationDraftTarget? ResolveDraft(MediaOrganizationTargetRef? target) =>
        target?.DraftKey is { } key ? _sourceDrafts.GetValueOrDefault(key) : null;

    private void ConfigureControls()
    {
        _itemList.ItemsSource = _items;
        _itemList.DisplayMemberPath = nameof(ImportEditorItem.DisplayName);
        _itemList.SelectionMode = ListViewSelectionMode.Single;
        _itemList.MinWidth = 250;
        _itemList.MaxWidth = 340;
        _itemList.MaxHeight = 520;
        _itemList.SelectionChanged += (_, _) => LoadSelectedItem();
        AutomationProperties.SetAutomationId(_itemList, "MediaOrganizationImportItems");

        ConfigureCombo(_suggestionEditor, "MediaOrganizationImportSuggestionEditor");
        ConfigureCombo(_categoryEditor, "MediaOrganizationImportCategoryEditor");
        ConfigureCombo(_collectionEditor, "MediaOrganizationImportCollectionEditor");
        ConfigureCombo(_seasonEditor, "MediaOrganizationImportSeasonEditor");
        ConfigureTextBox(_newCollectionNameEditor, "MediaOrganizationImportNewCollectionName");
        ConfigureTextBox(_newSeasonNameEditor, "MediaOrganizationImportNewSeasonName");
        ConfigureNumberBox(_newSeasonNumberEditor, "MediaOrganizationImportNewSeasonNumber");
        ConfigureNumberBox(_indexEditor, "MediaOrganizationImportIndexNumber");
        ConfigureNumberBox(_parentIndexEditor, "MediaOrganizationImportParentIndexNumber");

        _suggestionEditor.SelectionChanged += (_, _) => ApplySelectedSuggestion();
        _categoryEditor.SelectionChanged += (_, _) => ApplyCategory();
        _collectionEditor.SelectionChanged += (_, _) => ApplyCollection();
        _seasonEditor.SelectionChanged += (_, _) => ApplySeason();
        _newCollectionNameEditor.TextChanged += (_, _) => ApplyNewCollectionName();
        _newSeasonNameEditor.TextChanged += (_, _) => ApplyNewSeasonName();
        _newSeasonNumberEditor.ValueChanged += (_, args) =>
        {
            if (!_updating && SelectedItem is { } item)
            {
                item.SeasonIndexNumber = ToNullableInt(args.NewValue);
            }
        };
        _indexEditor.ValueChanged += (_, args) =>
        {
            if (!_updating && SelectedItem is { } item)
            {
                item.IndexNumber = ToNullableInt(args.NewValue);
            }
        };
        _parentIndexEditor.ValueChanged += (_, args) =>
        {
            if (!_updating && SelectedItem is { } item)
            {
                item.ParentIndexNumber = ToNullableInt(args.NewValue);
            }
        };

        if (_items.Count > 0)
        {
            _itemList.SelectedIndex = 0;
        }
    }

    private FrameworkElement CreateContent()
    {
        var grid = new Grid
        {
            MinWidth = 850,
            MaxWidth = 1120,
            MaxHeight = 620,
            ColumnSpacing = 20
        };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(_itemList);

        var editor = new StackPanel { Spacing = 8 };
        editor.Children.Add(new TextBlock
        {
            Text = _text(
                "MediaOrganization_ImportEditorDescription",
                "Choose a suggestion or edit the category, group, season and numbering. Nothing is saved until the next review is confirmed."),
            TextWrapping = TextWrapping.Wrap
        });
        AddField(editor, _text("MediaOrganization_ImportEditorSuggestions", "Suggestions"), _suggestionEditor);
        AddField(editor, _text("MediaOrganization_ImportEditorCategory", "Category"), _categoryEditor);
        AddField(editor, _text("MediaOrganization_ImportEditorCollection", "Album or series"), _collectionEditor);
        AddField(editor, _text("MediaOrganization_ImportEditorNewCollectionName", "New album or series name"), _newCollectionNameEditor);
        AddField(editor, _text("MediaOrganization_ImportEditorSeason", "Season"), _seasonEditor);
        AddField(editor, _text("MediaOrganization_ImportEditorNewSeasonName", "New season name"), _newSeasonNameEditor);

        var numbers = new Grid { ColumnSpacing = 12 };
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        numbers.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var index = Labeled(
            _text("MediaOrganization_ImportEditorItemNumber", "Track or episode"),
            _indexEditor);
        var parent = Labeled(
            _text("MediaOrganization_ImportEditorParentNumber", "Disc or season"),
            _parentIndexEditor);
        var seasonNumber = Labeled(
            _text("MediaOrganization_ImportEditorNewSeasonNumber", "New season number"),
            _newSeasonNumberEditor);
        Grid.SetColumn(parent, 1);
        Grid.SetColumn(seasonNumber, 2);
        numbers.Children.Add(index);
        numbers.Children.Add(parent);
        numbers.Children.Add(seasonNumber);
        editor.Children.Add(numbers);

        var scroll = new ScrollViewer
        {
            Content = editor,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = 560
        };
        Grid.SetColumn(scroll, 1);
        grid.Children.Add(scroll);
        return grid;
    }

    private void LoadSelectedItem()
    {
        _updating = true;
        try
        {
            if (SelectedItem is not { } item)
            {
                SetEditorsEnabled(false);
                return;
            }

            SetEditorsEnabled(true);
            var suggestionOptions = new List<SuggestionOption>
            {
                new(_text("MediaOrganization_ImportManual", "Current / manual"), null)
            };
            suggestionOptions.AddRange(item.Suggestions
                .OrderBy(value => value.SortOrder)
                .Select(value => new SuggestionOption(
                    $"{ConfidenceName(value.Confidence)} · {value.CollectionName ?? value.SeasonName ?? CategoryName(value.TargetCategory)} — {value.Reason}",
                    value)));
            _suggestionEditor.ItemsSource = suggestionOptions;
            _suggestionEditor.DisplayMemberPath = nameof(SuggestionOption.DisplayName);
            _suggestionEditor.SelectedIndex = 0;

            var categories = MediaLibraryCategoryCatalog.GetCategories(item.Import.Item.Media.Kind)
                .Select(value => new CategoryOption(CategoryName(value), value))
                .ToArray();
            _categoryEditor.ItemsSource = categories;
            _categoryEditor.DisplayMemberPath = nameof(CategoryOption.DisplayName);
            _categoryEditor.SelectedItem = categories.First(value => value.Value == item.Category);
            PopulateStructureEditors(item);
            SetNumber(_indexEditor, item.IndexNumber);
            SetNumber(_parentIndexEditor, item.ParentIndexNumber);
            SetNumber(_newSeasonNumberEditor, item.SeasonIndexNumber);
        }
        finally
        {
            _updating = false;
        }
    }

    private void PopulateStructureEditors(ImportEditorItem item)
    {
        var kind = CollectionKindFor(item.Category);
        var collections = new List<TargetOption>
        {
            TargetOption.None(_text("MediaOrganization_NoCollection", "Keep independent"))
        };
        if (kind is { } collectionKind)
        {
            collections.AddRange(_targets
                .Where(value => value.Kind == collectionKind && value.LibraryId is null)
                .OrderBy(value => value.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(TargetOption.Existing));
            collections.AddRange(item.Suggestions
                .Where(value => value.TargetCategory == item.Category &&
                    value.ExistingCollectionId is null &&
                    value.CollectionDraftKey is not null)
                .GroupBy(value => value.CollectionDraftKey!, StringComparer.Ordinal)
                .Select(group => TargetOption.Draft(
                    group.First().CollectionName ?? _text("MediaOrganization_ImportEditorUntitledTarget", "Untitled"),
                    group.Key)));
            collections.Add(TargetOption.Custom(
                _text("MediaOrganization_CreateInline", "Create new…")));
        }
        _collectionEditor.ItemsSource = collections;
        _collectionEditor.DisplayMemberPath = nameof(TargetOption.DisplayName);
        _collectionEditor.IsEnabled = kind is not null;
        _collectionEditor.SelectedItem = collections.FirstOrDefault(value =>
                value.ExistingId == item.CollectionExistingId &&
                string.Equals(value.DraftKey, item.CollectionDraftKey, StringComparison.Ordinal)) ??
            (item.IsCustomCollection
                ? collections.FirstOrDefault(value => value.IsCustom)
                : collections[0]);
        _newCollectionNameEditor.Text = item.CollectionDraftName ?? string.Empty;
        _newCollectionNameEditor.Visibility = item.CollectionDraftKey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

        var seasons = new List<TargetOption>
        {
            TargetOption.None(_text("MediaOrganization_NoSeason", "No season"))
        };
        if (item.Category == MediaLibraryCategory.TvEpisode)
        {
            seasons.AddRange(_targets
                .Where(value => value.Kind == MediaCollectionKind.TvSeason &&
                    value.ParentCollectionId == item.CollectionExistingId)
                .OrderBy(value => value.IndexNumber ?? int.MaxValue)
                .ThenBy(value => value.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(TargetOption.Existing));
            seasons.AddRange(item.Suggestions
                .Where(value => value.TargetCategory == MediaLibraryCategory.TvEpisode &&
                    value.ExistingSeasonId is null && value.SeasonDraftKey is not null)
                .GroupBy(value => value.SeasonDraftKey!, StringComparer.Ordinal)
                .Select(group => TargetOption.Draft(
                    group.First().SeasonName ?? _text("MediaOrganization_ImportEditorUntitledTarget", "Untitled"),
                    group.Key)));
            seasons.Add(TargetOption.Custom(
                _text("MediaOrganization_CreateSeasonInline", "Create season…")));
        }
        _seasonEditor.ItemsSource = seasons;
        _seasonEditor.DisplayMemberPath = nameof(TargetOption.DisplayName);
        _seasonEditor.IsEnabled = item.Category == MediaLibraryCategory.TvEpisode &&
            (item.CollectionExistingId is not null || item.CollectionDraftKey is not null);
        _seasonEditor.Visibility = item.Category == MediaLibraryCategory.TvEpisode
            ? Visibility.Visible
            : Visibility.Collapsed;
        _seasonEditor.SelectedItem = seasons.FirstOrDefault(value =>
                value.ExistingId == item.SeasonExistingId &&
                string.Equals(value.DraftKey, item.SeasonDraftKey, StringComparison.Ordinal)) ??
            (item.IsCustomSeason
                ? seasons.FirstOrDefault(value => value.IsCustom)
                : seasons[0]);
        _newSeasonNameEditor.Text = item.SeasonDraftName ?? string.Empty;
        _newSeasonNameEditor.Visibility = item.SeasonDraftKey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        _newSeasonNumberEditor.Visibility = item.SeasonDraftKey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplySelectedSuggestion()
    {
        if (_updating || SelectedItem is not { } item ||
            _suggestionEditor.SelectedItem is not SuggestionOption option ||
            option.Suggestion is not { } suggestion)
        {
            return;
        }

        item.Apply(suggestion);
        LoadSelectedItem();
    }

    private void ApplyCategory()
    {
        if (_updating || SelectedItem is not { } item ||
            _categoryEditor.SelectedItem is not CategoryOption option)
        {
            return;
        }

        if (CollectionKindFor(item.Category) != CollectionKindFor(option.Value))
        {
            item.ClearStructure();
        }
        item.Category = option.Value;
        _updating = true;
        try
        {
            PopulateStructureEditors(item);
        }
        finally
        {
            _updating = false;
        }
    }

    private void ApplyCollection()
    {
        if (_updating || SelectedItem is not { } item ||
            _collectionEditor.SelectedItem is not TargetOption option)
        {
            return;
        }

        item.CollectionExistingId = option.ExistingId;
        item.CollectionDraftKey = option.IsCustom
            ? $"import-collection-{Guid.NewGuid():N}"
            : option.DraftKey;
        item.IsCustomCollection = option.IsCustom;
        item.CollectionDraftName = option.DraftKey is not null
            ? option.DisplayName
            : option.IsCustom ? string.Empty : null;
        var suggestedCollection = option.DraftKey is null
            ? null
            : item.Suggestions.FirstOrDefault(value =>
                string.Equals(value.CollectionDraftKey, option.DraftKey, StringComparison.Ordinal));
        item.CollectionExternalIds = suggestedCollection is null
            ? []
            : ImportEditorItem.CreateExternalIds(
                suggestedCollection.ProviderKey,
                suggestedCollection.ProviderExternalId);
        item.SeasonExistingId = null;
        item.SeasonDraftKey = null;
        item.SeasonDraftName = null;
        item.SeasonExternalIds = [];
        item.IsCustomSeason = false;
        _updating = true;
        try
        {
            PopulateStructureEditors(item);
        }
        finally
        {
            _updating = false;
        }
    }

    private void ApplySeason()
    {
        if (_updating || SelectedItem is not { } item ||
            _seasonEditor.SelectedItem is not TargetOption option)
        {
            return;
        }

        item.SeasonExistingId = option.ExistingId;
        item.SeasonDraftKey = option.IsCustom
            ? $"import-season-{Guid.NewGuid():N}"
            : option.DraftKey;
        item.IsCustomSeason = option.IsCustom;
        item.SeasonDraftName = option.DraftKey is not null
            ? option.DisplayName
            : option.IsCustom ? string.Empty : null;
        var suggestedSeason = option.DraftKey is null
            ? null
            : item.Suggestions.FirstOrDefault(value =>
                string.Equals(value.SeasonDraftKey, option.DraftKey, StringComparison.Ordinal));
        item.SeasonExternalIds = suggestedSeason is null
            ? []
            : ImportEditorItem.CreateExternalIds(
                suggestedSeason.SeasonProviderKey,
                suggestedSeason.SeasonProviderExternalId);
        _newSeasonNameEditor.Visibility = item.SeasonDraftKey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
        _newSeasonNumberEditor.Visibility = item.SeasonDraftKey is not null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void ApplyNewCollectionName()
    {
        if (!_updating && SelectedItem is { CollectionDraftKey: not null } item)
        {
            item.CollectionDraftName = _newCollectionNameEditor.Text.Trim();
        }
    }

    private void ApplyNewSeasonName()
    {
        if (!_updating && SelectedItem is { SeasonDraftKey: not null } item)
        {
            item.SeasonDraftName = _newSeasonNameEditor.Text.Trim();
        }
    }

    private MediaOrganizationImportPreviewRequest BuildRequest()
    {
        var draftTargets = new Dictionary<string, MediaOrganizationDraftTarget>(StringComparer.Ordinal);
        var assignments = new List<MediaOrganizationAssignment>(_items.Count);
        var imports = new List<MediaOrganizationImportItem>(_items.Count);
        foreach (var item in _items)
        {
            var collection = CreateTargetRef(item.CollectionExistingId, item.CollectionDraftKey);
            var season = CreateTargetRef(item.SeasonExistingId, item.SeasonDraftKey);
            var hasAppliedChange = item.Category != item.Import.Item.Media.Category ||
                collection is not null || season is not null ||
                item.IndexNumber is not null || item.ParentIndexNumber is not null;
            assignments.Add(new MediaOrganizationAssignment
            {
                ItemId = item.Import.ItemId,
                ExpectedRevision = string.Empty,
                TargetCategory = item.Category,
                CollectionTarget = collection,
                SeasonTarget = season,
                IndexNumber = item.IndexNumber,
                ParentIndexNumber = item.ParentIndexNumber,
                Resolution = hasAppliedChange
                    ? MediaOrganizationResolutionKind.Applied
                    : CollectionKindFor(item.Category) is not null
                        ? MediaOrganizationResolutionKind.KeepIndependent
                        : MediaOrganizationResolutionKind.KeepCurrent
            });
            imports.Add(new MediaOrganizationImportItem
            {
                ItemId = item.Import.ItemId,
                Item = CloneWithCategory(item.Import.Item, item.Category)
            });

            if (item.CollectionDraftKey is { } collectionKey &&
                CollectionKindFor(item.Category) is { } collectionKind)
            {
                draftTargets.TryAdd(collectionKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = collectionKey,
                    Kind = collectionKind,
                    Name = item.CollectionDraftName?.Trim() ?? string.Empty,
                    ExternalIds = item.CollectionExternalIds
                });
            }
            if (item.SeasonDraftKey is { } seasonKey)
            {
                draftTargets.TryAdd(seasonKey, new MediaOrganizationDraftTarget
                {
                    DraftKey = seasonKey,
                    Kind = MediaCollectionKind.TvSeason,
                    Name = item.SeasonDraftName?.Trim() ?? string.Empty,
                    IndexNumber = item.SeasonIndexNumber,
                    Parent = collection,
                    ExternalIds = item.SeasonExternalIds
                });
            }
        }

        return new MediaOrganizationImportPreviewRequest
        {
            Items = imports,
            Organization = new MediaOrganizationPreviewRequest
            {
                Assignments = assignments,
                DraftTargets = draftTargets.Values.ToArray(),
                Description = _source.Organization.Description
            }
        };
    }

    private static MediaImportRequest CloneWithCategory(
        MediaImportRequest source,
        MediaLibraryCategory category) => new()
    {
        Media = new MediaItemDraft
        {
            Name = source.Media.Name,
            DateCreated = source.Media.DateCreated,
            Kind = source.Media.Kind,
            Category = category,
            Artist = source.Media.Artist,
            Album = source.Media.Album
        },
        File = source.File,
        ArtworkFiles = source.ArtworkFiles
    };

    private ImportEditorItem? SelectedItem => _itemList.SelectedItem as ImportEditorItem;

    private static MediaOrganizationTargetRef? CreateTargetRef(Guid? existingId, string? draftKey) =>
        existingId is null && string.IsNullOrWhiteSpace(draftKey)
            ? null
            : new MediaOrganizationTargetRef { ExistingId = existingId, DraftKey = draftKey };

    private static MediaCollectionKind? CollectionKindFor(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => MediaCollectionKind.MusicAlbum,
        MediaLibraryCategory.AudioBook => MediaCollectionKind.AudioBookSeries,
        MediaLibraryCategory.RadioEpisode => MediaCollectionKind.Radio,
        MediaLibraryCategory.Movie => MediaCollectionKind.MovieSeries,
        MediaLibraryCategory.TvEpisode => MediaCollectionKind.TvSeries,
        _ => null
    };

    private string CategoryName(MediaLibraryCategory category) => category switch
    {
        MediaLibraryCategory.Music => _text("LibraryPage_CategoryMusic", "Music"),
        MediaLibraryCategory.AudioBook => _text("LibraryPage_CategoryAudioBook", "Audiobooks"),
        MediaLibraryCategory.RadioEpisode => _text("LibraryPage_CategoryRadioEpisode", "Radio shows"),
        MediaLibraryCategory.AudioRecording => _text("LibraryPage_CategoryAudioRecording", "Recordings"),
        MediaLibraryCategory.OtherAudio => _text("LibraryPage_CategoryOtherAudio", "Other audio"),
        MediaLibraryCategory.Movie => _text("LibraryPage_CategoryMovie", "Movies"),
        MediaLibraryCategory.TvEpisode => _text("LibraryPage_CategoryTvEpisode", "TV episodes"),
        MediaLibraryCategory.MusicVideo => _text("LibraryPage_CategoryMusicVideo", "Music videos"),
        MediaLibraryCategory.VideoRecording => _text("LibraryPage_CategoryVideoRecording", "Recordings"),
        MediaLibraryCategory.OtherVideo => _text("LibraryPage_CategoryOtherVideo", "Other video"),
        _ => category.ToString()
    };

    private string ConfidenceName(MediaOrganizationConfidence confidence) => confidence switch
    {
        MediaOrganizationConfidence.Exact => _text("MediaOrganization_ConfidenceExact", "Exact"),
        MediaOrganizationConfidence.High => _text("MediaOrganization_ConfidenceHigh", "High"),
        MediaOrganizationConfidence.Low => _text("MediaOrganization_ConfidenceLow", "Low"),
        MediaOrganizationConfidence.Conflict => _text("MediaOrganization_ConfidenceConflict", "Conflict"),
        _ => _text("MediaOrganization_ConfidenceNone", "No suggestion")
    };

    private static void ConfigureCombo(ComboBox comboBox, string automationId)
    {
        comboBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(comboBox, automationId);
    }

    private static void ConfigureTextBox(TextBox textBox, string automationId)
    {
        textBox.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationProperties.SetAutomationId(textBox, automationId);
    }

    private static void ConfigureNumberBox(NumberBox numberBox, string automationId)
    {
        numberBox.Minimum = 0;
        numberBox.SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact;
        AutomationProperties.SetAutomationId(numberBox, automationId);
    }

    private static void AddField(Panel panel, string label, FrameworkElement field) =>
        panel.Children.Add(Labeled(label, field));

    private static StackPanel Labeled(string label, FrameworkElement field)
    {
        var panel = new StackPanel { Spacing = 3 };
        panel.Children.Add(new TextBlock
        {
            Text = label,
            Style = (Style)Microsoft.UI.Xaml.Application.Current.Resources["KoukeiMetadataTextStyle"]
        });
        panel.Children.Add(field);
        return panel;
    }

    private void SetEditorsEnabled(bool enabled)
    {
        foreach (var control in new Control[]
                 {
                     _suggestionEditor,
                     _categoryEditor,
                     _collectionEditor,
                     _newCollectionNameEditor,
                     _seasonEditor,
                     _newSeasonNameEditor,
                     _newSeasonNumberEditor,
                     _indexEditor,
                     _parentIndexEditor
                 })
        {
            control.IsEnabled = enabled;
        }
    }

    private static int? ToNullableInt(double value) =>
        double.IsNaN(value) ? null : Convert.ToInt32(value);

    private static void SetNumber(NumberBox box, int? value) => box.Value = value ?? double.NaN;

    private sealed class ImportEditorItem
    {
        public ImportEditorItem(
            MediaOrganizationImportItem import,
            string displayName,
            MediaOrganizationAssignment assignment,
            MediaOrganizationDraftTarget? collectionDraft,
            MediaOrganizationDraftTarget? seasonDraft,
            IReadOnlyList<MediaOrganizationSuggestion> suggestions)
        {
            Import = import;
            DisplayName = displayName;
            Category = assignment.TargetCategory;
            CollectionExistingId = assignment.CollectionTarget?.ExistingId;
            CollectionDraftKey = assignment.CollectionTarget?.DraftKey;
            CollectionDraftName = collectionDraft?.Name;
            CollectionExternalIds = collectionDraft?.ExternalIds ?? [];
            SeasonExistingId = assignment.SeasonTarget?.ExistingId;
            SeasonDraftKey = assignment.SeasonTarget?.DraftKey;
            SeasonDraftName = seasonDraft?.Name;
            SeasonIndexNumber = seasonDraft?.IndexNumber;
            SeasonExternalIds = seasonDraft?.ExternalIds ?? [];
            IndexNumber = assignment.IndexNumber;
            ParentIndexNumber = assignment.ParentIndexNumber;
            Suggestions = suggestions;
        }

        public MediaOrganizationImportItem Import { get; }
        public string DisplayName { get; }
        public IReadOnlyList<MediaOrganizationSuggestion> Suggestions { get; }
        public MediaLibraryCategory Category { get; set; }
        public Guid? CollectionExistingId { get; set; }
        public string? CollectionDraftKey { get; set; }
        public string? CollectionDraftName { get; set; }
        public IReadOnlyList<MetadataExternalId> CollectionExternalIds { get; set; }
        public bool IsCustomCollection { get; set; }
        public Guid? SeasonExistingId { get; set; }
        public string? SeasonDraftKey { get; set; }
        public string? SeasonDraftName { get; set; }
        public bool IsCustomSeason { get; set; }
        public int? SeasonIndexNumber { get; set; }
        public IReadOnlyList<MetadataExternalId> SeasonExternalIds { get; set; }
        public int? IndexNumber { get; set; }
        public int? ParentIndexNumber { get; set; }

        public void Apply(MediaOrganizationSuggestion suggestion)
        {
            Category = suggestion.TargetCategory;
            CollectionExistingId = suggestion.ExistingCollectionId;
            CollectionDraftKey = suggestion.CollectionDraftKey;
            CollectionDraftName = suggestion.CollectionName;
            CollectionExternalIds = CreateExternalIds(
                suggestion.ProviderKey,
                suggestion.ProviderExternalId);
            IsCustomCollection = false;
            SeasonExistingId = suggestion.ExistingSeasonId;
            SeasonDraftKey = suggestion.SeasonDraftKey;
            SeasonDraftName = suggestion.SeasonName;
            SeasonExternalIds = CreateExternalIds(
                suggestion.SeasonProviderKey,
                suggestion.SeasonProviderExternalId);
            IsCustomSeason = false;
            SeasonIndexNumber = suggestion.ParentIndexNumber;
            IndexNumber = suggestion.IndexNumber;
            ParentIndexNumber = suggestion.ParentIndexNumber;
        }

        public void ClearStructure()
        {
            CollectionExistingId = null;
            CollectionDraftKey = null;
            CollectionDraftName = null;
            CollectionExternalIds = [];
            IsCustomCollection = false;
            SeasonExistingId = null;
            SeasonDraftKey = null;
            SeasonDraftName = null;
            SeasonExternalIds = [];
            IsCustomSeason = false;
            SeasonIndexNumber = null;
        }

        internal static IReadOnlyList<MetadataExternalId> CreateExternalIds(
            string? providerKey,
            string? externalId) => string.IsNullOrWhiteSpace(providerKey) ||
                string.IsNullOrWhiteSpace(externalId)
                ? []
                : [new MetadataExternalId(providerKey.Trim(), externalId.Trim(), true)];
    }

    private sealed record SuggestionOption(
        string DisplayName,
        MediaOrganizationSuggestion? Suggestion);

    private sealed record CategoryOption(string DisplayName, MediaLibraryCategory Value);

    private sealed record TargetOption(
        string DisplayName,
        Guid? ExistingId = null,
        string? DraftKey = null,
        bool IsCustom = false)
    {
        public static TargetOption None(string displayName) => new(displayName);
        public static TargetOption Existing(MediaOrganizationTarget target) =>
            new(target.Name, target.Id);
        public static TargetOption Draft(string displayName, string key) =>
            new(displayName, DraftKey: key);
        public static TargetOption Custom(string displayName) =>
            new(displayName, IsCustom: true);
    }
}

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class MetadataEditorDialog : ContentDialog
{
    private static readonly MetadataField[] EditableFields =
    [
        MetadataField.Name,
        MetadataField.OriginalTitle,
        MetadataField.SortName,
        MetadataField.Overview,
        MetadataField.Tagline,
        MetadataField.OfficialRating,
        MetadataField.ProductionYear,
        MetadataField.PremiereDate,
        MetadataField.ReleaseDate,
        MetadataField.Artist,
        MetadataField.Album,
        MetadataField.IndexNumber,
        MetadataField.ParentIndexNumber,
        MetadataField.Genres,
        MetadataField.Tags,
        MetadataField.Studios,
        MetadataField.ExternalIds
    ];

    private readonly IMetadataScraperBus _metadata;
    private readonly Guid _itemId;
    private readonly ResourceLoader _resources = new();
    private MetadataItemEditor? _loaded;
    private bool _busy;
    private bool _peopleEditorRequested;

    public MetadataEditorDialog(IMetadataScraperBus metadata, Guid itemId)
    {
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _itemId = itemId;
        InitializeComponent();

        Resources["ContentDialogMinWidth"] = 720d;
        Resources["ContentDialogMaxWidth"] = 900d;
        Resources["ContentDialogMaxHeight"] = 760d;
        Title = GetText("MetadataEditor_Title", "Edit metadata");
        PrimaryButtonText = GetText("Metadata_Common_Save", "Save");
        CloseButtonText = GetText("Metadata_Common_Cancel", "Cancel");
        IsPrimaryButtonEnabled = false;

        BasicTab.Header = GetText("MetadataEditor_Basic", "Basic");
        ClassificationTab.Header = GetText("MetadataEditor_Classification", "Classification");
        ExternalIdsTab.Header = GetText("MetadataEditor_ExternalIds", "External IDs");
        LocksTab.Header = GetText("MetadataEditor_Locks", "Locks and sources");
        NameTextBox.Header = GetText("MetadataField_Name", "Name");
        OriginalTitleTextBox.Header = GetText("MetadataField_OriginalTitle", "Original title");
        SortNameTextBox.Header = GetText("MetadataField_SortName", "Sort name");
        OverviewTextBox.Header = GetText("MetadataField_Overview", "Overview");
        TaglineTextBox.Header = GetText("MetadataField_Tagline", "Tagline");
        OfficialRatingTextBox.Header = GetText("MetadataField_OfficialRating", "Content rating");
        ProductionYearNumberBox.Header = GetText("MetadataField_ProductionYear", "Year");
        PremiereDatePicker.Header = GetText("MetadataField_PremiereDate", "Premiere date");
        ReleaseDatePicker.Header = GetText("MetadataField_ReleaseDate", "Release date");
        ArtistTextBox.Header = GetText("MetadataField_Artist", "Artist");
        AlbumTextBox.Header = GetText("MetadataField_Album", "Album");
        IndexNumberBox.Header = GetText("MetadataField_IndexNumber", "Index / episode / track");
        ParentIndexNumberBox.Header = GetText("MetadataField_ParentIndexNumber", "Parent index / season / disc");
        GenresTextBox.Header = GetText("MetadataField_Genres", "Genres (comma separated)");
        TagsTextBox.Header = GetText("MetadataField_Tags", "Tags (comma separated)");

        ExternalIdsDescriptionText.Text = GetText(
            "MetadataEditor_ExternalIdsDescription",
            "Use one provider=value pair per line. External IDs make future updates exact and repeatable.");
        LocksDescriptionText.Text = GetText(
            "MetadataEditor_LocksDescription",
            "Locked fields are never changed by automatic refresh unless you explicitly override them in a preview.");
        LockChangedFieldsCheckBox.Content = GetText(
            "MetadataEditor_LockChanged",
            "Lock fields edited manually");

        foreach (var field in EditableFields)
        {
            FieldLocks.Add(new MetadataFieldLockListItem(field));
        }
    }

    public async Task ShowEditorAsync(FrameworkElement owner)
    {
        await ShowAsync();
        if (_peopleEditorRequested && owner.IsLoaded && await MediaCreditAssociationDialog.EditAsync(owner, _itemId))
            Result = await _metadata.GetItemEditorAsync(_itemId);
    }

    private void AlbumManagePeople_Click(object sender, RoutedEventArgs args)
    {
        if (_loaded is null || _busy) return;
        try
        {
            var editableLocks = FieldLocks.Select(x => x.Field).ToHashSet();
            if (MetadataEditorMapper.FindChangedFields(_loaded, ReadEditor(_loaded)).Count > 0 ||
                !FieldLocks.Where(x => x.IsLocked).Select(x => x.Field).ToHashSet().SetEquals(_loaded.LockedFields.Where(editableLocks.Contains)))
            { ShowError(_resources.GetString("Association_SaveDraftFirst")); return; }
            _peopleEditorRequested = true; Hide();
        }
        catch (Exception ex) { ShowError(ex.Message); }
    }

    public ObservableCollection<MetadataFieldLockListItem> FieldLocks { get; } = [];

    public MetadataItemEditor? Result { get; private set; }

    private async void ContentDialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_loaded is not null)
        {
            return;
        }

        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
            SetBusy(true);
            _loaded = await _metadata.GetItemEditorAsync(_itemId)
                ?? throw new KeyNotFoundException(GetText("MetadataEditor_NotFound", "The media item no longer exists."));
            Populate(_loaded);
            IsPrimaryButtonEnabled = true;
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ContentDialog_PrimaryButtonClick(
        ContentDialog sender,
        ContentDialogButtonClickEventArgs args)
    {
        if (_loaded is null || _busy)
        {
            args.Cancel = true;
            return;
        }

        var deferral = args.GetDeferral();
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            args.Cancel = true;
            SetBusy(true);
            var edited = ReadEditor(_loaded);
            var changedFields = MetadataEditorMapper.FindChangedFields(_loaded, edited);
            var lockedFields = FieldLocks
                .Where(field => field.IsLocked)
                .Select(field => field.Field)
                .ToHashSet();
            if (LockChangedFieldsCheckBox.IsChecked == true)
            {
                lockedFields.UnionWith(changedFields);
            }

            Result = await _metadata.SaveItemEditorAsync(new MetadataEditRequest
            {
                Item = edited,
                ChangedFields = changedFields,
                LockedFields = lockedFields
            });
            Hide();
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            SetBusy(false);
            deferral.Complete();
        }
    }

    private void Populate(MetadataItemEditor item)
    {
        NameTextBox.Text = item.Name;
        OriginalTitleTextBox.Text = item.OriginalTitle ?? string.Empty;
        SortNameTextBox.Text = item.SortName ?? string.Empty;
        OverviewTextBox.Text = item.Overview ?? string.Empty;
        TaglineTextBox.Text = item.Tagline ?? string.Empty;
        OfficialRatingTextBox.Text = item.OfficialRating ?? string.Empty;
        ProductionYearNumberBox.Value = item.ProductionYear ?? double.NaN;
        PremiereDatePicker.Date = item.PremiereDate;
        ReleaseDatePicker.Date = item.ReleaseDate;
        ArtistTextBox.Text = item.Artist ?? string.Empty;
        ArtistTextBox.Header = GetText("MetadataField_Artist", "Artist");
        ArtistTextBox.IsReadOnly = true;
        AlbumArtistHint.Visibility = AlbumManagePeople.Visibility = Visibility.Visible;
        AlbumManagePeople.Content = MediaCreditsText.Manage(MediaCreditPresentation.Kind(item.Kind));
        AlbumTextBox.Text = item.Album ?? string.Empty;
        AlbumTargetPicker.SetTarget(item.ExistingAlbumId, item.NewAlbumDraftId, item.NewAlbumName ?? item.Album,
            item.RelatedRevisions.GetValueOrDefault(item.ExistingAlbumId ?? Guid.Empty));
        AlbumTargetPicker.Visibility = item.Kind == MetadataMediaKind.MusicTrack ? Visibility.Visible : Visibility.Collapsed;
        AlbumTextBox.Visibility = item.Kind is MetadataMediaKind.MusicTrack or MetadataMediaKind.MusicAlbum ? Visibility.Collapsed : Visibility.Visible;
        IndexNumberBox.Value = item.IndexNumber ?? double.NaN;
        ParentIndexNumberBox.Value = item.ParentIndexNumber ?? double.NaN;
        GenresTextBox.Text = string.Join(", ", item.Genres);
        TagsTextBox.Text = string.Join(", ", item.Tags);
        StudiosTextBox.SetSelections(item.Studios);
        ExternalIdsTextBox.Text = string.Join(
            Environment.NewLine,
            item.ExternalIds.Select(externalId => $"{externalId.ProviderKey}={externalId.Value}"));

        foreach (var field in FieldLocks)
        {
            field.IsLocked = item.LockedFields.Contains(field.Field);
        }

        SourcesTextBlock.Text = item.FieldSources.Count == 0
            ? GetText("MetadataEditor_NoSources", "No field-source history is available yet.")
            : string.Join(
                Environment.NewLine,
                item.FieldSources.OrderBy(source => source.Key)
                    .Select(source => $"{source.Key}: {source.Value}"));
    }

    private MetadataItemEditor ReadEditor(MetadataItemEditor original)
    {
        var name = NameTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new InvalidOperationException(GetText(
                "MetadataEditor_NameRequired",
                "A name is required."));
        }

        if (original.Kind == MetadataMediaKind.MusicTrack && !AlbumTargetPicker.IsValid)
            throw new InvalidOperationException(_resources.GetString("Album_Required"));
        var relatedRevisions = original.RelatedRevisions.ToDictionary(entry => entry.Key, entry => entry.Value);
        if (original.Kind == MetadataMediaKind.MusicTrack && AlbumTargetPicker.ExistingId is { } albumId)
            relatedRevisions.TryAdd(albumId, AlbumTargetPicker.ExistingRevision);
        return original with
        {
            RelatedRevisions = relatedRevisions,
            Name = name,
            OriginalTitle = MetadataEditorMapper.Normalize(OriginalTitleTextBox.Text),
            SortName = MetadataEditorMapper.Normalize(SortNameTextBox.Text),
            Overview = MetadataEditorMapper.Normalize(OverviewTextBox.Text),
            Tagline = MetadataEditorMapper.Normalize(TaglineTextBox.Text),
            OfficialRating = MetadataEditorMapper.Normalize(OfficialRatingTextBox.Text),
            ProductionYear = MetadataEditorMapper.ReadInteger(
                ProductionYearNumberBox.Value,
                () => GetText(
                    "MetadataEditor_IntegerRequired",
                    "Year, season, episode, disc, and track values must be whole numbers.")),
            PremiereDate = PremiereDatePicker.Date,
            ReleaseDate = ReleaseDatePicker.Date,
            Artist = MetadataEditorMapper.Normalize(ArtistTextBox.Text),
            Album = original.Kind == MetadataMediaKind.MusicTrack ? AlbumTargetPicker.SelectedName : MetadataEditorMapper.Normalize(AlbumTextBox.Text),
            ExistingAlbumId = original.Kind == MetadataMediaKind.MusicTrack ? AlbumTargetPicker.ExistingId : null,
            NewAlbumDraftId = original.Kind == MetadataMediaKind.MusicTrack ? AlbumTargetPicker.DraftId : null,
            NewAlbumName = original.Kind == MetadataMediaKind.MusicTrack ? AlbumTargetPicker.DraftName : null,
            IndexNumber = MetadataEditorMapper.ReadInteger(
                IndexNumberBox.Value,
                () => GetText(
                    "MetadataEditor_IntegerRequired",
                    "Year, season, episode, disc, and track values must be whole numbers.")),
            ParentIndexNumber = MetadataEditorMapper.ReadInteger(
                ParentIndexNumberBox.Value,
                () => GetText(
                    "MetadataEditor_IntegerRequired",
                    "Year, season, episode, disc, and track values must be whole numbers.")),
            Genres = MetadataEditorMapper.SplitNames(GenresTextBox.Text),
            Tags = MetadataEditorMapper.SplitNames(TagsTextBox.Text),
            Studios = StudiosTextBox.Selections,
            ExternalIds = MetadataEditorMapper.ParseExternalIds(
                ExternalIdsTextBox.Text,
                value => string.Format(
                    CultureInfo.CurrentCulture,
                    GetText(
                        "Metadata_Common_InvalidExternalId",
                        "Invalid external ID '{0}'. Use provider=value."),
                    value),
                provider => string.Format(
                    CultureInfo.CurrentCulture,
                    GetText(
                        "Metadata_Common_DuplicateExternalIdProvider",
                        "Provider '{0}' appears more than once."),
                    provider))
        };
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        IsPrimaryButtonEnabled = !busy && _loaded is not null;
    }

    private void ShowError(string message, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(StatusInfoBar, GetText("Metadata_Common_Error", "Metadata operation failed"), message, InfoBarSeverity.Error, operation: operation);
    }

    private string GetText(string key, string fallback)
    {
        var value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}

public sealed class MetadataFieldLockListItem : INotifyPropertyChanged
{
    private bool _isLocked;

    public MetadataFieldLockListItem(MetadataField field)
    {
        Field = field;
    }

    public MetadataField Field { get; }

    public string DisplayName => Field.ToString();

    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (_isLocked == value)
            {
                return;
            }

            _isLocked = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsLocked)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}




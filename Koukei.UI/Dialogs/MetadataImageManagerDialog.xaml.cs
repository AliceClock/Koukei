using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class MetadataImageManagerDialog : ContentDialog
{
    private sealed record ExternalIdChoice(
        string ProviderKey,
        string ExternalId,
        string DisplayName);

    private readonly IMetadataScraperBus _metadata;
    private readonly Guid _itemId;
    private readonly ResourceLoader _resources = new();
    private MetadataApplyPreview? _preview;
    private bool _initialized;
    private bool _busy;

    public MetadataImageManagerDialog(
        IMetadataScraperBus metadata,
        Guid itemId)
    {
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _itemId = itemId;
        InitializeComponent();
        Resources["ContentDialogMinWidth"] = 680d;
        Resources["ContentDialogMaxWidth"] = 860d;
        Resources["ContentDialogMaxHeight"] = 760d;
        Title = GetText("MetadataImages_Title", "Manage images");
        PrimaryButtonText = GetText("MetadataImages_Apply", "Apply selected images");
        CloseButtonText = GetText("Metadata_Common_Cancel", "Cancel");
        ExternalIdComboBox.Header = GetText("MetadataImages_Source", "Identified metadata source");
        IsPrimaryButtonEnabled = false;
    }

    public ObservableCollection<MetadataImageCandidateListItem> Images { get; } = [];

    public MetadataApplyResult? Result { get; private set; }

    private async void ContentDialog_Opened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        ExternalIdChoice? initialChoice = null;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            SetBusy(true);
            var editor = await _metadata.GetItemEditorAsync(_itemId)
                ?? throw new KeyNotFoundException(GetText("MetadataEditor_NotFound", "The media item no longer exists."));
            var providers = (await _metadata.GetProvidersAsync(_itemId))
                .ToDictionary(provider => provider.Key, StringComparer.OrdinalIgnoreCase);
            var choices = editor.ExternalIds
                // A fetch provider may contribute images through a companion image
                // provider (for example MusicBrainz + Cover Art Archive) or through
                // the fetched document itself (Google Books).
                .Where(id => providers.TryGetValue(id.ProviderKey, out var provider) && provider.SupportsFetch)
                .Select(id => new ExternalIdChoice(
                    id.ProviderKey,
                    id.Value,
                    providers[id.ProviderKey].DisplayName))
                .ToArray();
            ExternalIdComboBox.ItemsSource = choices;
            if (choices.Length == 0)
            {
                ShowStatus(
                    GetText("MetadataImages_NotIdentifiedTitle", "No image source is available"),
                    GetText("MetadataImages_NotIdentifiedMessage", "Search for a metadata match first, then return to manage remote images."),
                    InfoBarSeverity.Informational);
                return;
            }

            ExternalIdComboBox.SelectedIndex = 0;
            initialChoice = choices[0];
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            SetBusy(false);
        }

        // SelectionChanged is deliberately ignored while the dialog is busy. Load the
        // initial source explicitly after releasing the busy guard so the first set of
        // images is visible without requiring the user to switch providers twice.
        if (initialChoice is not null)
        {
            await LoadImagesAsync(initialChoice);
        }
    }

    private async void ExternalIdComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ExternalIdComboBox.SelectedItem is not ExternalIdChoice choice || _busy)
        {
            return;
        }

        await LoadImagesAsync(choice);
    }

    private async Task LoadImagesAsync(ExternalIdChoice choice)
    {
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);

        try
        {
            SetBusy(true);
            Images.Clear();
            _preview = await _metadata.PreviewAsync(new MetadataPreviewRequest
            {
                ItemId = _itemId,
                ProviderKey = choice.ProviderKey,
                ExternalId = choice.ExternalId,
                Mode = MetadataApplyMode.ReplaceSelected,
                ImagePolicy = MetadataImagePolicy.ReplaceSelected
            });
            foreach (var image in _preview.Images)
            {
                var item = new MetadataImageCandidateListItem(image);
                item.PropertyChanged += (_, _) => UpdateApplyState();
                Images.Add(item);
            }

            if (Images.Count == 0)
            {
                ShowStatus(
                    GetText("MetadataImages_NoneTitle", "No remote images found"),
                    GetText("MetadataImages_NoneMessage", "This metadata source did not return an image for the selected item."),
                    InfoBarSeverity.Informational);
            }
            else
            {
                ShowWarnings(_preview.Warnings);
            }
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
        if (_preview is null || _busy)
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
            Result = await _metadata.ApplyAsync(new MetadataApplyRequest
            {
                Preview = _preview,
                SelectedFields = new HashSet<MetadataField> { MetadataField.Images },
                SelectedImages = Images.Where(image => image.IsSelected)
                    .Select(image => image.Value)
                    .ToArray()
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

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        ExternalIdComboBox.IsEnabled = !busy;
        ImageGrid.IsEnabled = !busy;
        UpdateApplyState();
    }

    private void UpdateApplyState() => IsPrimaryButtonEnabled =
        !_busy && _preview is not null && Images.Any(image => image.IsSelected);

    private void ShowError(string message) => ShowStatus(
        GetText("Metadata_Common_Error", "Metadata operation failed"),
        message,
        InfoBarSeverity.Error);

    private void ShowStatus(string title, string message, InfoBarSeverity severity, [System.Runtime.CompilerServices.CallerMemberName] string operation = "")
    {
        Koukei.UI.Controls.InfoBarFeedback.Show(StatusInfoBar, title, message, severity, operation: operation);
    }

    private void ShowWarnings(IEnumerable<string> warnings)
    {
        var messages = warnings
            .Where(message => !string.IsNullOrWhiteSpace(message))
            .Select(message => message.Trim())
            .Distinct(StringComparer.CurrentCulture)
            .ToArray();
        if (messages.Length > 0)
        {
            ShowStatus(
                GetText("Metadata_Common_Warning", "Metadata warning"),
                string.Join(Environment.NewLine, messages),
                InfoBarSeverity.Warning);
        }
    }

    private string GetText(string key, string fallback)
    {
        var value = _resources.GetString(key);
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}

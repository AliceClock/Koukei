using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Dialogs;

public sealed partial class MetadataIdentifyView : UserControl
{
    private sealed record ProviderChoice(string? Key, string DisplayName);

    private readonly IMetadataScraperBus _metadata;
    private readonly Guid _itemId;
    private readonly string? _initialProviderKey;
    private readonly string? _initialExternalId;
    private readonly ResourceLoader _resources = new();
    private CancellationTokenSource? _operationCancellation;
    private MetadataApplyPreview? _preview;
    private bool _initialized;
    private bool _busy;

    public MetadataIdentifyView(
        IMetadataScraperBus metadata,
        Guid itemId,
        string initialQuery,
        int? initialYear = null,
        string? initialProviderKey = null,
        string? initialExternalId = null)
    {
        _metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _itemId = itemId;
        _initialProviderKey = initialProviderKey;
        _initialExternalId = initialExternalId;
        InitializeComponent();
        ApplyButton.Content = GetText("MetadataIdentify_Apply", "Apply selected changes");
        Loaded += ContentLoaded;
        Unloaded += (_, _) => _operationCancellation?.Cancel();
        SizeChanged += (_, _) => UpdateResponsiveLayout();

        QuerySearchBox.Header = GetText("MetadataIdentify_Query", "Title");
        QuerySearchBox.PlaceholderText = GetText("MetadataIdentify_QueryPlaceholder", "Enter a title to search");
        QuerySearchBox.Text = initialQuery;
        ExternalIdsTextBox.Header = GetText(
            "MetadataIdentify_ExternalIds",
            "Exact provider IDs (optional)");
        ExternalIdsTextBox.PlaceholderText = GetText(
            "MetadataIdentify_ExternalIdsPlaceholder",
            "One provider=value per line, for example tmdb=123");
        YearNumberBox.Header = GetText("MetadataIdentify_Year", "Year");
        YearNumberBox.Value = initialYear ?? double.NaN;
        ProviderComboBox.Header = GetText("MetadataIdentify_Source", "Metadata source");
        SearchButton.Content = GetText("MetadataIdentify_Search", "Search");
        ApplyModeComboBox.Header = GetText("MetadataIdentify_Mode", "Update mode");
        ImagePolicyComboBox.Header = GetText("MetadataIdentify_ImagePolicy", "Image policy");
        SetComboBoxText();
        ApplyModeComboBox.SelectedIndex = 0;
        ImagePolicyComboBox.SelectedIndex = 1;
        OverwriteLockedCheckBox.Content = GetText("MetadataIdentify_OverwriteLocked", "Also overwrite locked fields");
        ApplyStructureCheckBox.Content = GetText("MetadataIdentify_ApplyStructure", "Apply proposed grouping changes");
        ChangesHeadingText.Text = GetText("MetadataIdentify_Changes", "Field changes");
        ImagesHeadingText.Text = GetText("MetadataIdentify_Images", "Images");
        IsPrimaryButtonEnabled = false;
    }

    public ObservableCollection<MetadataCandidateListItem> Candidates { get; } = [];

    public ObservableCollection<MetadataFieldChangeListItem> FieldChanges { get; } = [];

    public ObservableCollection<MetadataImageCandidateListItem> Images { get; } = [];

    public bool IsWorking => _busy;
    public void CancelPendingWork() => _operationCancellation?.Cancel();
    public MetadataApplyResult? Result { get; private set; }
    public event EventHandler<MetadataApplyResult>? Applied;
    private bool IsPrimaryButtonEnabled { set => ApplyButton.IsEnabled = value; }
    private void UpdateResponsiveLayout()
    {
        var narrow = ActualWidth < 700;
        CandidateColumn.Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(280);
        PreviewColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(CandidatePreview, narrow ? 1 : 0); Grid.SetColumn(CandidatePreview, narrow ? 0 : 1);
        foreach (var grid in new[] { SearchLayout, OptionsLayout })
        {
            for (var i = 0; i < grid.ColumnDefinitions.Count; i++)
                grid.ColumnDefinitions[i].Width = i == 0 || !narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        }
        Grid.SetRow(YearNumberBox, narrow ? 1 : 0); Grid.SetColumn(YearNumberBox, narrow ? 0 : 1);
        Grid.SetRow(ProviderComboBox, narrow ? 2 : 0); Grid.SetColumn(ProviderComboBox, narrow ? 0 : 2);
        Grid.SetRow(SearchButton, narrow ? 3 : 0); Grid.SetColumn(SearchButton, narrow ? 0 : 3);
        Grid.SetRow(ExternalIdsTextBox, narrow ? 4 : 1);
        Grid.SetRow(ImagePolicyComboBox, narrow ? 1 : 0); Grid.SetColumn(ImagePolicyComboBox, narrow ? 0 : 1);
        Grid.SetRow(OptionsFlagsPanel, narrow ? 2 : 0); Grid.SetColumn(OptionsFlagsPanel, narrow ? 0 : 2);
        OptionsFlagsPanel.Orientation = narrow ? Orientation.Vertical : Orientation.Horizontal;
    }

    private async void ContentLoaded(object sender, RoutedEventArgs args)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        MetadataCandidate? initialCandidate = null;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            SetBusy(true);
            var providers = await _metadata.GetProvidersAsync(_itemId);
            var choices = new List<ProviderChoice>
            {
                new(null, GetText("MetadataIdentify_AllSources", "All configured sources"))
            };
            choices.AddRange(providers
                .Where(provider => provider.SupportsSearch && provider.IsConfigured)
                .Select(provider => new ProviderChoice(provider.Key, provider.DisplayName)));
            ProviderComboBox.ItemsSource = choices;
            ProviderComboBox.SelectedIndex = 0;

            if (!string.IsNullOrWhiteSpace(_initialProviderKey) &&
                !string.IsNullOrWhiteSpace(_initialExternalId) &&
                providers.Any(provider =>
                    provider.Key.Equals(_initialProviderKey, StringComparison.OrdinalIgnoreCase) &&
                    provider.IsConfigured &&
                    provider.SupportsFetch))
            {
                initialCandidate = new MetadataCandidate
                {
                    ProviderKey = _initialProviderKey.Trim(),
                    ExternalId = _initialExternalId.Trim(),
                    Name = QuerySearchBox.Text,
                    IsExactIdMatch = true,
                    MatchScore = 1
                };
                Candidates.Add(new MetadataCandidateListItem(initialCandidate));
                CandidateList.SelectedIndex = 0;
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

        if (initialCandidate is not null)
        {
            await LoadPreviewAsync(initialCandidate);
        }
    }

    private async void ReadNfo_Click(object sender, RoutedEventArgs args)
    {
        if (_busy) return;
        var candidate = new MetadataCandidate { ProviderKey = "nfo", ExternalId = "local", Name = QuerySearchBox.Text };
        Candidates.Clear();
        Candidates.Add(new MetadataCandidateListItem(candidate));
        CandidateList.SelectedIndex = 0;
        await LoadPreviewAsync(candidate);
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e) => await SearchAsync();

    private async void QuerySearchBox_QuerySubmitted(
        AutoSuggestBox sender,
        AutoSuggestBoxQuerySubmittedEventArgs args) => await SearchAsync();

    private async Task SearchAsync()
    {
        if (_busy)
        {
            return;
        }

        var cancellationToken = ReplaceCancellation().Token;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            var externalIds = MetadataEditorMapper.ParseExternalIds(
                ExternalIdsTextBox.Text.Replace(';', '\n'),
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
                    provider));
            if (string.IsNullOrWhiteSpace(QuerySearchBox.Text) && externalIds.Count == 0)
            {
                return;
            }

            SetBusy(true);
            ClearPreview();
            Candidates.Clear();
            Koukei.UI.Controls.InfoBarFeedback.Clear(StatusInfoBar);
            var year = double.IsNaN(YearNumberBox.Value)
                ? null
                : (int?)YearNumberBox.Value;
            var provider = ProviderComboBox.SelectedItem as ProviderChoice;
            var candidates = await _metadata.SearchAsync(new MetadataSearchRequest
            {
                ItemId = _itemId,
                Query = QuerySearchBox.Text.Trim(),
                Year = year,
                ProviderKey = provider?.Key,
                ExternalIds = externalIds
            }, cancellationToken);
            foreach (var candidate in candidates)
            {
                Candidates.Add(new MetadataCandidateListItem(candidate));
            }

            if (Candidates.Count == 0)
            {
                ShowStatus(
                    GetText("MetadataIdentify_NoResultsTitle", "No matches found"),
                    GetText("MetadataIdentify_NoResultsMessage", "Try another title, year, source, or an exact external ID."),
                    InfoBarSeverity.Informational);
            }
            else
            {
                CandidateList.SelectedIndex = 0;
                ShowWarnings(candidates.SelectMany(candidate => candidate.Warnings));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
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

    private async void CandidateList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CandidateList.SelectedItem is MetadataCandidateListItem candidate)
        {
            await LoadPreviewAsync(candidate.Value);
        }
        else
        {
            ClearPreview();
        }
    }

    private async void ApplyOptions_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initialized && CandidateList.SelectedItem is MetadataCandidateListItem candidate)
        {
            await LoadPreviewAsync(candidate.Value);
        }
    }

    private void OverwriteLockedCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        foreach (var change in FieldChanges)
        {
            change.AllowLockedSelection = OverwriteLockedCheckBox.IsChecked == true;
        }

        UpdateApplyState();
    }

    private async Task LoadPreviewAsync(MetadataCandidate candidate)
    {
        if (_busy)
        {
            return;
        }

        var cancellationToken = ReplaceCancellation().Token;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {
            SetBusy(true);
            ClearPreview(keepCandidateSelection: true);
            _preview = await _metadata.PreviewAsync(new MetadataPreviewRequest
            {
                ItemId = _itemId,
                ProviderKey = candidate.ProviderKey,
                ExternalId = candidate.ExternalId,
                Mode = GetApplyMode(),
                ImagePolicy = GetImagePolicy()
            }, cancellationToken);
            foreach (var change in _preview.FieldChanges)
            {
                var item = new MetadataFieldChangeListItem(change)
                {
                    AllowLockedSelection = OverwriteLockedCheckBox.IsChecked == true
                };
                item.PropertyChanged += (_, _) => UpdateApplyState();
                FieldChanges.Add(item);
            }

            foreach (var image in _preview.Images)
            {
                var item = new MetadataImageCandidateListItem(image);
                item.PropertyChanged += (_, _) => UpdateApplyState();
                Images.Add(item);
            }

            // Structural candidates are read-only metadata evidence. They are
            // reviewed and applied exclusively by the organization workbench.
            ApplyStructureCheckBox.Visibility = Visibility.Collapsed;
            ApplyStructureCheckBox.IsChecked = false;

            ShowWarnings(_preview.Warnings);

            UpdateApplyState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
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

    private async void ApplyButton_Click(object sender, RoutedEventArgs args)
    {
        if (_preview is null || _busy)
        {

            return;
        }


        var token = ReplaceCancellation().Token;
        using var feedbackOperation = Koukei.UI.Controls.InfoBarFeedback.Begin(StatusInfoBar);
        try
        {

            SetBusy(true);
            var selectedFields = FieldChanges
                .Where(change => change.IsSelected)
                .Select(change => change.Value.Field)
                .ToHashSet();
            var selectedImages = Images
                .Where(image => image.IsSelected)
                .Select(image => image.Value)
                .ToArray();
            Result = await _metadata.ApplyAsync(new MetadataApplyRequest
            {
                Preview = _preview,
                SelectedFields = selectedFields,
                SelectedImages = selectedImages,
                OverwriteLockedFields = OverwriteLockedCheckBox.IsChecked == true
            }, token);
            Applied?.Invoke(this, Result);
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

    private void SetComboBoxText()
    {
        ((ComboBoxItem)ApplyModeComboBox.Items[0]).Content =
            GetText("MetadataMode_FillMissing", "Only fill missing fields");
        ((ComboBoxItem)ApplyModeComboBox.Items[1]).Content =
            GetText("MetadataMode_UpdateIdentified", "Update identified item");
        ((ComboBoxItem)ApplyModeComboBox.Items[2]).Content =
            GetText("MetadataMode_ReplaceSelected", "Replace selected fields");
        ((ComboBoxItem)ImagePolicyComboBox.Items[0]).Content =
            GetText("MetadataImagePolicy_Keep", "Keep existing images");
        ((ComboBoxItem)ImagePolicyComboBox.Items[1]).Content =
            GetText("MetadataImagePolicy_Fill", "Only fill missing images");
        ((ComboBoxItem)ImagePolicyComboBox.Items[2]).Content =
            GetText("MetadataImagePolicy_Replace", "Replace selected image types");
    }

    private MetadataApplyMode GetApplyMode() =>
        Enum.TryParse<MetadataApplyMode>(
            (ApplyModeComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var mode)
                ? mode
                : MetadataApplyMode.FillMissing;

    private MetadataImagePolicy GetImagePolicy() =>
        Enum.TryParse<MetadataImagePolicy>(
            (ImagePolicyComboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString(),
            out var policy)
                ? policy
                : MetadataImagePolicy.FillMissing;

    private CancellationTokenSource ReplaceCancellation()
    {
        _operationCancellation?.Cancel();
        _operationCancellation?.Dispose();
        _operationCancellation = new CancellationTokenSource();
        return _operationCancellation;
    }

    private void ClearPreview(bool keepCandidateSelection = false)
    {
        _preview = null;
        FieldChanges.Clear();
        Images.Clear();
        ApplyStructureCheckBox.Visibility = Visibility.Collapsed;
        IsPrimaryButtonEnabled = false;
        if (!keepCandidateSelection)
        {
            CandidateList.SelectedItem = null;
        }
    }

    private void UpdateApplyState()
    {
        IsPrimaryButtonEnabled = !_busy && _preview is not null &&
            (FieldChanges.Any(change => change.IsSelected) ||
             Images.Any(image => image.IsSelected));
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        BusyProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        SearchButton.IsEnabled = !busy;
        ReadNfoButton.IsEnabled = !busy;
        QuerySearchBox.IsEnabled = !busy;
        ExternalIdsTextBox.IsEnabled = !busy;
        YearNumberBox.IsEnabled = !busy;
        ProviderComboBox.IsEnabled = !busy;
        CandidateList.IsEnabled = !busy;
        ApplyModeComboBox.IsEnabled = !busy;
        ImagePolicyComboBox.IsEnabled = !busy;
        UpdateApplyState();
    }

    private void ShowError(string message) => ShowStatus(
        GetText("Metadata_Common_Error", "Metadata operation failed"),
        message.StartsWith("CreditAssociation_", StringComparison.Ordinal)
            ? GetText(message.Replace("CreditAssociation_", "Association_"), message) : message,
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
            .Select(message => message.StartsWith("CreditAssociation_", StringComparison.Ordinal) ? _resources.GetString(message.Replace("CreditAssociation_", "Association_")) : message)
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


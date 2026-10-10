using System;
using System.Linq;
using System.Collections.Generic;
using Koukei.UI.Helpers;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Koukei.UI.Dialogs;

public sealed partial class MetadataIdentifyDialog : ContentDialog
{
    public MetadataApplyResult? Result { get; private set; }
    public MetadataIdentifyDialog(IMetadataScraperBus metadata, Guid itemId, string initialQuery,
        int? initialYear = null, string? initialProviderKey = null, string? initialExternalId = null)
    {
        InitializeComponent();
        var resources = new ResourceLoader();
        Title = resources.GetString("MetadataIdentify_Title");
        CloseButtonText = resources.GetString("Metadata_Common_Cancel");
        var view = new MetadataIdentifyView(metadata, itemId, initialQuery, initialYear, initialProviderKey, initialExternalId);
        view.Applied += (_, result) => { Result = result; Hide(); };
        IdentifyScroll.Content = view;
    }
}

public sealed class MetadataCandidateListItem(MetadataCandidate value)
{
    public MetadataCandidate Value { get; } = value;

    public string Title => Value.Name;

    public string ProviderAndYear => Value.Year is { } year
        ? $"{Value.ProviderKey} · {year}"
        : Value.ProviderKey;

    public string ScoreText => Value.IsExactIdMatch
        ? "ID · 100%"
        : Value.MatchScore.ToString("P0", CultureInfo.CurrentCulture);

    public BitmapImage? Image => Uri.TryCreate(Value.PrimaryImageUrl, UriKind.Absolute, out var uri)
        ? new BitmapImage(uri) { DecodePixelWidth = 320 }
        : null;

    public Visibility PlaceholderVisibility => Image is null
        ? Visibility.Visible
        : Visibility.Collapsed;
}

public sealed class MetadataFieldChangeListItem : INotifyPropertyChanged
{
    private bool _isSelected;
    private bool _allowLockedSelection;

    public MetadataFieldChangeListItem(MetadataFieldChange value)
    {
        Value = value;
        _isSelected = value.WillApply && !value.IsLocked;
    }

    public MetadataFieldChange Value { get; }

    public string FieldName => Value.Field.ToString();

    public string CurrentText => Value.CurrentPeople is { } current ? FormatCredits(current, "—") :
        string.IsNullOrWhiteSpace(Value.CurrentValue) ? "—" : Value.CurrentValue;

    public string ProposedText => Value.ProposedPeople is { } proposed ? FormatCredits(proposed, "∅") :
        string.IsNullOrWhiteSpace(Value.ProposedValue) ? "∅" : Value.ProposedValue;

    private string FormatCredits(IReadOnlyList<MetadataCreditPreview> credits, string empty) => credits.Count == 0 ? empty :
        string.Join(Environment.NewLine, credits.Select(credit => string.Join(" · ", new[]
        {
            string.IsNullOrWhiteSpace(credit.CreditedAs) || credit.CreditedAs == credit.Name
                ? credit.Name : credit.CreditedAs + " (" + credit.Name + ")",
            MediaCreditsText.Role(credit.Role, Value.CreditPresentationKind), credit.RoleName
        }.Where(text => !string.IsNullOrWhiteSpace(text)))));

    public string SourceText => Value.IsLocked
        ? $"{Value.ProposedSource} · locked"
        : Value.ProposedSource.ToString();

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            var next = value && (!Value.IsLocked || AllowLockedSelection);
            if (_isSelected == next)
            {
                return;
            }

            _isSelected = next;
            OnPropertyChanged();
        }
    }

    public bool AllowLockedSelection
    {
        get => _allowLockedSelection;
        set
        {
            if (_allowLockedSelection == value)
            {
                return;
            }

            _allowLockedSelection = value;
            if (!value && Value.IsLocked)
            {
                IsSelected = false;
            }

            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class MetadataImageCandidateListItem : INotifyPropertyChanged
{
    private bool _isSelected;

    public MetadataImageCandidateListItem(MetadataImageCandidate value)
    {
        Value = value;
        _isSelected = value.IsSelected;
    }

    public MetadataImageCandidate Value { get; }

    public string TypeText => Value.ImageType;

    public BitmapImage? Image => Uri.TryCreate(Value.Url, UriKind.Absolute, out var uri)
        ? new BitmapImage(uri) { DecodePixelWidth = 440 }
        : null;

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
            {
                return;
            }

            _isSelected = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

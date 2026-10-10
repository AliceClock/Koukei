using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Linq;
using Koukei.Application.Models;
using Microsoft.UI.Xaml.Media;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Helpers;

internal sealed class MediaCreditsViewState
{
    public string SearchText { get; set; } = string.Empty;
    public int FamilyIndex { get; set; }
    public double ScrollOffset { get; set; }
    public Guid? FocusedId { get; set; }
    public long Revision { get; set; } = -1;
    public bool Initialized { get; set; }
    public bool OverviewExpanded { get; set; }
    public List<MediaCreditSectionViewModel> Sections { get; set; } = [];
    public MediaCreditIdentity? Identity { get; set; }
    public int Total { get; set; }
}

internal static class MediaCreditsText
{
    private static readonly ResourceLoader Resources = new();
    public static string Get(string name) => Resources.GetString("Credits_" + name);
    public static string Role(MediaCreditRole role) => Get("Role_" + role);
    public static string Manage(CreditPresentationKind kind) => Resources.GetString("Association_Manage_" + kind);
    public static string Role(MediaCreditRole role, CreditPresentationKind kind) =>
        role == MediaCreditRole.Editor && kind == CreditPresentationKind.Video ? Resources.GetString("Association_FilmEditor") : Role(role);
    public static string Roles(IEnumerable<MediaCreditRole> roles) => string.Join(" · ", roles.Distinct().Select(Role));
    public static string Count(int count) => string.Format(Get("WorkCount"), count);
}

public sealed class MediaCreditCardViewModel : INotifyPropertyChanged
{
    private double _width;
    public MediaCreditCardViewModel(MediaCreditWork work)
    {
        Work = work; Id = work.Id; Name = work.Name; ImagePath = work.ImagePath;
        Metadata = string.Join(" · ", new[] { work.ProductionYear?.ToString(), MediaCreditsText.Get("Family_" + work.Family) }.Where(value => !string.IsNullOrWhiteSpace(value)));
        Roles = string.Join(" · ", work.Credits.Select(credit => string.IsNullOrWhiteSpace(credit.RoleName)
            ? MediaCreditsText.Role(credit.Role) : $"{MediaCreditsText.Role(credit.Role)} · {credit.RoleName}").Distinct());
        AspectRatio = work.Family == MediaCreditWorkFamily.Video ? 1.5 : 1;
        Stretch = Stretch.UniformToFill;
        CanOpen = work.CanOpenDetails;
    }
    public Guid Id { get; }
    public string Name { get; private set; }
    public string? ImagePath { get; private set; }
    public string Metadata { get; private set; }
    public string Roles { get; private set; }
    public string AccessibleName => string.Join(", ", new[] { Name, Metadata, Roles }.Where(value => !string.IsNullOrWhiteSpace(value)));
    public MediaCreditWork? Work { get; private set; }
    public bool CanOpen { get; private set; }
    public Microsoft.UI.Xaml.Visibility PeopleEditVisibility => Work?.Credits.Count > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Stretch Stretch { get; private set; }
    private double AspectRatio { get; set; }
    public double CardWidth => _width;
    public double ArtworkHeight => _width * AspectRatio;
    public void UpdateFrom(MediaCreditCardViewModel source)
    {
        Name = source.Name; ImagePath = source.ImagePath; Metadata = source.Metadata; Roles = source.Roles;
        Work = source.Work; CanOpen = source.CanOpen; Stretch = source.Stretch; AspectRatio = source.AspectRatio;
        SetWidth(source.CardWidth);
        PropertyChanged?.Invoke(this, new(string.Empty));
    }
    public void SetWidth(double value)
    {
        if (Math.Abs(_width - value) < .5) return;
        _width = value;
        PropertyChanged?.Invoke(this, new(nameof(CardWidth)));
        PropertyChanged?.Invoke(this, new(nameof(ArtworkHeight)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class MediaCreditSectionViewModel : INotifyPropertyChanged
{
    public MediaCreditSectionViewModel(MediaCreditSection section, int total) { Section = section; Total = total; }
    public MediaCreditSection Section { get; }
    public string Title => MediaCreditsText.Get("Section_" + Section);
    public int Total { get; set; }
    public string CountText => MediaCreditsText.Count(Total);
    public ObservableCollection<MediaCreditCardViewModel> Items { get; } = [];
    public double HorizontalOffset { get; set; }
    public Guid? FocusedId { get; set; }
    public bool IsLoading { get; set; }
    public bool NeedsRefresh { get; set; } = true;
    public string? NextCursor { get; set; }
    public string? Error { get; set; }
    public bool HasMore => NeedsRefresh || NextCursor is not null;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Notify() => PropertyChanged?.Invoke(this, new(string.Empty));
}

using System;
using System.Collections.Generic;
using System.Linq;
using Koukei.Application.Models;
using Koukei.UI.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.ApplicationModel.Resources;

namespace Koukei.UI.Controls;

public sealed record MediaPersonSummary(Guid Id, string Name, string? ImagePath, string Roles);
public sealed class MediaPersonSummaryGroup(string title, IEnumerable<MediaPersonSummary> rows) : List<MediaPersonSummary>(rows)
{
    public string Title { get; } = title;
    public override string ToString() => Title;
}

public sealed partial class MediaPeopleSection : UserControl
{
    public event EventHandler? EditRequested;
    public event EventHandler<Guid>? PersonRequested;
    public MediaPeopleSection()
    {
        InitializeComponent(); SetCredits([]);
        Heading.Text = new ResourceLoader().GetString("MediaDetail_CastCrewLabel");
    }
    public void SetCredits(IEnumerable<MediaCreditAssociation> credits, CreditPresentationKind kind = CreditPresentationKind.Other)
    {
        var records = credits.ToArray();
        var groups = MediaCreditPresentation.Group(records).Select(group =>
            new MediaPersonSummaryGroup(MediaCreditsText.Role(group.Role, kind), group.People.Select(person =>
                new MediaPersonSummary(person.PersonId, person.DisplayName,
                    records.First(x => x.PersonId == person.PersonId).ImagePath,
                    string.Join(" · ", records.Where(x => x.PersonId == person.PersonId && x.Role == group.Role)
                        .Select(x => x.RoleName).Where(value => !string.IsNullOrWhiteSpace(value)).Distinct()))))).ToArray();
        GroupedPeople.Source = groups;
        People.Visibility = groups.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Manage.Content = MediaCreditsText.Manage(kind);
        Heading.Text = MediaCreditsText.Manage(kind);
    }
    private void Manage_Click(object sender, RoutedEventArgs args) => EditRequested?.Invoke(this, EventArgs.Empty);
    private void Person_Click(object sender, ItemClickEventArgs args)
    { if (args.ClickedItem is MediaPersonSummary person) PersonRequested?.Invoke(this, person.Id); }
}

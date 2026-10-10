using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using Koukei.Application.Models;

namespace Koukei.UI.Helpers;

public sealed record CreditRoleChoice(MediaCreditRole Value, string Name);

public sealed class CreditParticipationDraft(IReadOnlyList<CreditRoleChoice> choices, MediaCreditRole role, string? roleName, string? creditedAs = null, Guid? creditId = null) : INotifyPropertyChanged
{
    public Guid? CreditId { get; } = creditId;
    public IReadOnlyList<CreditRoleChoice> Choices { get; } = choices;
    private CreditRoleChoice _choice = choices.First(x => x.Value == role);
    public CreditRoleChoice Choice { get => _choice; set { _choice = value; PropertyChanged?.Invoke(this, new(nameof(RoleNameHeader))); } }
    public event PropertyChangedEventHandler? PropertyChanged;
    public string RoleNameHeader => new Microsoft.Windows.ApplicationModel.Resources.ResourceLoader().GetString(
        Choice.Value is MediaCreditRole.Actor or MediaCreditRole.GuestStar ? "Association_Character" :
        Choice.Value == MediaCreditRole.Performer ? "Association_Instrument" : "Association_Job");
    public string CreditedAs { get; set; } = creditedAs ?? "";
    public string RoleName { get; set; } = roleName ?? "";
}

public sealed class CreditPersonDraft(Guid id, string name, string? imagePath, bool isNew)
{
    public Guid Id { get; } = id;
    public string Name { get; } = name;
    public string? ImagePath { get; } = imagePath;
    public bool IsNew { get; } = isNew;
    public ObservableCollection<CreditParticipationDraft> Roles { get; } = [];
}

internal sealed class MediaCreditAssociationDraft
{
    public MediaCreditAssociationDraft(MediaCreditAssociationEditor editor, Func<MediaCreditRole, string> roleName)
    {
        Editor = editor;
        Choices = editor.SuggestedRoles.Concat(Enum.GetValues<MediaCreditRole>()).Distinct().Select(x => new CreditRoleChoice(x, roleName(x))).ToArray();
        foreach (var group in editor.Credits.OrderBy(x => x.GroupOrder).ThenBy(x => x.SortOrder).GroupBy(x => x.PersonId))
        {
            var first = group.First();
            var person = new CreditPersonDraft(group.Key, first.Name, first.ImagePath, false);
            foreach (var credit in group.DistinctBy(x => (x.Role, x.RoleName?.Trim().ToUpperInvariant() ?? "")))
                person.Roles.Add(new(Choices, credit.Role, credit.RoleName, credit.CreditedAs, credit.CreditId == Guid.Empty ? null : credit.CreditId));
            People.Add(person);
        }
    }
    public MediaCreditAssociationEditor Editor { get; }
    public IReadOnlyList<CreditRoleChoice> Choices { get; }
    public ObservableCollection<CreditPersonDraft> People { get; } = [];
    public CreditPersonDraft Add(Guid id, string name, string? image, bool isNew)
    {
        var person = People.FirstOrDefault(x => x.Id == id);
        if (person is not null) return person;
        person = new(id, name, image, isNew);
        person.Roles.Add(new(Choices, Choices[0].Value, null));
        People.Add(person); return person;
    }
    public MediaCreditAssociationSave SaveRequest()
    {
        var rows = People.SelectMany(person => person.Roles.Select(role => new MediaCreditAssociationEntry(person.Id,
            person.IsNew ? person.Name : null, role.Choice.Value, string.IsNullOrWhiteSpace(role.RoleName) ? null : role.RoleName.Trim(), string.IsNullOrWhiteSpace(role.CreditedAs) ? null : role.CreditedAs.Trim(), role.CreditId))).ToArray();
        if (rows.DistinctBy(x => (x.PersonId, x.Role, x.RoleName?.ToUpperInvariant() ?? "")).Count() != rows.Length)
            throw new MediaCreditAssociationException("Duplicate");
        return new(Editor.ItemId, Editor.Revision, rows);
    }
    public static void Move<T>(ObservableCollection<T> items, T item, int direction)
    {
        var index = items.IndexOf(item);
        if (index >= 0 && index + direction >= 0 && index + direction < items.Count) items.Move(index, index + direction);
    }
}

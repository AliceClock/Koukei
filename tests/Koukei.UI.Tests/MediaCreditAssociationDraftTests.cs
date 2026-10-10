using Koukei.Application.Models;
using Koukei.UI.Helpers;

namespace Koukei.UI.Tests;

public sealed class MediaCreditAssociationDraftTests
{
    [Fact]
    public void Person_and_role_moves_preserve_ids_and_multiple_roles_in_the_saved_order()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var editor = new MediaCreditAssociationEditor(Guid.NewGuid(), "Film", 1L,
            [new(first, "Same name", null, MediaCreditRole.Actor, "Lead", 0, "Screen name"),
             new(second, "Same name", null, MediaCreditRole.Director, null, 1),
             new(first, "Same name", null, MediaCreditRole.Actor, "Supporting", 2)], [MediaCreditRole.Actor]);
        var draft = new MediaCreditAssociationDraft(editor, role => role.ToString());
        Assert.Equal(2, draft.People.Count);
        Assert.Equal(Enum.GetValues<MediaCreditRole>().Length, draft.Choices.Count);
        var person = draft.People[0];
        Assert.Same(person, draft.Add(first, "Same name", null, false));
        MediaCreditAssociationDraft.Move(person.Roles, person.Roles[1], -1);
        MediaCreditAssociationDraft.Move(draft.People, person, 1);
        var request = draft.SaveRequest();
        Assert.Equal(editor.Revision, request.ExpectedRevision);
        Assert.Equal(new[] { second, first, first }, request.Credits.Select(x => x.PersonId));
        Assert.Equal(new[] { null, "Supporting", "Lead" }, request.Credits.Select(x => x.RoleName));
        Assert.All(request.Credits, x => Assert.Null(x.NewPersonName));
        Assert.Equal("Lead", editor.Credits[0].RoleName);
        Assert.Equal("Screen name", request.Credits.Last().CreditedAs);
    }

    [Fact]
    public void New_person_is_only_a_draft_and_duplicate_participation_is_rejected()
    {
        var editor = new MediaCreditAssociationEditor(Guid.NewGuid(), "Album", 1L, [], [MediaCreditRole.AlbumArtist]);
        var draft = new MediaCreditAssociationDraft(editor, role => role.ToString());
        var person = draft.Add(Guid.NewGuid(), "New person", null, true);
        person.Roles[0].RoleName = " Lead ";
        person.Roles.Add(new(draft.Choices, MediaCreditRole.AlbumArtist, "lead", "Different name"));
        Assert.Equal("Duplicate", Assert.Throws<MediaCreditAssociationException>(() => draft.SaveRequest()).Code);
        person.Roles[1].RoleName = "Other role";
        Assert.All(draft.SaveRequest().Credits, x => Assert.Equal("New person", x.NewPersonName));
        draft.People.Remove(person);
        Assert.Empty(draft.SaveRequest().Credits); Assert.Empty(editor.Credits);
    }
}

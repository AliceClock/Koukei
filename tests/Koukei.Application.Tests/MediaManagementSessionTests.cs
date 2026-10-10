using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;
using Koukei.Tests.Shared;

namespace Koukei.Application.Tests;

public sealed class MediaManagementSessionTests
{
    [Fact]
    public async Task Selecting_all_pages_captures_ids_and_cancellation_keeps_only_completed_pages()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.NewGuid()).ToList();
        var selected = new HashSet<Guid>();
        var calls = 0;
        Task<(IReadOnlyList<Guid> Ids, string? NextCursor)> Load(string? cursor, int take, CancellationToken token)
        {
            calls++;
            var offset = cursor is null ? 0 : int.Parse(cursor);
            IReadOnlyList<Guid> page = ids.Skip(offset).Take(take).ToArray();
            return Task.FromResult((page, offset + page.Count < ids.Count ? (offset + page.Count).ToString() : null));
        }
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(() => ManagementSelectionCollector.CollectAsync(
            Load,
            page => { selected.UnionWith(page); if (selected.Count == 300) cancel.Cancel(); }, cancel.Token));
        Assert.Equal(300, selected.Count);
        Assert.Equal(3, calls);
        calls = 0;
        await ManagementSelectionCollector.CollectAsync(
            Load,
            page => selected.UnionWith(page), TestContext.Current.CancellationToken);
        Assert.Equal(1000, selected.Count);
        Assert.Equal(10, calls);
        ids.Add(Guid.NewGuid());
        Assert.Equal(1000, selected.Count);
    }

    [Fact]
    public void A_conflict_remains_blocking_across_multiple_refreshes_until_explicitly_resolved()
    {
        var original = new MetadataItemEditor { Name = "Original", IndexNumber = 1 };
        var draft = new ManagementMetadataDraft { Baseline = original, Values = ManagementMetadataDraft.Snapshot(original) };
        draft.Values["IndexNumber"] = "9";
        var concurrent = original with { IndexNumber = 2 };
        draft.Reconcile(concurrent);
        draft.Reconcile(concurrent with { Name = "Updated title" });
        Assert.Contains("IndexNumber", draft.Conflicts);
        Assert.Equal("Updated title", draft.Values["Name"]);
        draft.Resolve("IndexNumber", true);
        Assert.Empty(draft.Conflicts);
        Assert.Equal("9", draft.Values["IndexNumber"]);
    }

    [Fact]
    public void Opening_an_item_does_not_change_checks_and_batch_uses_a_snapshot()
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var session = new MediaManagementSession { CheckedIds = [first, second] };
        session.Open(first);
        Assert.Equal(2, session.CheckedIds.Count);
        Assert.Equal(new[] { first }, session.EditingIds);
        session.BeginBatch(); session.CheckedIds.Clear();
        Assert.Equal(2, session.EditingIds.Count());
    }

    [Fact]
    public void Three_way_merge_updates_untouched_fields_and_preserves_conflicting_raw_input()
    {
        var original = new MetadataItemEditor { ItemId = Guid.NewGuid(), Name = "Original", Album = "Old album", IndexNumber = 1 };
        var draft = new ManagementMetadataDraft { Baseline = original, Values = ManagementMetadataDraft.Snapshot(original) };
        draft.Values["Name"] = ""; // Invalid input is still a recoverable edit.
        draft.Values["IndexNumber"] = "1.";
        draft.Reconcile(original with { Album = "New album", IndexNumber = 2 });
        Assert.Equal("", draft.Values["Name"]);
        Assert.Equal("New album", draft.Values["Album"]);
        Assert.Contains("IndexNumber", draft.Conflicts);
        draft.Resolve("IndexNumber", false);
        Assert.Equal("2", draft.Values["IndexNumber"]);
        Assert.Empty(draft.Conflicts);
        Assert.True(draft.HasChanges);
    }

    [Fact]
    public void Identical_concurrent_edits_are_already_saved_but_locks_are_preserved()
    {
        var original = new MetadataItemEditor { Name = "Old" };
        var draft = new ManagementMetadataDraft { Baseline = original, Values = ManagementMetadataDraft.Snapshot(original) };
        draft.Values["Name"] = "New";
        draft.Values["Lock_Name"] = "True";
        draft.Reconcile(original with { Name = "New" });
        Assert.Empty(draft.Conflicts);
        Assert.True(draft.HasChanges);
        Assert.Equal("True", draft.Values["Lock_Name"]);
    }

    [Fact]
    public void Partial_commit_keeps_failed_drafts_and_resolves_shared_created_targets()
    {
        var success = Guid.NewGuid(); var failure = Guid.NewGuid(); var hidden = Guid.NewGuid(); var target = Guid.NewGuid();
        var session = new MediaManagementSession { CheckedIds = [success, failure], OrganizationDrafts = new()
        {
            [success] = new() { CollectionDraftKey = "new-album" },
            [failure] = new() { CollectionDraftKey = "new-album", ExpectedRevision = "old" },
            [hidden] = new() { CollectionDraftKey = "new-album" }
        } };
        session.ApplyReceipt([success, failure], new MediaOrganizationCommitResult
        {
            CommittedCount = 1, ExcludedCount = 1, CreatedTargets = new Dictionary<string, Guid> { ["new-album"] = target },
            Conflicts = [new() { ItemId = failure, ConflictMessage = "Changed elsewhere" }]
        });
        Assert.False(session.OrganizationDrafts.ContainsKey(success));
        Assert.Equal(2, session.CheckedIds.Count);
        Assert.All(session.OrganizationDrafts.Values, draft => { Assert.Equal(target, draft.CollectionExistingId); Assert.Null(draft.CollectionDraftKey); });
        Assert.Equal("old", session.OrganizationDrafts[failure].ExpectedRevision);
        Assert.Equal("Changed elsewhere", session.OrganizationDrafts[failure].Error);
    }

    [Fact]
    public void Rebase_does_not_allow_grouping_to_overwrite_a_newer_edited_number()
    {
        var original = new MediaOrganizationInboxItem { ItemId = Guid.NewGuid(), IndexNumber = 1, ParentIndexNumber = 2, Revision = "old" };
        var draft = MediaOrganizationDraft.From(original);
        draft.IndexNumber = 5; draft.IndexNumberTouched = true;
        draft.Rebase(new MediaOrganizationInboxItem { ItemId = original.ItemId, IndexNumber = 3, ParentIndexNumber = 4, Revision = "new" });
        Assert.Equal(5, draft.IndexNumber);
        Assert.Equal(4, draft.ParentIndexNumber);
        Assert.Contains("IndexNumber", draft.Conflicts);
        Assert.Equal("old", draft.ExpectedRevision);
    }

    [Fact]
    public async Task View_state_roundtrips_without_information_edits_and_recovers_backup()
    {
        using var directory = new TempDirectory("management-drafts");
        var path = Path.Combine(directory.Path, "workspace.json");
        var store = new MediaManagementDraftStore(path);
        var id = Guid.NewGuid();
        var original = new MetadataItemEditor { ItemId = id, Name = "Before", Revision = 1L, LockedFields = new HashSet<MetadataField> { MetadataField.Name } };
        var session = new MediaManagementSession
        {
            ActiveItemId = id, CheckedIds = [id, Guid.NewGuid()], Search = "hidden", View = MediaManagementView.Preview,
            MetadataDrafts = new() { [id] = new() { Baseline = original, Values = new() { ["Name"] = "", ["ProductionYear"] = "20e" } } },
            OrganizationDrafts = new() { [id] = new() { IndexNumber = 3, RawNumbers = new() { ["IndexNumber"] = "3e" } } }
        };
        await store.SaveAsync(session);
        var restored = Assert.IsType<MediaManagementSession>(await store.LoadAsync());
        Assert.Equal(MediaManagementView.List, restored.View);
        Assert.Equal(2, restored.CheckedIds.Count);
        Assert.Equal("hidden", restored.Search);
        Assert.Empty(restored.MetadataDrafts);
        Assert.Empty(restored.OrganizationDrafts);
        var serialized = await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken);
        Assert.DoesNotContain("MetadataDrafts", serialized, StringComparison.Ordinal);
        Assert.DoesNotContain("OrganizationDrafts", serialized, StringComparison.Ordinal);
        await store.SaveAsync(session);
        await File.WriteAllTextAsync(path, "broken", TestContext.Current.CancellationToken);
        Assert.NotNull(await store.LoadAsync());
    }
}


using System.Runtime.CompilerServices;
using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class MediaImportWorkflowTests
{
    private static MediaImportGroupViewModel Ready(string title)
    {
        var group = new MediaImportGroupViewModel { Title = title };
        var version = new MediaImportVersionViewModel();
        var file = new MediaImportFileViewModel(Path.Combine(Path.GetTempPath(), title + ".avi"));
        file.SetState(MediaImportFileState.Ready, "Ready");
        version.Files.Add(file); group.AttachVersion(version);
        return group;
    }

    [Fact]
    public void Hidden_selection_controls_commit_scope_and_never_falls_back_to_all()
    {
        var session = new MediaImportSessionViewModel();
        var first = Ready("first"); var second = Ready("second");
        session.Add(first); session.Add(second);
        session.CheckedGroupIds.Add(first.Id);
        session.SearchText = "second";
        Assert.Same(second, Assert.Single(session.VisibleGroups));
        Assert.Same(first, Assert.Single(session.GetCommitScope()));
        first.Files[0].SetState(MediaImportFileState.Failed, "Failure");
        Assert.Empty(session.GetCommitScope());
        session.CheckedGroupIds.Clear();
        Assert.Same(second, Assert.Single(session.GetCommitScope()));
    }

    [Fact]
    public void Metadata_attention_does_not_change_successful_import_state()
    {
        var session = new MediaImportSessionViewModel();
        var group = Ready("movie");
        group.Files[0].SetState(MediaImportFileState.Imported, "Imported");
        group.MetadataState = MediaImportMetadataState.Review;
        session.Add(group); session.Filter = MediaImportGroupFilter.Attention;
        Assert.Same(group, Assert.Single(session.VisibleGroups));
        Assert.True(group.IsImported); Assert.False(group.NeedsAttention);
        group.MetadataState = MediaImportMetadataState.KeptLocal;
        session.Refresh(); Assert.Empty(session.VisibleGroups);
    }

    [Fact]
    public async Task Discovery_displays_before_enumeration_finishes_and_limits_workers()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var firstDisplayed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishEnumeration = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var active = 0; var maximum = 0; var count = 0;
        async IAsyncEnumerable<string> Source([EnumeratorCancellation] CancellationToken token = default)
        {
            yield return "first";
            await finishEnumeration.Task.WaitAsync(token);
            for (var index = 0; index < 250; index++) yield return index.ToString();
        }
        var task = MediaImportDiscoveryPipeline.RunAsync(Source(stop.Token), batch =>
        {
            Assert.InRange(batch.Count, 1, 32); firstDisplayed.TrySetResult(); return batch;
        }, async (_, token) =>
        {
            var current = Interlocked.Increment(ref active);
            InterlockedExtensionsMax(ref maximum, current);
            try { await Task.Delay(1, token); Interlocked.Increment(ref count); }
            finally { Interlocked.Decrement(ref active); }
        }, stop.Token);
        await firstDisplayed.Task.WaitAsync(stop.Token);
        Assert.False(task.IsCompleted);
        finishEnumeration.SetResult();
        await task;
        Assert.Equal(251, count); Assert.InRange(maximum, 1, 2);
    }

    private static void InterlockedExtensionsMax(ref int target, int value)
    {
        int previous;
        do { previous = Volatile.Read(ref target); if (previous >= value) return; }
        while (Interlocked.CompareExchange(ref target, value, previous) != previous);
    }

    [Fact]
    public void Recovery_reconciles_commits_file_changes_and_missing_targets()
    {
        var id = Guid.NewGuid();
        var saved = new MediaImportFileDraft { State = MediaImportFileState.Importing, Probe = new MediaFileProbeResult() };
        Assert.Equal(MediaImportRestoreDisposition.Committed, MediaImportDraftReconciler.Evaluate(saved, id, true, true));
        Assert.Equal(MediaImportRestoreDisposition.Ready, MediaImportDraftReconciler.Evaluate(saved, null, true, true));
        Assert.Equal(MediaImportRestoreDisposition.Reprobe, MediaImportDraftReconciler.Evaluate(saved, null, true, false));
        Assert.Equal(MediaImportRestoreDisposition.MissingSource, MediaImportDraftReconciler.Evaluate(saved, null, false, false));
        saved.State = MediaImportFileState.Imported;
        saved.CommittedId = id;
        Assert.Equal(MediaImportRestoreDisposition.MissingItem, MediaImportDraftReconciler.Evaluate(saved, null, true, true));
        Assert.Equal(MediaImportRestoreDisposition.ChangedOwner, MediaImportDraftReconciler.Evaluate(saved, Guid.NewGuid(), true, true));
        Assert.Equal(MediaImportRestoreDisposition.Committed, MediaImportDraftReconciler.Evaluate(saved, id, true, false));
    }

    [Fact]
    public async Task Draft_round_trip_preserves_identity_versions_edits_and_context()
    {
        var directory = Path.Combine(Path.GetTempPath(), "KoukeiDraftTests", Guid.NewGuid().ToString("N"));
        try
        {
            var context = new MediaImportContext(MediaLibraryItemKind.Video, null, Guid.NewGuid(), null);
            var group = Ready("edited title"); group.Versions[0].EditionName = "Director";
            group.Files[0].PartIndex = 2;
            group.Files[0].Probe = new MediaFileProbeResult { Path = group.Files[0].Path, Duration = TimeSpan.FromSeconds(12) };
            group.Files[0].SetState(MediaImportFileState.Importing, "Importing");
            var store = new MediaImportDraftStore(directory);
            await store.DeleteAsync(context);
            Assert.Null(await store.LoadAsync(context));
            Assert.False(Directory.Exists(directory));
            await store.SaveAsync(new MediaImportDraft { Context = context, Groups = [MediaImportGroupDraft.Capture(group)], CheckedIds = [group.Id], Search = "edited", ShowEditor = true });
            var saved = Assert.IsType<MediaImportDraft>(await store.LoadAsync(context));
            var restored = Assert.Single(saved.Groups).Restore();
            Assert.Equal(group.Id, restored.Id); Assert.Equal(group.Versions[0].Id, restored.Versions[0].Id);
            Assert.Equal(group.Files[0].Id, restored.Files[0].Id); Assert.Equal(2, restored.Files[0].PartIndex);
            Assert.Equal(TimeSpan.FromSeconds(12), restored.Files[0].Probe!.Duration);
            Assert.Equal("Director", restored.Versions[0].EditionName); Assert.Equal("edited title", restored.Title);
            Assert.Equal(MediaImportFileState.Pending, restored.Files[0].State);
            Assert.Contains(group.Id, saved.CheckedIds); Assert.True(saved.ShowEditor);
            Assert.Null(await store.LoadAsync(context with { PlaylistId = Guid.NewGuid() }));
            // A damaged last write falls back to the previous atomic snapshot.
            await store.SaveAsync(saved);
            await File.WriteAllTextAsync(Directory.GetFiles(directory, "*.json").Single(), "broken", TestContext.Current.CancellationToken);
            Assert.NotNull(await store.LoadAsync(context));
            await store.DeleteAsync(context); Assert.Empty(await store.ListAsync());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Canceled_discovery_does_not_deliver_late_batches()
    {
        using var stop = new CancellationTokenSource();
        var batches = 0;
        async IAsyncEnumerable<string> Source([EnumeratorCancellation] CancellationToken token = default)
        {
            for (var index = 0; index < 1000; index++) { token.ThrowIfCancellationRequested(); yield return index.ToString(); await Task.Yield(); }
        }
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaImportDiscoveryPipeline.RunAsync(Source(stop.Token), batch =>
        { batches++; stop.Cancel(); return batch; }, (_, _) => Task.CompletedTask, stop.Token));
        Assert.Equal(1, batches);
    }
}

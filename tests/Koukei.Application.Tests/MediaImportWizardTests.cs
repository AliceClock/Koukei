using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;
using Koukei.Tests.Shared;

namespace Koukei.Application.Tests;

public sealed class MediaImportWizardTests
{
    [Fact]
    public void Legacy_type_step_restores_to_sources_without_losing_default_category()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Restore(new MediaImportDraft
        {
            Context = new MediaImportContext(MediaLibraryItemKind.Unknown, null, null, null),
            WizardStep = MediaImportWizardStep.Type,
            WizardCategory = MediaLibraryCategory.Movie
        });
        Assert.Equal(MediaImportWizardStep.Sources, wizard.Step);
        Assert.Equal(MediaLibraryCategory.Movie, wizard.Category);
        Assert.True(wizard.CanSelectType);
        Assert.False(wizard.HasAnalyzed);
    }
    [Fact]
    public async Task Rescan_requeues_saved_folder_and_round_trips_new_only_intent()
    {
        using var temp = new TempDirectory("scan-draft");
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.StageScanFolder(temp.Path);
        var source = Assert.Single(wizard.Sources);
        source.State = MediaImportSourceState.Completed; source.HasStarted = true;
        wizard.StageScanFolder(temp.Path);
        Assert.Single(wizard.Sources); Assert.True(source.OnlyNewFiles); Assert.True(source.IncludeSubdirectories);
        Assert.Equal(MediaImportSourceState.Pending, source.State); Assert.False(source.HasStarted);
        var context = new MediaImportContext(MediaLibraryItemKind.Unknown, null, null, null);
        var store = new MediaImportDraftStore(Path.Combine(temp.Path, "drafts"));
        await store.SaveAsync(new MediaImportDraft { Context = context, WizardSources = [source.Capture()],
            Sources = [new() { Path = temp.Path, IncludeSubdirectories = true, OnlyNewFiles = true }] });
        var saved = (await store.LoadAsync(context))!;
        var restored = new MediaImportWizard(MediaLibraryItemKind.Unknown, null); restored.Restore(saved);
        Assert.True(Assert.Single(restored.Sources).OnlyNewFiles); Assert.True(Assert.Single(saved.Sources).OnlyNewFiles);
    }

    private static string SourcePath(string name) => Path.Combine(Path.GetTempPath(), "koukei-wizard-test", name);

    [Fact]
    public void General_entry_defaults_to_mixed_and_category_entry_skips_type_selection()
    {
        var mixed = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        Assert.Equal(MediaImportWizardStep.Sources, mixed.Step);
        Assert.Null(mixed.Category);
        Assert.Equal(MediaLibraryItemKind.Unknown, mixed.EffectiveFamily);
        var movie = new MediaImportWizard(MediaLibraryItemKind.Video, MediaLibraryCategory.Movie);
        Assert.Equal(MediaImportWizardStep.Sources, movie.Step);
        Assert.False(movie.SelectType(MediaLibraryCategory.Music));
        Assert.Equal(MediaLibraryCategory.Movie, movie.Category);
    }

    [Fact]
    public void Type_selection_respects_entry_family_and_mixed_clears_only_the_default()
    {
        var audio = new MediaImportWizard(MediaLibraryItemKind.Audio, null);
        Assert.False(audio.SelectType(MediaLibraryCategory.Movie));
        Assert.True(audio.SelectType(MediaLibraryCategory.AudioBook));
        Assert.True(audio.SelectType(null));
        Assert.Equal(MediaLibraryItemKind.Audio, audio.EffectiveFamily);
        var mixed = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        Assert.True(mixed.SelectType(MediaLibraryCategory.TvEpisode));
        Assert.Equal(MediaLibraryItemKind.Video, mixed.EffectiveFamily);
    }

    [Fact]
    public void Staging_nonexistent_paths_never_analyzes_and_removal_keeps_the_file()
    {
        using var directory = new TempDirectory("wizard-staging");
        var file = Path.Combine(directory.Path, "sample.mp4");
        File.WriteAllText(file, "fixture");
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        Assert.True(wizard.Stage(file, false));
        Assert.True(wizard.Stage(Path.Combine(directory.Path, "missing"), true));
        Assert.False(wizard.HasAnalyzed);
        Assert.Equal(MediaImportWizardStep.Sources, wizard.Step);
        Assert.All(wizard.Sources, source => Assert.Equal(MediaImportSourceState.Pending, source.State));
        Assert.All(wizard.Sources, source => Assert.False(source.IncludeSubdirectories));
        Assert.True(wizard.Remove(wizard.Sources[0]));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Equivalent_paths_are_deduplicated_but_nested_sources_are_preserved()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        Assert.True(wizard.Stage(SourcePath("movies"), true));
        Assert.False(wizard.Stage(SourcePath("MOVIES") + Path.DirectorySeparatorChar, true));
        Assert.True(wizard.Stage(SourcePath(Path.Combine("movies", "season")), true));
        Assert.Equal(2, wizard.Sources.Count);
    }

    [Fact]
    public async Task Next_analyzes_sequentially_and_returning_to_sources_does_not_replay_completed_work()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.SelectType(MediaLibraryCategory.Movie);
        wizard.Stage(SourcePath("first"), true);
        var seen = new List<string>();
        Task<bool> Analyze(MediaImportWizardSource source)
        {
            Assert.Equal(MediaImportWizardStep.Review, wizard.Step);
            Assert.True(wizard.IsBusy);
            Assert.False(wizard.SelectType(MediaLibraryCategory.Music));
            Assert.False(wizard.Remove(source));
            seen.Add(source.Path);
            return Task.FromResult(true);
        }
        await wizard.AnalyzeAsync(Analyze, () => Task.CompletedTask);
        Assert.False(wizard.IsBusy);
        Assert.False(wizard.CanSelectType);
        wizard.Stage(SourcePath("second.mp4"), false);
        await wizard.AnalyzeAsync(Analyze, () => Task.CompletedTask);
        Assert.Equal(new[] { SourcePath("first"), SourcePath("second.mp4") }, seen);
        Assert.False(wizard.HasPendingSources);
    }

    [Fact]
    public async Task Stop_preserves_remaining_sources_and_a_second_start_cannot_overlap()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Stage(SourcePath("first"), true);
        wizard.Stage(SourcePath("second"), true);
        var calls = 0;
        await wizard.AnalyzeAsync(async source =>
        {
            calls++;
            await wizard.AnalyzeAsync(_ => throw new InvalidOperationException("Overlapping scan"), () => Task.CompletedTask);
            Assert.False(wizard.Stage(SourcePath("third"), true));
            wizard.Stop();
            return false;
        }, () => Task.CompletedTask);
        Assert.Equal(1, calls);
        Assert.Equal(MediaImportSourceState.Interrupted, wizard.Sources[0].State);
        Assert.Equal(MediaImportSourceState.Pending, wizard.Sources[1].State);
        await wizard.AnalyzeAsync(_ => { calls++; return Task.FromResult(true); }, () => Task.CompletedTask);
        Assert.Equal(3, calls);
        Assert.False(wizard.HasPendingSources);
    }

    [Fact]
    public async Task Stop_during_checkpoint_does_not_start_another_scan()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Stage(SourcePath("first"), true);
        await wizard.AnalyzeAsync(_ => throw new InvalidOperationException("Should not scan"), () =>
        {
            wizard.Stop();
            return Task.CompletedTask;
        });
        Assert.Equal(MediaImportSourceState.Interrupted, wizard.Sources[0].State);
        Assert.False(wizard.IsBusy);
    }

    [Fact]
    public async Task Unavailable_source_can_be_retried_or_skipped_without_losing_other_sources()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Stage(SourcePath("missing"), true);
        wizard.Stage(SourcePath("valid"), true);
        await wizard.AnalyzeAsync(source => source.Path.EndsWith("missing")
            ? throw new DirectoryNotFoundException("offline") : Task.FromResult(true), () => Task.CompletedTask);
        Assert.Equal(MediaImportSourceState.Failed, wizard.Sources[0].State);
        Assert.Equal("offline", wizard.Sources[0].ErrorMessage);
        Assert.Equal(MediaImportSourceState.Completed, wizard.Sources[1].State);
        Assert.True(wizard.Skip(wizard.Sources[0]));
        Assert.False(wizard.HasPendingSources);
        await wizard.AnalyzeAsync(_ => throw new InvalidOperationException("Skipped sources must not replay"), () => Task.CompletedTask);
    }

    [Fact]
    public async Task Failed_checkpoint_stops_analysis_and_releases_the_busy_guard()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Stage(SourcePath("first"), true);
        await Assert.ThrowsAsync<IOException>(() => wizard.AnalyzeAsync(
            _ => throw new InvalidOperationException("Should not scan"), () => throw new IOException("disk full")));
        Assert.False(wizard.IsBusy);
        Assert.Equal(MediaImportSourceState.Interrupted, wizard.Sources[0].State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Version_one_drafts_restore_to_sources_or_review_without_running_work(bool hasGroups)
    {
        using var directory = new TempDirectory("wizard-v1");
        var store = new MediaImportDraftStore(directory.Path);
        var context = new MediaImportContext(MediaLibraryItemKind.Video, null, null, null);
        await WriteLegacyDraftAsync(store, directory.Path, context, new
        {
            Version = 1, Context = context,
            Sources = new[] { new { Path = SourcePath("movies"), IncludeSubdirectories = true, Completed = false } },
            Groups = hasGroups ? new object[] { new { Title = "saved edit" } } : Array.Empty<object>()
        });
        var restored = Assert.IsType<MediaImportDraft>(await store.LoadAsync(context));
        Assert.Equal(5, restored.Version);
        var wizard = new MediaImportWizard(context.Family, context.Category);
        wizard.Restore(restored);
        Assert.Equal(hasGroups ? MediaImportWizardStep.Review : MediaImportWizardStep.Sources, wizard.Step);
        Assert.Equal(MediaImportSourceState.Interrupted, Assert.Single(wizard.Sources).State);
        Assert.True(wizard.Sources[0].IncludeSubdirectories);
        Assert.False(wizard.IsBusy);
    }

    [Fact]
    public async Task Version_two_roundtrips_staged_sources_and_recovers_inflight_sources_as_interrupted()
    {
        using var directory = new TempDirectory("wizard-v2");
        var store = new MediaImportDraftStore(directory.Path);
        var context = new MediaImportContext(MediaLibraryItemKind.Unknown, null, null, null);
        object LegacyPayload(MediaImportSourceState state) => new
        {
            Version = 2, Context = context, WizardStep = MediaImportWizardStep.Sources,
            WizardCategory = MediaLibraryCategory.TvEpisode,
            WizardSources = new[] { new { Path = SourcePath("series"), IsFolder = true, IncludeSubdirectories = true, State = state } }
        };
        await WriteLegacyDraftAsync(store, directory.Path, context, LegacyPayload(MediaImportSourceState.Pending));
        var draft = Assert.IsType<MediaImportDraft>(await store.LoadAsync(context));
        var wizard = new MediaImportWizard(context.Family, context.Category);
        wizard.Restore(draft);
        Assert.True(wizard.CanSelectType);
        Assert.Equal(MediaLibraryCategory.TvEpisode, wizard.Category);
        Assert.True(Assert.Single(wizard.Sources).CanChangeRecursion);
        await WriteLegacyDraftAsync(store, directory.Path, context, LegacyPayload(MediaImportSourceState.Analyzing));
        draft = Assert.IsType<MediaImportDraft>(await store.LoadAsync(context));
        Assert.True(draft.WizardSources[0].HasStarted);
        wizard.Restore(draft);
        Assert.Equal(MediaImportSourceState.Interrupted, wizard.Sources[0].State);
        Assert.False(wizard.CanSelectType);
    }

    [Fact]
    public async Task Expansion_is_staged_and_cannot_make_an_analyzed_source_removable()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Video, null);
        wizard.Stage(SourcePath("movies"), true);
        var source = Assert.Single(wizard.Sources);
        var calls = 0;
        await wizard.AnalyzeAsync(_ => { calls++; return Task.FromResult(true); }, () => Task.CompletedTask);
        Assert.True(source.CanExpand);
        Assert.True(wizard.Expand(source));
        Assert.Equal(1, calls);
        Assert.True(source.HasStarted);
        Assert.True(source.IncludeSubdirectories);
        Assert.Equal(MediaImportSourceState.Pending, source.State);
        Assert.False(wizard.Remove(source));
        Assert.False(source.CanChangeRecursion);
        Assert.False(wizard.Expand(source));
        await wizard.AnalyzeAsync(_ => { calls++; return Task.FromResult(true); }, () => Task.CompletedTask);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Source_retry_is_scoped_and_batch_progress_restarts_for_each_operation()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Unknown, null);
        wizard.Stage(SourcePath("first"), true);
        wizard.Stage(SourcePath("second"), true);
        var target = wizard.Sources[0];
        await wizard.AnalyzeAsync(_ => throw new IOException("offline"), () => Task.CompletedTask, target);
        Assert.Equal(MediaImportSourceState.Failed, target.State);
        Assert.False(wizard.Sources[1].HasStarted);
        await wizard.AnalyzeAsync(source =>
        {
            Assert.Same(target, source);
            Assert.Same(target, wizard.CurrentSource);
            Assert.Equal(1, wizard.BatchSourceCount);
            Assert.Equal(1, wizard.BatchSourceIndex);
            return Task.FromResult(true);
        }, () => Task.CompletedTask, target);
        Assert.Equal(MediaImportSourceState.Pending, wizard.Sources[1].State);
        Assert.True(wizard.HasPendingSources);
    }

    [Fact]
    public void Source_scope_respects_directory_boundaries_and_recursion()
    {
        var source = new MediaImportWizardSource { Path = SourcePath("movie"), IsFolder = true };
        Assert.True(source.ContainsPath(SourcePath("movie/one.mp4")));
        Assert.False(source.ContainsPath(SourcePath("movie/sub/two.mp4")));
        source.IncludeSubdirectories = true;
        Assert.True(source.ContainsPath(SourcePath("movie/sub/two.mp4")));
        Assert.False(source.ContainsPath(SourcePath("movies/two.mp4")));
        var file = new MediaImportWizardSource { Path = SourcePath("one.mp4") };
        Assert.True(file.ContainsPath(SourcePath("ONE.MP4")));
        Assert.False(file.ContainsPath(SourcePath("two.mp4")));
    }

    [Fact]
    public async Task V3_preserves_expansion_and_exclusion_paths_without_resuming_analysis()
    {
        using var directory = new TempDirectory("wizard-v3");
        var store = new MediaImportDraftStore(directory.Path);
        var context = new MediaImportContext(MediaLibraryItemKind.Unknown, null, null, null);
        await WriteLegacyDraftAsync(store, directory.Path, context, new
        {
            Version = 3, Context = context, WizardHasAnalyzed = true, WizardStep = MediaImportWizardStep.Sources,
            WizardSources = new[] { new { Path = SourcePath("movies"), IsFolder = true, IncludeSubdirectories = true, HasStarted = true } },
            ExcludedPaths = new[] { SourcePath("movies/removed.mp4") }
        });
        var draft = Assert.IsType<MediaImportDraft>(await store.LoadAsync(context));
        Assert.Equal(5, draft.Version);
        Assert.Contains(MediaImportWizardSource.NormalizePath(SourcePath("MOVIES/REMOVED.MP4")), draft.ExcludedPaths, StringComparer.OrdinalIgnoreCase);
        var wizard = new MediaImportWizard(context.Family, context.Category);
        wizard.Restore(draft);
        var source = Assert.Single(wizard.Sources);
        Assert.True(source.IncludeSubdirectories);
        Assert.False(source.CanRemove);
        Assert.False(wizard.IsBusy);
        Assert.Equal(MediaImportSourceState.Pending, source.State);
    }

    [Fact]
    public async Task Explicit_readding_a_file_reuses_its_source_and_waits_for_analysis()
    {
        var wizard = new MediaImportWizard(MediaLibraryItemKind.Video, null);
        wizard.Stage(SourcePath("one.mp4"), false);
        await wizard.AnalyzeAsync(_ => Task.FromResult(true), () => Task.CompletedTask);
        var source = Assert.Single(wizard.Sources);
        wizard.RequeueFile(SourcePath("ONE.MP4"));
        Assert.Same(source, Assert.Single(wizard.Sources));
        Assert.True(source.HasStarted);
        Assert.Equal(MediaImportSourceState.Pending, source.State);
        Assert.False(source.CanRemove);
    }

    [Fact]
    public void Rescanning_preserves_known_paths_and_explicit_exclusions_until_reincluded()
    {
        var paths = new MediaImportPathRegistry();
        Assert.True(paths.TryAdd("  " + SourcePath("movies/one.mp4") + "  "));
        Assert.False(paths.TryAdd(SourcePath("MOVIES/ONE.MP4")));
        Assert.True(paths.Remove(SourcePath("movies/one.mp4")));
        Assert.True(paths.TryAdd(SourcePath("movies/one.mp4")));
        paths.Exclude(SourcePath("movies/one.mp4"));
        Assert.False(paths.TryAdd(SourcePath("MOVIES/ONE.MP4")));
        Assert.True(paths.TryAdd(SourcePath("movies/sub/two.mp4")));
        var restored = new MediaImportPathRegistry();
        restored.ExcludedPaths.UnionWith(paths.ExcludedPaths);
        Assert.False(restored.TryAdd(SourcePath("movies/one.mp4")));
        Assert.True(restored.Reinclude(SourcePath("MOVIES/ONE.MP4")));
        Assert.True(restored.TryAdd(SourcePath("movies/one.mp4")));
    }
    private static async Task WriteLegacyDraftAsync(MediaImportDraftStore store, string directory, MediaImportContext context, object payload)
    {
        // Obtain the context-keyed filename, then replace the modern document with an explicit legacy payload.
        await store.SaveAsync(new() { Context = context });
        var path = Assert.Single(Directory.EnumerateFiles(directory, "*.json"));
        await File.WriteAllTextAsync(path, System.Text.Json.JsonSerializer.Serialize(payload), TestContext.Current.CancellationToken);
    }

}

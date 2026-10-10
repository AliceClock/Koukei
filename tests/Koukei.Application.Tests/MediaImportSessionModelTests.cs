using Koukei.Application.Models;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class MediaImportSessionModelTests
{
    [Fact]
    public void Probe_completion_notifies_artwork_bindings_of_detected_media_kind()
    {
        var group = CreateReadyGroup("Preview.avi");
        var changes = new List<string?>();
        group.PropertyChanged += (_, args) => changes.Add(args.PropertyName);

        group.DetectedKind = MediaLibraryItemKind.Video;
        group.RefreshAggregate();

        Assert.Contains(nameof(group.DetectedKind), changes);
        Assert.Contains(nameof(group.DisplayPath), changes);
    }

    [Fact]
    public void Empty_queue_has_no_statistics_to_display()
    {
        Assert.Equal(new MediaImportSessionStatistics(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0),
            new MediaImportSessionViewModel().Statistics);
    }

    [Fact]
    public void Queue_statistics_distinguish_media_from_files_and_ignore_view_filters()
    {
        var session = new MediaImportSessionViewModel();
        var first = CreateReadyGroup("First.mkv");
        var second = CreateReadyGroup("Second.mkv");
        var extraVersion = new MediaImportVersionViewModel();
        var extraFile = new MediaImportFileViewModel("First.DirectorsCut.mkv");
        extraFile.SetState(MediaImportFileState.Ready, "Ready");
        extraVersion.Files.Add(extraFile);
        first.AttachVersion(extraVersion);
        session.Add(first);
        session.Add(second);
        var statistics = session.Statistics;
        Assert.Equal(2, statistics.ItemCount);
        Assert.Equal(3, statistics.FileCount);
        session.SearchText = "First";
        session.SelectedGroup = first;
        session.Filter = MediaImportGroupFilter.Completed;
        Assert.Empty(session.VisibleGroups);
        Assert.Equal(statistics, session.Statistics);
    }

    [Fact]
    public void Filtered_statistics_count_only_matching_media_and_their_files()
    {
        var session = new MediaImportSessionViewModel();
        var ready = CreateReadyGroup("Ready.mkv");
        var completed = CreateReadyGroup("Completed.mkv");
        completed.Files[0].SetState(MediaImportFileState.Imported, "Added");
        session.Add(ready);
        session.Add(completed);

        session.Filter = MediaImportGroupFilter.Completed;
        Assert.Equal(new MediaImportSessionStatistics(1, 1, 0, 0, 0, 0, 1, 0, 1, 0, 0),
            MediaImportSessionStatistics.Create(session.VisibleGroups));
        session.SearchText = "Ready";
        Assert.Equal(0, MediaImportSessionStatistics.Create(session.VisibleGroups).ItemCount);
        session.Filter = MediaImportGroupFilter.All;
        Assert.Equal(1, MediaImportSessionStatistics.Create(session.VisibleGroups).ReadyCount);
        Assert.Equal(2, session.Statistics.ItemCount);
    }

    [Fact]
    public void Summary_states_are_exclusive_and_ignored_validation_is_not_counted_as_failure()
    {
        var ready = CreateReadyGroup("Ready.mkv");
        var attention = CreateReadyGroup("Invalid.mkv");
        attention.SetValidation("Enter a title");
        var preparing = CreateReadyGroup("Analyzing.mkv");
        preparing.Files[0].SetState(MediaImportFileState.Probing, "Analyzing");
        var importing = CreateReadyGroup("Adding.mkv");
        importing.Files[0].SetState(MediaImportFileState.Importing, "Adding");
        var nextPart = new MediaImportFileViewModel("Adding.Part2.mkv");
        nextPart.SetState(MediaImportFileState.Ready, "Ready");
        importing.AddFile(importing.Versions[0], nextPart);
        var completed = CreateReadyGroup("Completed.mkv");
        completed.Files[0].SetState(MediaImportFileState.Imported, "Completed");
        var ignored = CreateReadyGroup("Ignored.mkv");
        ignored.SetValidation("Stale validation");
        ignored.MarkIgnored("Not adding");

        var statistics = MediaImportSessionStatistics.Create([ready, attention, preparing, importing, completed, ignored]);
        Assert.Equal(new MediaImportSessionStatistics(6, 7, 1, 1, 1, 1, 1, 1, 1, 0, 0), statistics);
        Assert.Equal(statistics.ItemCount, statistics.ReadyCount + statistics.AttentionCount + statistics.PreparingCount +
            statistics.ImportingCount + statistics.CompletedCount + statistics.IgnoredCount);
    }

    [Fact]
    public void Partial_success_is_counted_per_file_until_every_file_is_added()
    {
        var group = CreateReadyGroup("Feature.Part1.mkv");
        group.Files[0].SetState(MediaImportFileState.Imported, "Added with warnings");
        group.Files[0].Warnings = [new MediaImportIssue { Code = "ThumbnailFailed" }];
        var second = new MediaImportFileViewModel("Feature.Part2.mkv");
        second.SetState(MediaImportFileState.Failed, "Failed");
        group.AddFile(group.Versions[0], second);
        var session = new MediaImportSessionViewModel();
        session.Add(group);
        Assert.Equal(new MediaImportSessionStatistics(1, 2, 0, 1, 0, 0, 0, 0, 1, 1, 1), session.Statistics);

        // A commit may skip a file without changing the group's selected intent.
        second.SetState(MediaImportFileState.Ignored, "Skipped");
        Assert.Equal(1, session.Statistics.IgnoredCount);
        Assert.Equal(0, session.Statistics.AttentionCount);
        group.MarkIgnored("Not adding");
        Assert.Equal(1, session.Statistics.IgnoredCount);
        Assert.Equal(0, session.Statistics.CompletedCount);
        Assert.Equal(1, session.Statistics.AddedFileCount);
        group.RestoreIgnored(group.LastNonIgnoreIntent, "Analyzing", "Ready", "Existing");
        Assert.Equal(0, session.Statistics.IgnoredCount);
        Assert.Equal(1, session.Statistics.PreparingCount);
        second.SetState(MediaImportFileState.Imported, "Added");
        Assert.Equal(new MediaImportSessionStatistics(1, 2, 0, 0, 0, 0, 1, 0, 2, 0, 1), session.Statistics);
    }

    [Fact]
    public void Empty_selection_has_no_batch_actions_and_does_not_change_ready_count()
    {
        var session = new MediaImportSessionViewModel();
        session.Add(CreateReadyGroup("First.mkv"));
        session.Add(CreateReadyGroup("Second.mkv"));
        var empty = MediaImportSelectionActions.Create([], session.Phase);
        Assert.Equal(new MediaImportSelectionActions(0, false, false, false, false, false, false), empty);
        var selected = MediaImportSelectionActions.Create([session.Groups[0]], session.Phase);
        Assert.Equal(1, selected.Count);
        Assert.True(selected.CanIgnore);
        Assert.True(selected.CanRemove);
        Assert.False(selected.CanMerge);
        Assert.False(selected.CanRetry);
        session.SearchText = "First";
        Assert.Single(session.VisibleGroups);
        Assert.Equal(2, session.ReadyCount);
    }

    [Fact]
    public void Committing_disables_all_batch_actions_even_with_a_selection()
    {
        var failed = CreateReadyGroup("Failed.mkv");
        failed.Files[0].SetState(MediaImportFileState.Failed, "Failed");
        var ignored = CreateReadyGroup("Ignored.mkv");
        ignored.MarkIgnored("Not adding");
        var actions = MediaImportSelectionActions.Create([failed, ignored], MediaImportSessionPhase.Committing);
        Assert.Equal(new MediaImportSelectionActions(2, false, false, false, false, false, false), actions);
    }

    [Fact]
    public void Only_compatible_uncommitted_analyzed_items_can_be_regrouped()
    {
        var first = CreateReadyGroup("First.mkv");
        var second = CreateReadyGroup("Second.mkv");
        Assert.True(Actions(first, second).CanMerge);
        second.DetectedKind = MediaLibraryItemKind.Audio;
        Assert.False(Actions(first, second).CanMerge);
        second.DetectedKind = MediaLibraryItemKind.Video;
        second.Files[0].SetState(MediaImportFileState.Probing, "Analyzing");
        Assert.False(Actions(first, second).CanMerge);
        second.Files[0].SetState(MediaImportFileState.Imported, "Added");
        Assert.False(Actions(first, second).CanMerge);
        Assert.False(Actions(second).CanRemove);
    }

    [Fact]
    public void Split_requires_one_multifile_item_and_retry_requires_failed_files()
    {
        var group = CreateReadyGroup("First.mkv");
        Assert.False(Actions(group).CanSplit);
        var second = new MediaImportFileViewModel("Second.mkv") { DetectedKind = MediaLibraryItemKind.Video };
        second.SetState(MediaImportFileState.Ready, "Ready");
        group.AddFile(group.Versions[0], second);
        Assert.True(Actions(group).CanSplit);
        Assert.False(Actions(group, CreateReadyGroup("Third.mkv")).CanSplit);
        second.SetState(MediaImportFileState.Failed, "Failed");
        Assert.True(Actions(group).CanRetry);
        group.Files[0].SetState(MediaImportFileState.Imported, "Added");
        Assert.False(Actions(group).CanSplit);
        Assert.True(Actions(group).CanRetry);
    }

    [Fact]
    public void Ignored_items_have_a_separate_filter_and_can_be_restored_or_removed()
    {
        var session = new MediaImportSessionViewModel();
        var ignored = CreateReadyGroup("Ignored.mkv");
        var imported = CreateReadyGroup("Imported.mkv");
        session.Add(ignored);
        session.Add(imported);
        ignored.MarkIgnored("Not adding");
        imported.Files[0].SetState(MediaImportFileState.Imported, "Added");
        var actions = Actions(ignored);
        Assert.True(actions.CanRestore);
        Assert.True(actions.CanRemove);
        Assert.False(actions.CanIgnore);
        Assert.False(actions.CanRetry);
        session.Filter = MediaImportGroupFilter.Ignored;
        Assert.Same(ignored, Assert.Single(session.VisibleGroups));
        session.Filter = MediaImportGroupFilter.Completed;
        Assert.Same(imported, Assert.Single(session.VisibleGroups));
        session.Filter = MediaImportGroupFilter.Ignored;
        ignored.RestoreIgnored(ignored.LastNonIgnoreIntent, "Analyzing", "Ready", "Existing");
        Assert.Empty(session.VisibleGroups);
        Assert.False(Actions(ignored).CanRestore);
    }

    private static MediaImportSelectionActions Actions(params MediaImportGroupViewModel[] groups) =>
        MediaImportSelectionActions.Create(groups, MediaImportSessionPhase.Preparing);

    [Fact]
    public void Files_start_as_independent_groups_and_part_markers_only_create_a_confirmable_suggestion()
    {
        var first = CreateReadyGroup("Feature.CD1.mkv");
        var second = CreateReadyGroup("Feature.CD2.mkv");
        var session = new MediaImportSessionViewModel();
        session.Add(first);
        session.Add(second);

        Assert.Equal(2, session.Groups.Count);
        var suggestion = Assert.Single(session.GroupingSuggestions);
        Assert.Equal(MediaImportMergeMode.SameVersion, suggestion.SuggestedMode);
        Assert.Equal(2, suggestion.GroupIds.Count);
    }

    [Theory]
    [InlineData("Series.S02E07.1080p.mkv", "Series", 2, 7)]
    [InlineData(@"D:\Shows\The.Show.S02E07.1080p.mkv", "The Show", 2, 7)]
    [InlineData("Series [OVA][1080p].mkv", null, 0, 0)]
    [InlineData("Series [2024][1080p].mkv", null, 0, 0)]
    [InlineData("[Release Group] Series Name [07][1080p].mkv", "[Release Group] Series Name", 1, 7)]
    public void Episode_parser_preserves_structure_and_does_not_guess_non_episode_brackets(
        string path,
        string? expectedSeries,
        int expectedSeason,
        int expectedEpisode)
    {
        var parsed = MediaImportGroupingAdvisor.TryParseEpisode(path, out var series, out var season, out var episode);
        Assert.Equal(expectedSeries is not null, parsed);
        if (!parsed) return;
        Assert.Equal(expectedSeries, series);
        Assert.Equal(expectedSeason, season);
        Assert.Equal(expectedEpisode, episode);
    }

    [Fact]
    public void Out_of_order_analysis_updates_group_state_only_after_every_file_is_ready()
    {
        var group = CreateReadyGroup("Feature.CD1.mkv");
        var first = group.Files[0];
        first.SetState(MediaImportFileState.Probing, "Analyzing");
        var second = new MediaImportFileViewModel("Feature.CD2.mkv") { DetectedKind = MediaLibraryItemKind.Video };
        second.SetState(MediaImportFileState.Probing, "Analyzing");
        group.AddFile(group.Versions[0], second);

        second.SetState(MediaImportFileState.Ready, "Ready");
        Assert.True(group.IsPreparing);
        Assert.False(group.CanCommit);

        first.SetState(MediaImportFileState.Ready, "Ready");
        Assert.False(group.IsPreparing);
        Assert.True(group.CanCommit);
    }

    [Fact]
    public void Explicitly_ignored_items_do_not_keep_the_session_pending()
    {
        var group = CreateReadyGroup("Ignore.mkv");
        var session = new MediaImportSessionViewModel();
        session.Add(group);

        group.MarkIgnored("Ignored");
        session.Refresh();

        Assert.True(group.IsIgnored);
        Assert.Equal(MediaImportFileState.Ignored, group.Files[0].State);
        Assert.False(session.HasPendingWork);
        Assert.Equal(MediaImportSessionPhase.Completed, session.Phase);
    }

    [Fact]
    public void Reapplying_the_same_item_state_does_not_refresh_the_session()
    {
        var group = CreateReadyGroup("Stable.mkv");
        var session = new MediaImportSessionViewModel();
        session.Add(group);
        group.SetValidation("Enter a title");
        group.SetStatusText("Needs attention");
        var statisticsNotifications = 0;
        session.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MediaImportSessionViewModel.Statistics)) statisticsNotifications++;
        };

        group.SetValidation("Enter a title");
        group.SetStatusText("Needs attention");
        group.Files[0].SetState(MediaImportFileState.Ready, "Ready");

        Assert.Equal(0, statisticsNotifications);
    }

    [Fact]
    public void Deferred_item_changes_produce_one_session_refresh()
    {
        var group = CreateReadyGroup("Batch.mkv");
        var session = new MediaImportSessionViewModel();
        session.Add(group);
        var statisticsNotifications = 0;
        session.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(MediaImportSessionViewModel.Statistics)) statisticsNotifications++;
        };

        using (session.DeferRefresh())
        {
            group.MarkIgnored("Ignored");
            session.Refresh();
            Assert.Equal(0, statisticsNotifications);
        }

        Assert.Equal(1, statisticsNotifications);
        Assert.False(session.HasPendingWork);
    }

    [Fact]
    public void Ignored_items_restore_the_previous_intent_and_return_to_analysis_when_needed()
    {
        var group = CreateReadyGroup("Restore.mkv");
        group.Intent = MediaImportIntent.Version;
        var session = new MediaImportSessionViewModel();
        session.Add(group);

        group.MarkIgnored("Ignored");
        var pending = group.RestoreIgnored(
            group.LastNonIgnoreIntent,
            "Analyzing",
            "Ready",
            "Existing");
        session.Refresh();

        Assert.Equal(MediaImportIntent.Version, group.Intent);
        Assert.False(group.IsIgnored);
        Assert.Equal(MediaImportFileState.Pending, group.Files[0].State);
        Assert.Same(group.Files[0], Assert.Single(pending));
        Assert.Equal(MediaImportSessionPhase.Preparing, session.Phase);
        Assert.True(session.HasPendingWork);
    }

    [Fact]
    public void Version_markers_suggest_different_versions_and_rejection_is_sticky()
    {
        var session = new MediaImportSessionViewModel();
        session.Add(CreateReadyGroup("Feature.1080p.mkv"));
        session.Add(CreateReadyGroup("Feature.2160p.mkv"));

        var suggestion = Assert.Single(session.GroupingSuggestions);
        Assert.Equal(MediaImportMergeMode.DifferentVersions, suggestion.SuggestedMode);
        session.DismissSuggestion(suggestion);
        session.Refresh();

        Assert.Empty(session.GroupingSuggestions);
        Assert.Equal(2, session.Groups.Count);
    }

    [Fact]
    public void Partial_results_enter_result_state_without_discarding_attention_items()
    {
        var imported = CreateReadyGroup("Ready.mkv");
        imported.Files[0].SetState(MediaImportFileState.Imported, "Imported");
        var failed = CreateReadyGroup("Failed.mkv");
        failed.Files[0].SetState(MediaImportFileState.Failed, "Failed");
        var session = new MediaImportSessionViewModel();
        session.Add(imported);
        session.Add(failed);
        session.Phase = MediaImportSessionPhase.Committing;

        session.MarkCommitFinished();

        Assert.Equal(MediaImportSessionPhase.Completed, session.Phase);
        Assert.False(session.IsBusy);
        Assert.Equal(1, session.CompletedCount);
        Assert.Equal(1, session.AttentionCount);
        Assert.True(session.HasPendingWork);

        session.ResumePending();
        Assert.Equal(MediaImportSessionPhase.Preparing, session.Phase);
        Assert.Same(failed, Assert.Single(session.VisibleGroups, group => group.NeedsAttention));
    }

    [Fact]
    public void A_version_can_hold_ordered_multiple_files_without_changing_the_media_count()
    {
        var group = CreateReadyGroup("Feature.CD1.mkv");
        var version = Assert.Single(group.Versions);
        var second = new MediaImportFileViewModel("Feature.CD2.mkv")
        {
            DetectedKind = MediaLibraryItemKind.Video,
            PartIndex = 2
        };
        second.SetState(MediaImportFileState.Ready, "Ready");
        group.Files[0].PartIndex = 1;
        group.AddFile(version, second);

        Assert.Single(group.Versions);
        Assert.Equal(2, group.FileCount);
        Assert.Equal([1, 2], version.Files.Select(file => file.PartIndex));
    }

    private static MediaImportGroupViewModel CreateReadyGroup(string path)
    {
        var file = new MediaImportFileViewModel(path) { DetectedKind = MediaLibraryItemKind.Video };
        file.SetState(MediaImportFileState.Ready, "Ready");
        var version = new MediaImportVersionViewModel();
        version.Files.Add(file);
        var group = new MediaImportGroupViewModel
        {
            Title = Path.GetFileNameWithoutExtension(path),
            DetectedKind = MediaLibraryItemKind.Video,
            Category = MediaLibraryCategory.Movie
        };
        group.AttachVersion(version);
        return group;
    }
}

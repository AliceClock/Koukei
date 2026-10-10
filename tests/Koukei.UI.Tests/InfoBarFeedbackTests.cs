using Koukei.UI.Services;

namespace Koukei.UI.Tests;

public sealed class InfoBarFeedbackTests
{
    private static FeedbackMessage Message(FeedbackOperation operation, int priority = 0, string text = "done", bool persistent = false) =>
        new(operation, "result", "Result", text, priority, persistent);

    [Fact]
    public void Ordinary_feedback_expires_after_five_active_seconds()
    {
        var state = new InfoBarFeedbackState();
        state.Show(Message(state.Begin("save")));
        var display = state.DisplayVersion;
        Assert.False(state.Advance(TimeSpan.FromSeconds(4), false, display));
        Assert.False(state.Advance(TimeSpan.FromMinutes(1), true, display));
        Assert.Equal(TimeSpan.FromSeconds(1), state.Remaining);
        Assert.True(state.Advance(TimeSpan.FromSeconds(1), false, display));
        Assert.False(state.IsOpen);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(0, true)]
    public void Warnings_errors_actions_and_conditions_do_not_expire(int priority, bool persistent)
    {
        var state = new InfoBarFeedbackState();
        state.Show(Message(state.Begin("operation"), priority, persistent: persistent));
        Assert.False(state.Advance(TimeSpan.FromHours(1), false, state.DisplayVersion));
        Assert.True(state.IsOpen);
    }

    [Fact]
    public void Lower_priority_cannot_replace_an_error_but_its_own_retry_can()
    {
        var state = new InfoBarFeedbackState();
        state.Show(Message(state.Begin("save"), 2, "failed"));
        Assert.False(state.Show(Message(state.Begin("refresh"))));
        Assert.Equal("failed", state.Current!.Message);
        Assert.True(state.Show(Message(state.Begin("save"))));
        Assert.Equal(0, state.Current!.Priority);
    }

    [Fact]
    public void Latest_equal_priority_wins_without_a_queue()
    {
        var state = new InfoBarFeedbackState();
        state.Show(Message(state.Begin("a"), 2, "first"));
        Assert.True(state.Show(Message(state.Begin("b"), 2, "second")));
        state.Dismiss();
        Assert.False(state.IsOpen);
        Assert.Equal("second", state.Current!.Message);
    }

    [Fact]
    public void Identical_refresh_does_not_restart_timer_or_reopen_dismissed_feedback()
    {
        var state = new InfoBarFeedbackState();
        var operation = state.Begin("save");
        var message = Message(operation);
        state.Show(message);
        state.Advance(TimeSpan.FromSeconds(3), false, state.DisplayVersion);
        Assert.False(state.Show(message));
        Assert.Equal(TimeSpan.FromSeconds(2), state.Remaining);
        state.Dismiss();
        Assert.False(state.Show(message));
        Assert.True(state.Show(Message(state.Begin("save"))));
    }

    [Fact]
    public void New_state_in_the_same_operation_can_be_shown_after_dismissal()
    {
        var state = new InfoBarFeedbackState();
        var operation = state.Begin("save");
        state.Show(Message(operation, 2, "failed"));
        state.Dismiss();
        Assert.True(state.Show(Message(operation, 2, "different failure")));
    }

    [Fact]
    public void Stale_operations_and_timers_cannot_modify_new_feedback()
    {
        var state = new InfoBarFeedbackState();
        var old = state.Begin("search");
        state.Show(Message(old));
        var oldDisplay = state.DisplayVersion;
        state.Show(Message(state.Begin("search"), text: "new"));
        Assert.False(state.Show(Message(old, 2, "old failure")));
        Assert.False(state.Advance(TimeSpan.FromSeconds(10), false, oldDisplay));
        Assert.True(state.IsOpen);
    }

    [Fact]
    public void Resolve_only_clears_its_own_operation_and_unload_invalidates_inflight_results()
    {
        var state = new InfoBarFeedbackState();
        var operation = state.Begin("save");
        state.Show(Message(operation, 2));
        state.Clear("load");
        Assert.True(state.IsOpen);
        state.Clear("save");
        Assert.False(state.IsOpen);
        state.Unload();
        Assert.False(state.Show(Message(operation)));
        Assert.True(state.Show(Message(state.Begin("save"))));
    }
}

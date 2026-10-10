using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class MediaImportCompletionHandlerTests
{
    [Fact]
    public async Task Repeated_workspace_activations_open_the_requested_editor_only_once()
    {
        var handler = new MediaImportCompletionHandler();
        var completion = new TaskCompletionSource<DirectMediaImportResult>();
        var expected = new DirectMediaImportResult(false, 1, 1, 0, [Guid.NewGuid(), Guid.NewGuid()], true);
        var opened = new List<IReadOnlyList<Guid>>();

        var first = handler.HandleAsync(completion.Task, opened.Add);
        var repeated = handler.HandleAsync(completion.Task, opened.Add);
        Assert.Same(first, repeated);
        Assert.Empty(opened);

        completion.SetResult(expected);

        Assert.Same(expected, await first);
        Assert.Same(expected, await repeated);
        Assert.Same(expected.AffectedItemIds, Assert.Single(opened));
        Assert.Same(expected, await handler.HandleAsync(completion.Task, opened.Add));
        Assert.Single(opened);
        var nextResult = new DirectMediaImportResult(false, 1, 0, 0, [Guid.NewGuid()], true);
        Assert.Same(nextResult, await handler.HandleAsync(Task.FromResult(nextResult), opened.Add));
        Assert.Equal(2, opened.Count);
        Assert.Same(nextResult.AffectedItemIds, opened[1]);
        Assert.NotEqual(opened[0][0], opened[1][0]);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Editor_requires_both_an_explicit_request_and_successful_ids(bool requested, bool hasIds)
    {
        var handler = new MediaImportCompletionHandler();
        var result = new DirectMediaImportResult(false, hasIds ? 1 : 0, 0, 0,
            hasIds ? [Guid.NewGuid()] : [], requested);
        var opened = false;

        Assert.Same(result, await handler.HandleAsync(Task.FromResult(result), _ => opened = true));

        Assert.False(opened);
    }

    [Fact]
    public async Task Partial_success_can_open_editor_even_when_unfinished_items_were_discarded()
    {
        var handler = new MediaImportCompletionHandler();
        var result = new DirectMediaImportResult(true, 1, 0, 2, [Guid.NewGuid()], true);
        IReadOnlyList<Guid>? opened = null;

        var returned = await handler.HandleAsync(Task.FromResult(result), ids => opened = ids);

        Assert.Same(result, returned);
        Assert.True(returned.WasCanceled);
        Assert.Same(result.AffectedItemIds, opened);
    }

    [Fact]
    public async Task Failed_launch_does_not_dispatch_an_editor_request()
    {
        var handler = new MediaImportCompletionHandler();
        var error = new InvalidOperationException("launch failed");
        var opened = false;

        var returned = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.HandleAsync(Task.FromException<DirectMediaImportResult>(error), _ => opened = true));

        Assert.Same(error, returned);
        Assert.False(opened);
    }
}

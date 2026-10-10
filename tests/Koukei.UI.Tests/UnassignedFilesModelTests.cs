using Koukei.Application.Models;
using Koukei.UI.Services;

namespace Koukei.UI.Tests;

public sealed class UnassignedFilesModelTests
{
    [Fact]
    public async Task More_reaches_files_beyond_the_old_two_hundred_limit_and_refresh_resets_cursor()
    {
        using var model = new UnassignedFilesModel((query, _) =>
        {
            var offset = query.Cursor is null ? 0 : int.Parse(query.Cursor);
            var count = Math.Min(query.Take, 241 - offset);
            return Task.FromResult(new PagedResult<MediaFileSummary>
            {
                Items = Enumerable.Range(offset, count).Select(i => new MediaFileSummary { FileName = i.ToString() }).ToArray(),
                TotalCount = 241, NextCursor = offset + count < 241 ? (offset + count).ToString() : null
            });
        }, key => key == "UnassignedFiles_Count" ? "{0}/{1}" : key);
        await model.LoadAsync();
        while (model.CanLoadMore) await model.LoadAsync(true);
        Assert.Equal(241, model.Items.Count); Assert.Equal("240", model.Items[^1].FileName);
        await model.LoadAsync(); Assert.Equal(60, model.Items.Count); Assert.Equal("0", model.Items[0].FileName);
    }

    [Fact]
    public async Task Retry_preserves_cursor_and_failed_refresh_preserves_rows()
    {
        var first = new MediaFileSummary(); var second = new MediaFileSummary();
        var calls = new List<MediaFileSearchQuery>(); var fail = false;
        using var model = new UnassignedFilesModel((query, token) =>
        {
            calls.Add(query);
            if (fail) throw new IOException();
            return Task.FromResult(new PagedResult<MediaFileSummary>
            { Items = query.Cursor is null ? [first] : [second], TotalCount = 2, NextCursor = query.Cursor is null ? "next" : null });
        }, key => key == "UnassignedFiles_Count" ? "{0}/{1}" : key);
        await model.LoadAsync(); Assert.True(model.CanLoadMore);
        fail = true; await model.LoadAsync(true);
        Assert.Same(first, Assert.Single(model.Items).File); Assert.True(model.HasError);
        fail = false; await model.RetryAsync();
        Assert.Equal(2, model.Items.Count); Assert.Same(second, model.Items[1].File); Assert.False(model.CanLoadMore);
        Assert.Equal("next", calls[1].Cursor); Assert.Equal("next", calls[2].Cursor);
        fail = true; await model.LoadAsync();
        Assert.Equal(2, model.Items.Count); Assert.Equal("2/2", model.Summary);
        Assert.All(calls, query => { Assert.True(query.OnlyUnassigned); Assert.Equal(60, query.Take); });
    }

    [Fact]
    public async Task Closing_cancels_and_rejects_a_late_response_even_if_provider_ignores_cancellation()
    {
        var completion = new TaskCompletionSource<PagedResult<MediaFileSummary>>();
        CancellationToken observed = default;
        using var model = new UnassignedFilesModel((_, token) => { observed = token; return completion.Task; }, key => key);
        var loading = model.LoadAsync(); model.Dispose();
        Assert.True(observed.IsCancellationRequested);
        completion.SetResult(new() { Items = [new()], TotalCount = 1 });
        await loading;
        Assert.Empty(model.Items); Assert.False(model.HasError); Assert.False(model.CanLoad);
    }
}

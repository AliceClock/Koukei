using Koukei.Application.Services;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class MediaContentChangeNotifierTests
{
    [Fact]
    public async Task Batch_defers_view_refresh_until_all_committed_items_are_processed()
    {
        var notifier = new MediaContentChangeNotifier();
        var notifications = 0;
        notifier.Changed += (_, _) => notifications++;
        using (notifier.DeferNotifications())
        {
            notifier.Publish();
            await Task.Yield();
            using (notifier.DeferNotifications()) notifier.Publish();
            Assert.Equal(0, notifications);
            Assert.Equal(2, notifier.Revision);
        }
        Assert.Equal(1, notifications);
        using (notifier.DeferNotifications()) { }
        Assert.Equal(1, notifications);
        notifier.Publish();
        Assert.Equal(2, notifications);
    }

    [Fact]
    public void Publish_advances_revision_and_notifies_subscribers()
    {
        var notifier = new MediaContentChangeNotifier();
        var notifications = 0;
        notifier.Changed += (_, _) => notifications++;

        var first = notifier.Publish();
        var second = notifier.Publish();

        Assert.Equal(1, first);
        Assert.Equal(2, second);
        Assert.Equal(second, notifier.Revision);
        Assert.Equal(2, notifications);
    }

    [Fact]
    public void Failing_subscriber_does_not_block_revision_or_other_subscribers()
    {
        var notifier = new MediaContentChangeNotifier();
        var notifications = 0;
        notifier.Changed += (_, _) => throw new InvalidOperationException("view closed");
        notifier.Changed += (_, _) => notifications++;

        var revision = notifier.Publish();

        Assert.Equal(1, revision);
        Assert.Equal(1, notifier.Revision);
        Assert.Equal(1, notifications);
    }
}

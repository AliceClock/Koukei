using Koukei.UI.Helpers;

namespace Koukei.UI.Tests;

public sealed class DataLocationSettingsTests
{
    [Fact]
    public void Rebuild_can_be_queued_without_a_legacy_database_identity_and_remains_explicit()
    {
        var values = new Dictionary<string, object>();
        var original = Path.GetFullPath("legacy-data");
        var settings = new DataLocationSettings(values, original);
        var request = settings.QueueRebuild(Path.GetTempPath());
        Assert.True(request.Rebuild);
        Assert.Equal(Guid.Empty, request.ExpectedOrigin);
        Assert.Equal(original, settings.Current);
        Assert.Equal(request, new DataLocationSettings(values, original).Pending);
        settings.Cancel();
        Assert.Equal(original, settings.Current);
        Assert.False(settings.Queue(Path.GetTempPath(), Guid.NewGuid()).Rebuild);
    }

    [Fact]
    public void Queue_and_cancel_preserve_the_active_path_and_do_not_create_directories()
    {
        var values = new Dictionary<string, object>();
        var original = Path.GetFullPath("original-data");
        var settings = new DataLocationSettings(values, original);
        Assert.Throws<ArgumentException>(() => settings.Queue(Path.GetTempPath(), Guid.Empty));
        Assert.Empty(values);
        var request = settings.Queue(Path.GetTempPath(), Guid.NewGuid());
        Assert.Equal(original, settings.Current);
        Assert.Equal(request, new DataLocationSettings(values, original).Pending);
        Assert.False(Directory.Exists(request.DestinationDirectory));
        Assert.False(Directory.Exists(request.ArchiveDirectory));
        settings.Cancel(); Assert.Null(settings.Pending); Assert.Equal(original, settings.Current);
    }

    [Fact]
    public void Only_the_current_request_can_commit_and_failed_pointer_persistence_keeps_the_old_path()
    {
        var values = new Dictionary<string, object>();
        var settings = new DataLocationSettings(values, Path.GetFullPath("original-data"));
        var stale = settings.Queue(Path.GetTempPath(), Guid.NewGuid());
        var current = settings.Queue(Path.GetTempPath(), Guid.NewGuid());
        Assert.Throws<InvalidOperationException>(() => settings.Commit(stale));
        settings.Commit(current); Assert.Equal(current.DestinationDirectory, settings.Current); Assert.Null(settings.Pending);
        var broken = new DataLocationSettings(new FailingPointerDictionary(), stale.SourceDirectory);
        var pending = broken.Queue(Path.GetTempPath(), Guid.NewGuid());
        Assert.Throws<IOException>(() => broken.Commit(pending));
        Assert.Equal(stale.SourceDirectory, broken.Current);
        Assert.Null(broken.Pending);
    }

    private sealed class FailingPointerDictionary : Dictionary<string, object>, IDictionary<string, object>
    {
        object IDictionary<string, object>.this[string key]
        {
            get => base[key];
            set
            {
                if (key == "UserDataLocation") throw new IOException("Injected settings failure");
                base[key] = value;
            }
        }
    }
}

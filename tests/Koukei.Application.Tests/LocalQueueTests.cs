using System.Text;
using System.Text.Json;
using Koukei.Application.Models;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class LocalQueueTests
{
    private static PlaybackQueueEntry Track(string name) => new(null, name, name + ".flac", MediaLibraryItemKind.Audio);

    [Fact]
    public void BatchEditIsAtomicKeepsCurrentAndDistinguishesDuplicates()
    {
        var queue = new PlaybackQueueState();
        var a = Track("a");
        var b = Track("b");
        var duplicate = Track("a");
        queue.Replace([a, b, duplicate, Track("unused")], 1);
        var input = queue.CaptureEdit();
        Assert.False(queue.ApplyEdit(input, [a.QueueEntryId, duplicate.QueueEntryId]));
        Assert.False(queue.ApplyEdit(input, [b.QueueEntryId, b.QueueEntryId]));
        Assert.Equal(4, queue.Rows.Length);
        Assert.True(queue.ApplyEdit(input, [duplicate.QueueEntryId, a.QueueEntryId, b.QueueEntryId]));
        Assert.Equal(b.QueueEntryId, queue.Current?.QueueEntryId);
        Assert.Equal(duplicate.QueueEntryId, queue.Rows[0].QueueEntryId);
        Assert.False(queue.ApplyEdit(input, [b.QueueEntryId]));
        Assert.Equal(3, queue.Rows.Length);
    }

    [Fact]
    public void TagsAndOfflineUpdatesRetainOccurrenceIdentityAndExplicitTitles()
    {
        var queue = new PlaybackQueueState();
        var local = Track("track01") with { IsLocalFile = true };
        var other = Track("last") with { IsLocalFile = true };
        var explicitTitle = local with { IsLocalFile = false, Title = "Sonar", QueueEntryId = Guid.NewGuid() };
        queue.Replace([other, local, local with { QueueEntryId = Guid.NewGuid() }, explicitTitle], 0);
        Assert.True(queue.ApplyTags(new Dictionary<string, LocalTrackTags> { [local.FilePath] = new("Title", "Artist", "Album") }));
        Assert.Equal("Sonar", queue.Rows[3].Title);
        Assert.Equal(2, queue.Rows.Count(x => LocalPlaylist.Matches(x, "Artist") && LocalPlaylist.Matches(x, "Album")));
        Assert.Equal(local.QueueEntryId, queue.PreviewNavigation(PlaybackNavigationDirection.Next)?.QueueEntryId);
        Assert.True(queue.MarkUnavailable(local.FilePath));
        Assert.Equal(2, queue.Rows.Count(x => x.IsOffline));
        Assert.Equal(other.QueueEntryId, queue.Current?.QueueEntryId);
        Assert.Equal(explicitTitle.QueueEntryId, queue.Navigate(PlaybackNavigationDirection.Next)?.QueueEntryId);
    }

    [Fact]
    public void ShuffleStopsWhenEveryLocalPathIsGone()
    {
        var queue = new PlaybackQueueState();
        queue.SetOptions(true, AudioRepeatMode.All);
        queue.Replace([Track("one") with { IsLocalFile = true }, Track("two") with { IsLocalFile = true }], 0);
        Assert.True(queue.MarkUnavailable("one.flac"));
        Assert.True(queue.MarkUnavailable("two.flac"));
        Assert.Null(queue.PreviewNavigation(PlaybackNavigationDirection.Next));
        Assert.Null(queue.Navigate(PlaybackNavigationDirection.Next));
    }

    [Theory]
    [InlineData("Show.S01E01.First.mkv", "Show.S01E02.Second.mkv", true)]
    [InlineData("Show.S01E01.First.mkv", "Show.S02E02.Second.mkv", false)]
    [InlineData("Show.S01E03.Last.mkv", "Show.S01E02.Second.mkv", false)]
    [InlineData("剧集 第01集 开始.mkv", "剧集 第02集 继续.mp4", true)]
    [InlineData("光景 第1季 第01集 开始.mkv", "光景 第1季 第02集 继续.mkv", true)]
    [InlineData("光景 第1季 第01集 开始.mkv", "光景 第2季 第02集 继续.mkv", false)]
    [InlineData("剧名 100 S01E03.First.mkv", "剧名 100 S01E04.Second.mkv", true)]
    [InlineData("Movie1.Custom.mkv", "Movie2.More.mkv", false)]
    [InlineData("剧集 EP01 开始.mkv", "剧集 EP02 继续.mkv", true)]
    [InlineData("Film 01 Intro.mkv", "Film 02 Finale.mkv", false)]
    [InlineData("Film 2024.mkv", "Film 2025.mkv", false)]
    public void ExplicitEpisodesMayHaveDifferentTitles(string first, string second, bool expected) =>
        Assert.Equal(expected, LocalMediaFiles.LaterEpisode(first, second));

    [Fact]
    public void QueueRestoresOccurrenceWithoutAutoplayAndExcludesExternalRequests()
    {
        var queue = new PlaybackQueueState();
        var a = Track("a");
        queue.Replace([a, Track("external") with { RequestId = Guid.NewGuid() }, Track("b"), Track("a")], 3);
        queue.MarkPlayed(a.QueueEntryId);
        var (paths, context) = queue.CaptureLocal();
        Assert.Equal(new[] { "a.flac", "b.flac", "a.flac" }, paths);
        var state = JsonSerializer.Deserialize<LocalQueueContext>(JsonSerializer.Serialize(context));
        var restored = new PlaybackQueueState();
        restored.RestoreLocal([Track("a"), Track("b"), Track("a")], state);
        Assert.Null(restored.Current);
        var target = restored.Rows[2];
        Assert.True(target.IsResumeTarget);
        Assert.False(restored.Rows[0].IsResumeTarget);
        Assert.True(restored.Trim(false));
        Assert.Equal(1, restored.CaptureLocal().Context.Index);
        Assert.Equal(target.QueueEntryId, restored.Select(target.QueueEntryId)?.QueueEntryId);
        Assert.DoesNotContain(restored.Rows, item => item.IsResumeTarget);
        restored.RestoreLocal([Track("c"), Track("b"), Track("a")], state);
        Assert.DoesNotContain(restored.Rows, item => item.IsResumeTarget);
        restored.RestoreLocal([a], null);
        Assert.Equal(-1, restored.CaptureLocal().Context.Index);
    }

    [Fact]
    public void ShuffleHistorySurvivesRestoreAndIgnoresInvalidIndices()
    {
        var queue = new PlaybackQueueState();
        queue.SetOptions(true, AudioRepeatMode.All);
        queue.Replace([Track("a"), Track("b"), Track("c")], 0);
        var next = queue.Navigate(PlaybackNavigationDirection.Next)!.FilePath;
        var context = queue.CaptureLocal().Context;
        queue.RestoreLocal([Track("a"), Track("b"), Track("c")], context with { Previous = [0, 42, -1] });
        var resume = Assert.Single(queue.Rows.Where(r => r.IsResumeTarget));
        Assert.Equal(next, queue.Select(resume.QueueEntryId)?.FilePath);
        Assert.Equal("a.flac", queue.Navigate(PlaybackNavigationDirection.Previous)?.FilePath);
        Assert.Equal(next, queue.Navigate(PlaybackNavigationDirection.Next)?.FilePath);
        Assert.NotEqual("a.flac", queue.Navigate(PlaybackNavigationDirection.Next)?.FilePath);
    }

    [Fact]
    public void OfflineEntriesRetainIdentityAndAreSkippedUntilReconnected()
    {
        var queue = new PlaybackQueueState();
        var offline = Track("missing") with { IsOffline = true };
        queue.RestoreLocal([offline], null);
        Assert.False(queue.Navigation.Next);
        queue.SetOptions(true, AudioRepeatMode.All);
        Assert.False(queue.Navigation.Next);
        Assert.False(queue.Navigation.Previous);
        Assert.Null(queue.Navigate(PlaybackNavigationDirection.Previous));
        Assert.Null(queue.Navigate(PlaybackNavigationDirection.Next));
        queue.SetOptions(false, AudioRepeatMode.All);
        queue.Replace([Track("a"), offline, Track("b")], 0);
        Assert.Empty(queue.SequentialAudio(false));
        Assert.Null(queue.Select(offline.QueueEntryId));
        Assert.Equal("b.flac", queue.Navigate(PlaybackNavigationDirection.Next)?.FilePath);
        Assert.Equal("a.flac", queue.Navigate(PlaybackNavigationDirection.Previous)?.FilePath);
        Assert.True(queue.Reconnect(new Dictionary<Guid, string> { [offline.QueueEntryId] = "found.flac" }));
        Assert.False(queue.Rows[1].IsOffline);
        Assert.Equal("found.flac", queue.LocalFiles()[1]);
        Assert.Equal(offline.QueueEntryId, queue.Navigate(PlaybackNavigationDirection.Next)?.QueueEntryId);
    }

    [Theory]
    [InlineData(".m3u8")]
    [InlineData(".m3u")]
    public void PlaylistRoundTripsUnicodeRelativePathsOrderAndDuplicates(string extension)
    {
        using var temp = new TempDirectory("playlist");
        var path = Path.Combine(temp.Path, "list" + extension);
        var a = Path.Combine(temp.Path, "#01 曲目.flac");
        var b = Path.Combine(temp.Path, "sub", "电影.mp4");
        LocalPlaylist.Write(path, [a, b, a]);
        Assert.DoesNotContain(temp.Path, File.ReadAllText(path));
        Assert.Equal(new[] { a, b, a }, LocalPlaylist.Read(path, _ => true, out var skipped));
        Assert.Equal(0, skipped);
        File.WriteAllText(path, "#EXTM3U\n#EXTINF:20,Title\n\"x.flac\"\nhttps://example.org/test.flac\n\\\\other\\share\\x.flac\nnested.m3u\nnotes.txt\n", Encoding.UTF8);
        Assert.Equal(Path.Combine(temp.Path, "x.flac"), Assert.Single(LocalPlaylist.Read(path, p => !p.EndsWith(".txt"), out skipped)));
        Assert.Equal(4, skipped);
        File.WriteAllText(path, "#EXTM3U\n#EXT-X-TARGETDURATION:10\nsegment.ts");
        Assert.Empty(LocalPlaylist.Read(path, _ => true, out _));
    }

    [Fact]
    public void MatchesTitleArtistAlbumOrFolderWithoutAlteringPlayback()
    {
        var queue = new PlaybackQueueState();
        queue.Replace([Track("Hello") with { Artist = "歌手", Album = "ALBUM", FilePath = @"C:\Songs\01.flac" }], 0);
        var row = queue.Rows[0];
        foreach (var term in new[] { "hello", "歌手", "album", "Songs" }) Assert.True(LocalPlaylist.Matches(row, term));
        Assert.False(LocalPlaylist.Matches(row, "other"));
        Assert.True(queue.Rows[0].IsCurrent);
    }
}

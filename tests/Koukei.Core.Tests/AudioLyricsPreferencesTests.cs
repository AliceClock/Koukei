using Koukei.Audio;
using Koukei.Core.Tests.Infrastructure;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.Data.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Koukei.Core.Tests;

public sealed class AudioLyricsPreferencesTests
{
    [Theory]
    [InlineData(500, 10.25, -1, 10.5)]
    [InlineData(500, 10.5, 0, 10.5)]
    [InlineData(-500, 9.5, 0, 9.5)]
    [InlineData(30000, 39.9, -1, 40)]
    public void User_offset_delays_highlight_and_seeks_to_the_same_adjusted_time(int offset, double position, int active, double seek)
    {
        var lines = new[] { new AudioLyricLine(TimeSpan.FromSeconds(10), "first"), new AudioLyricLine(TimeSpan.FromSeconds(20), "second") };
        Assert.Equal(active, AudioLyricsTimeline.ActiveLine(lines, position, offset));
        Assert.Equal(seek, AudioLyricsTimeline.SeekPosition(lines[0].Timestamp!.Value, offset));
        Assert.Equal(-1, AudioLyricsTimeline.ActiveLine([new(null, "plain")], 20, 0));
    }

    [Fact]
    public async Task Explicit_source_does_not_fall_back_when_it_disappears_and_keeps_legacy_encoding()
    {
        using var temp = new TempDirectory();
        var path = temp.GetPath("selected.lrc");
        await Assert.ThrowsAsync<FileNotFoundException>(() => AudioLyricsLoader.LoadSelectedAsync(path));
        await File.WriteAllTextAsync(path, "[00:02]Selected line");
        var document = await AudioLyricsLoader.LoadSelectedAsync(path);
        Assert.True(document.IsSynchronized);
        Assert.Equal("Selected line", Assert.Single(document.Lines).Text);
        await File.WriteAllTextAsync(path, "Plain lyrics without timestamps");
        Assert.False((await AudioLyricsLoader.LoadSelectedAsync(path)).IsSynchronized);
    }

    [Fact]
    public async Task Baseline_file_preferences_do_not_infer_version_progress()
    {
        using var temp = new TempDirectory();
        await using var context = SqliteTestDatabase.CreateContext(temp.GetPath("lyrics-upgrade.db"));
        var migrator = context.GetService<IMigrator>();
        await migrator.MigrateAsync();
        var audio = new Koukei.Data.Entities.Audio.Audio { Name = "Existing audio" };
        var file = new MediaFile { Path = temp.GetPath("audio.wav") , };
        context.Add(audio);
        context.Add(file); await context.SaveChangesAsync();
        context.UserMediaFileStates.Add(new() { MediaFileId = file.Id }); await context.SaveChangesAsync();
        context.ChangeTracker.Clear();
        await migrator.MigrateAsync();
        var state = await context.UserMediaFileStates.SingleAsync();
        Assert.Equal(file.Id, state.MediaFileId);
        Assert.Empty(await context.UserMediaVersionStates.ToListAsync());
        Assert.Null(state.PreferredLyricsPath); Assert.Equal(0, state.LyricsOffsetMilliseconds);
        Assert.Equal("Existing audio", (await context.MediaItems.SingleAsync()).Name);
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        var connection = context.Database.GetDbConnection(); await context.Database.OpenConnectionAsync();
        using var command = connection.CreateCommand(); command.CommandText = "PRAGMA foreign_key_check";
        using var reader = await command.ExecuteReaderAsync(); Assert.False(await reader.ReadAsync());
    }
}

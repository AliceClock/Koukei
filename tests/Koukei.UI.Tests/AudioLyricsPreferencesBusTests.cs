using Koukei.Application;
using Koukei.Application.Models;
using Koukei.Application.Services;
using Koukei.Data;
using Koukei.Data.Entities;
using Koukei.Data.Entities.Audio;
using Koukei.UI.Tests.Infrastructure;
using Koukei.UI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Koukei.UI.Tests;

public sealed class AudioLyricsPreferencesBusTests
{




    [Fact]
    public async Task Source_precedence_restore_offset_reset_and_stale_picker_results_follow_the_playing_file()
    {
        using var temp = new TempDirectory("lyrics-session");
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var preferences = new AudioLyricsPreferenceStore(scopes, () => temp.Path);
        using var model = new AudioPlayerPageModel(preferences, scopes);
        var first = Path.Combine(temp.Path, "first.wav"); var second = Path.Combine(temp.Path, "second.wav");
        var chosen = Path.Combine(temp.Path, "chosen.lrc"); var attachment = Path.Combine(temp.Path, "attachment.lrc");
        await File.WriteAllTextAsync(chosen, "[00:01]chosen");
        await File.WriteAllTextAsync(attachment, "[00:01]attachment");
        await File.WriteAllTextAsync(Path.ChangeExtension(first, ".lrc"), "[00:01]sidecar");
        await model.LoadAsync(first, null, "[00:01]embedded", attachment);
        Assert.Equal("attachment", Assert.Single(model.Lyrics.Lines).Text);
        await model.SaveAsync(new(chosen, 500), model.Generation);
        Assert.Equal("chosen", Assert.Single(model.Lyrics.Lines).Text);
        Assert.Equal(500, model.Preferences.OffsetMilliseconds);
        await model.SaveAsync(new(), model.Generation);
        Assert.Equal("attachment", Assert.Single(model.Lyrics.Lines).Text);
        Assert.Equal(0, model.Preferences.OffsetMilliseconds);
        var pickerGeneration = model.Generation;
        await model.LoadAsync(second, null, "second song", null);
        await model.SaveAsync(new(chosen, 0), pickerGeneration);
        Assert.Null(model.Preferences.PreferredLyricsPath);
        Assert.Equal("second song", Assert.Single(model.Lyrics.Lines).Text);
        Assert.False(model.Lyrics.IsSynchronized);
        await model.LoadAsync(first, null, "embedded", null);
        Assert.Equal("sidecar", Assert.Single(model.Lyrics.Lines).Text);
        await model.SaveAsync(new(chosen, 0), model.Generation);
        File.Delete(chosen);
        await model.ReloadAsync();
        Assert.Equal("LyricsMissing", model.ErrorKey);
        Assert.Empty(model.Lyrics.Lines);
        await model.SaveAsync(new(), model.Generation);
        Assert.Null(model.ErrorKey);
        Assert.Equal("sidecar", Assert.Single(model.Lyrics.Lines).Text);
        await model.LoadAsync(null, null, null, null);
        await model.LoadAsync(second, null, "second song", null);
        Assert.Equal("second song", Assert.Single(model.Lyrics.Lines).Text);
    }

    [Fact]
    public async Task External_preferences_normalize_paths_write_atomically_and_reopen_without_importing()
    {
        using var temp = new TempDirectory("external-lyrics");
        await using var provider = new ServiceCollection().BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        var store = new AudioLyricsPreferenceStore(scopes, () => temp.Path);
        var path = Path.Combine(temp.Path, "outside.wav");
        await store.SaveAsync(null, path, new(Path.Combine(temp.Path, "chosen.lrc"), 500));
        var reopened = new AudioLyricsPreferenceStore(scopes, () => temp.Path);
        Assert.Equal(500, (await reopened.GetAsync(null, path.ToUpperInvariant())).OffsetMilliseconds);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reopened.SaveAsync(null, path, new(null, 3000), cancellation.Token));
        Assert.Equal(500, (await reopened.GetAsync(null, path)).OffsetMilliseconds);
        Assert.Single(Directory.GetFiles(Path.Combine(temp.Path, "AudioLyrics")));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.db"));
        store.Changed += (_, _) => throw new InvalidOperationException("Closed view");
        await store.SaveAsync(null, path, new(null, -500));
        Assert.Equal(-500, (await reopened.GetAsync(null, path)).OffsetMilliseconds);
    }


}


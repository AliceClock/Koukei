using Koukei.Application.Models;
using DataCategories = Koukei.Data.Enums.PrimaryMediaCategories;
using DataForms = Koukei.Data.Enums.MediaContentForms;

namespace Koukei.Application.Tests;

public sealed class MediaCategoryTabsTests
{
    [Fact]
    public void Every_category_has_its_tabs_and_ends_with_other()
    {
        Assert.Equal(DataCategories.All, PrimaryMediaCategories.All);
        foreach (var category in PrimaryMediaCategories.All)
        {
            var tabs = MediaCategoryTabs.For(category);
            Assert.True(tabs.Count >= 2);
            Assert.True(tabs[^1].IsOther);
            Assert.Empty(tabs[^1].ContentForms);
            Assert.All(tabs.SkipLast(1), tab => Assert.Equal(tab.Key, Assert.Single(tab.ContentForms)));
            Assert.All(MediaCategoryTabs.ContentForms(category), form => Assert.Contains(form, DataForms.All));
        }
    }

    [Theory]
    [InlineData("film_tv", "movie,episode,program")]
    [InlineData("sports", "sports_event,sports_highlights")]
    [InlineData("performances", "theatre,dance,gala")]
    [InlineData("music", "music_track,music_video,music_performance")]
    [InlineData("radio_podcasts", "podcast_episode,radio_episode")]
    [InlineData("voice_sound", "audiobook,audio_drama,voice_work,soundscape")]
    [InlineData("learning", "course,lecture,tutorial")]
    [InlineData("general", "vlog,review,gameplay,personal_record")]
    public void Tabs_follow_the_design(string category, string forms) =>
        Assert.Equal(forms.Split(','), MediaCategoryTabs.ContentForms(category));

    [Fact]
    public void Legacy_and_unknown_forms_belong_to_other_and_unknown_keys_open_the_first_tab()
    {
        Assert.True(MediaCategoryTabs.TabFor("performances", "stage_performance").IsOther);
        Assert.True(MediaCategoryTabs.TabFor("voice_sound", "reading").IsOther);
        Assert.True(MediaCategoryTabs.TabFor("music", null).IsOther);
        Assert.Equal("theatre", MediaCategoryTabs.TabFor("performances", "theatre").Key);
        Assert.Equal("movie", MediaCategoryTabs.Resolve("film_tv", "all").Key);
        Assert.Equal("movie", MediaCategoryTabs.Resolve("film_tv", null).Key);
        Assert.Equal("other", MediaCategoryTabs.Resolve("film_tv", "other").Key);
        Assert.Throws<ArgumentException>(() => MediaCategoryTabs.For("pending"));
    }
}

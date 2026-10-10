using Koukei.Application.Models;
using Koukei.Metadata.Local;
using Koukei.Application.Workspaces;
using Koukei.Application.Playback;

namespace Koukei.Application.Tests;

public sealed class MediaImportLocalPrefillTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Explicit_collection_identity_survives_draft_and_per_file_restore(bool existing)
    {
        var group = Track();
        group.CollectionName = "Namesake";
        group.ExistingCollectionId = existing ? Guid.NewGuid() : null;
        group.NewCollectionDraftId = existing ? null : Guid.NewGuid();
        group.EditedFields.Add("CollectionName");
        MediaImportLocalPrefill.CaptureUserValues(group);
        var restored = MediaImportGroupDraft.Capture(group).Restore();
        Assert.Equal(group.ExistingCollectionId, restored.ExistingCollectionId);
        Assert.Equal(group.NewCollectionDraftId, restored.NewCollectionDraftId);
        var split = Track();
        MediaImportLocalPrefill.RestoreUserValues(split, restored.Files[0].UserValues);
        Assert.Equal(group.ExistingCollectionId, split.ExistingCollectionId);
        Assert.Equal(group.NewCollectionDraftId, split.NewCollectionDraftId);
        Assert.Contains("CollectionName", split.EditedFields);
    }

    [Theory]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)]
    public async Task Supported_draft_readers_preserve_extended_empty_edits_receipts_exclusions_and_album_identity(int version)
    {
        using var directory = new TempDirectory("local-draft-migration");
        var context = new MediaImportContext(MediaLibraryItemKind.Audio, MediaLibraryCategory.Music, null, null);
        var track = Track(); track.Title = ""; track.EditedFields.Add("Title");
        MediaImportLocalPrefill.ResolveAlbum(track, [track]);
        track.Files[0].CommittedMediaItemId = Guid.NewGuid();
        var draft = new MediaImportDraft { Version = version, Context = context, Groups = [MediaImportGroupDraft.Capture(track)], ExcludedPaths = [Path.Combine(directory.Path, "removed.flac")] };
        var store = new MediaImportDraftStore(directory.Path); await store.SaveAsync(draft);
        var path = Assert.Single(Directory.EnumerateFiles(directory.Path, "*.json"));
        var payload = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken))!.AsObject();
        payload.Remove("AddedItemIds"); payload.Remove("NewItemIds");
        await File.WriteAllTextAsync(path, payload.ToJsonString(), TestContext.Current.CancellationToken);
        var loaded = (await store.LoadAsync(context))!;
        Assert.Equal(5, loaded.Version); Assert.Single(loaded.ExcludedPaths);
        var restored = loaded.Groups[0].Restore();
        MediaImportLocalPrefill.Apply(restored, restored.Files[0]);
        Assert.Equal("", restored.Title); Assert.Equal(track.NewAlbumDraftId, restored.NewAlbumDraftId);
        Assert.Equal(track.Files[0].CommittedMediaItemId, restored.Files[0].CommittedMediaItemId);
    }

    private static MediaImportGroupViewModel Track(string artist = "Ensemble", string directory = "C:\\Music\\Album", int? year = 2000)
    {
        var file = new MediaImportFileViewModel(Path.Combine(directory, "01.flac"))
        { LocalMetadata = new() { AlbumDirectory = directory, Item = ImportLocalMetadataReader.Parse(new Dictionary<string,string>
            { ["title"] = "Track", ["album"] = "Release", ["album_artist"] = artist, ["track"] = "3/12", ["disc"] = "2", ["year"] = year?.ToString() ?? "" }, "embedded") } };
        var group = new MediaImportGroupViewModel { Category = MediaLibraryCategory.Music, DetectedKind = MediaLibraryItemKind.Audio };
        var version = new MediaImportVersionViewModel(); version.Files.Add(file); group.AttachVersion(version);
        MediaImportLocalPrefill.Apply(group, file); return group;
    }

    [Fact]
    public void Whole_album_is_ready_without_opening_editor_and_survives_draft_roundtrip()
    {
        var tracks = new[] { Track(), Track(), Track() };
        foreach (var track in tracks) MediaImportLocalPrefill.ResolveAlbum(track, tracks);
        Assert.Single(tracks.Select(g => g.NewAlbumDraftId).Distinct());
        Assert.NotNull(tracks[0].NewAlbumDraftId);
        var restored = MediaImportGroupDraft.Capture(tracks[0]).Restore();
        Assert.Equal(tracks[0].NewAlbumDraftId, restored.NewAlbumDraftId);
        Assert.Equal("Ensemble", restored.AlbumArtist); Assert.Equal(3, restored.IndexNumber); Assert.Equal(2, restored.ParentIndexNumber);
        Assert.NotNull(restored.Files[0].LocalMetadata);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("", false)]
    [InlineData("Ensemble", true)]
    public void Album_identity_is_scoped_to_source_directory(string artist, bool localEvidence)
    {
        var first = Track(artist, @"C:\A"); var second = Track(artist, @"C:\B");
        if (!localEvidence) { first.Files[0].LocalMetadata = null; second.Files[0].LocalMetadata = null; }
        MediaImportLocalPrefill.ResolveAlbum(first, [first, second]);
        MediaImportLocalPrefill.ResolveAlbum(second, [first, second]);
        Assert.Null(first.ExistingAlbumId);
        Assert.Null(second.ExistingAlbumId);
        Assert.NotNull(first.NewAlbumDraftId);
        Assert.NotNull(second.NewAlbumDraftId);
        Assert.NotEqual(first.NewAlbumDraftId, second.NewAlbumDraftId);
    }

    [Fact]
    public void User_clears_survive_reprobe_category_change_and_restore()
    {
        var track = Track(); track.Title = ""; track.IndexNumber = null;
        track.EditedFields.UnionWith(["Title", "IndexNumber"]);
        var restored = MediaImportGroupDraft.Capture(track).Restore();
        restored.Category = MediaLibraryCategory.RadioEpisode;
        MediaImportLocalPrefill.Apply(restored, restored.Files[0]);
        Assert.Equal("", restored.Title); Assert.Null(restored.IndexNumber);
        Assert.Equal("embedded", restored.FieldSources["ProductionYear"]);
    }

    [Fact]
    public void Different_artists_and_years_do_not_share_targets()
    {
        var groups = new[] { Track(), Track("Other"), Track(year: 2020) };
        foreach (var group in groups) MediaImportLocalPrefill.ResolveAlbum(group, groups);
        Assert.Equal(3, groups.Select(g => g.NewAlbumDraftId).Distinct().Count());
    }

    [Fact]
    public void Canonical_draft_name_and_identity_survive_partial_commit_and_case_variations()
    {
        var first = Track(""); MediaImportLocalPrefill.ResolveAlbum(first, [first]);
        first.Files[0].SetState(MediaImportFileState.Imported, "Done");
        var next = Track(""); next.Album = "  RELEASE  ";
        MediaImportLocalPrefill.ResolveAlbum(next, [first, next]);
        Assert.Equal(first.NewAlbumDraftId, next.NewAlbumDraftId);
        Assert.Equal("Release", next.NewAlbumName);
    }

    [Fact]
    public void Per_file_explicit_edits_survive_merge_storage_and_split_projection()
    {
        var track = Track(); track.Title = "My title"; track.IndexNumber = null;
        track.EditedFields.UnionWith(["Title", "IndexNumber"]);
        MediaImportLocalPrefill.CaptureUserValues(track);
        var saved = MediaImportGroupDraft.Capture(track).Restore();
        var split = Track();
        MediaImportLocalPrefill.RestoreUserValues(split, saved.Files[0].UserValues);
        MediaImportLocalPrefill.Apply(split, split.Files[0]);
        Assert.Equal("My title", split.Title); Assert.Null(split.IndexNumber);
        Assert.Contains("IndexNumber", split.EditedFields);
    }

    [Theory]
    [InlineData(MediaLibraryCategory.Movie)] [InlineData(MediaLibraryCategory.TvEpisode)]
    [InlineData(MediaLibraryCategory.Music)] [InlineData(MediaLibraryCategory.AudioBook)]
    [InlineData(MediaLibraryCategory.RadioEpisode)] [InlineData(MediaLibraryCategory.MusicVideo)]
    [InlineData(MediaLibraryCategory.VideoRecording)] [InlineData(MediaLibraryCategory.AudioRecording)]
    [InlineData(MediaLibraryCategory.OtherAudio)] [InlineData(MediaLibraryCategory.OtherVideo)]
    public void Category_projection_keeps_common_fields_and_uses_applicable_numbers(MediaLibraryCategory category)
    {
        var group = Track(); group.Category = category;
        group.Files[0].LocalMetadata!.Item["Episode"] = new("8", "embedded");
        group.Files[0].LocalMetadata!.Item["Volume"] = new("5", "embedded");
        MediaImportLocalPrefill.Apply(group, group.Files[0]);
        Assert.Equal("Track", group.Title); Assert.Equal(2000, group.ProductionYear);
        if (category == MediaLibraryCategory.Music) Assert.Equal(3, group.IndexNumber);
        if (category == MediaLibraryCategory.AudioBook) Assert.Equal(5, group.IndexNumber);
        if (category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.RadioEpisode) Assert.Equal(8, group.IndexNumber);
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Koukei.Application.Models;
using Koukei.Metadata.Local;

namespace Koukei.Application.Workspaces;

internal static class MediaImportLocalPrefill
{
    public static readonly string[] Fields = ["Title", "Artist", "Album", "AlbumArtist", "AlbumYear", "ProductionYear", "CollectionName", "SeasonName", "IndexNumber", "ParentIndexNumber", "EpisodeNumberText", "EpisodeType", "AirsBeforeSeasonNumber", "AirsBeforeEpisodeNumber", "AirsAfterSeasonNumber", "AirsAfterEpisodeNumber", "AlbumTarget"];

    private static readonly string[] CollectionFields = ["ExistingCollectionId", "NewCollectionDraftId"];
    private static readonly string[] TargetFields = ["ExistingAlbumId", "NewAlbumDraftId", "NewAlbumName", "AlbumYear"];
    public static void CaptureUserValues(MediaImportGroupViewModel group)
    {
        foreach (var file in group.Files)
        foreach (var field in Fields.Where(group.EditedFields.Contains).Where(f => f != "AlbumTarget")
            .Concat(group.EditedFields.Contains("AlbumTarget") ? TargetFields : [])
            .Concat(group.EditedFields.Contains("CollectionName") ? CollectionFields : []))
            file.UserValues[field] = Convert.ToString(typeof(MediaImportGroupViewModel).GetProperty(field)!.GetValue(group), CultureInfo.InvariantCulture);
    }

    public static void RestoreUserValues(MediaImportGroupViewModel group, IReadOnlyDictionary<string, string?> values)
    {
        foreach (var pair in values.Where(p => Fields.Contains(p.Key) || TargetFields.Contains(p.Key) || CollectionFields.Contains(p.Key)))
        {
            var property = typeof(MediaImportGroupViewModel).GetProperty(pair.Key);
            if (property is null) continue;
            object? value = pair.Value;
            if (property.PropertyType == typeof(int?)) value = int.TryParse(pair.Value, out var n) ? n : null;
            if (property.PropertyType == typeof(Guid?)) value = Guid.TryParse(pair.Value, out var id) ? id : null;
            property.SetValue(group, value);
            group.EditedFields.Add(pair.Key);
            if (TargetFields.Contains(pair.Key)) group.EditedFields.Add("AlbumTarget");
            if (CollectionFields.Contains(pair.Key)) group.EditedFields.Add("CollectionName");
            group.FieldSources[pair.Key] = "user";
        }
    }

    public static void Apply(MediaImportGroupViewModel group, MediaImportFileViewModel file)
    {
        if (file.LocalMetadata is not { } local) return;
        var values = local.ForCategory(group.Category.ToString());
        void Set(string field, Action<string?> write, string? key = null, string? fallback = null)
        {
            if (group.EditedFields.Contains(field)) return;
            var value = values.GetValueOrDefault(key ?? field);
            write(value?.Value ?? fallback);
            if (value is not null) group.FieldSources[field] = value.Source;
            else if (fallback is not null) group.FieldSources[field] = "filename";
            else group.FieldSources.Remove(field);
        }
        int? Number(string? value) => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        Set("Title", v => group.Title = v ?? string.Empty, fallback: Path.GetFileNameWithoutExtension(file.Path));
        Set("ProductionYear", v => group.ProductionYear = Number(v));
        if (group.DetectedKind == MediaLibraryItemKind.Audio)
        {
            Set("Artist", v => group.Artist = v);
            Set("Album", v => group.Album = v);
        }
        if (group.Category == MediaLibraryCategory.Music)
        {
            Set("AlbumArtist", v => group.AlbumArtist = v);
            Set("IndexNumber", v => group.IndexNumber = Number(v), "Track");
            Set("ParentIndexNumber", v => group.ParentIndexNumber = Number(v), "Disc");
            if (!group.EditedFields.Contains("AlbumYear"))
            {
                group.AlbumYear = local.Parents.TryGetValue("album", out var album) && album.TryGetValue("ProductionYear", out var year)
                    ? Number(year.Value) : group.ProductionYear;
                group.FieldSources["AlbumYear"] = local.Parents.TryGetValue("album", out var source) && source.TryGetValue("ProductionYear", out var value)
                    ? value.Source : group.FieldSources.GetValueOrDefault("ProductionYear", "filename");
                if (group.AlbumYear is null) group.FieldSources.Remove("AlbumYear");
            }
        }
        else if (group.Category is MediaLibraryCategory.TvEpisode or MediaLibraryCategory.AudioBook or MediaLibraryCategory.RadioEpisode or MediaLibraryCategory.Movie)
        {
            string? series = null; int? season = null; int? episode = null;
            var parsed = group.Category == MediaLibraryCategory.TvEpisode ? EpisodeNumberParser.ParseFileName(file.Path) : null;
            if (parsed is not null) { series = parsed.SeriesName; season = parsed.Season; episode = parsed.Episode; }

            Set("CollectionName", v => group.CollectionName = v, fallback: series);
            Set("SeasonName", v => group.SeasonName = v);
            Set("IndexNumber", v => group.IndexNumber = Number(v), group.Category == MediaLibraryCategory.AudioBook ? "Volume" : "Episode",
                values.ContainsKey("EpisodeNumberText") && !values.ContainsKey("Episode") ? null : episode?.ToString());
            Set("ParentIndexNumber", v => group.ParentIndexNumber = Number(v), "Season", season?.ToString());
            if (group.Category == MediaLibraryCategory.TvEpisode)
            {
                var explicitOrdering = new[] { "AirsBeforeSeasonNumber", "AirsBeforeEpisodeNumber", "AirsAfterSeasonNumber", "AirsAfterEpisodeNumber" }
                    .Any(key => values.ContainsKey(key) || group.EditedFields.Contains(key));
                Set("EpisodeNumberText", v => group.EpisodeNumberText = v, fallback: parsed?.NumberText);
                Set("EpisodeType", v => group.EpisodeType = v?.ToLowerInvariant(), fallback: parsed?.EpisodeType);
                Set("AirsBeforeSeasonNumber", v => group.AirsBeforeSeasonNumber = Number(v));
                Set("AirsBeforeEpisodeNumber", v => group.AirsBeforeEpisodeNumber = Number(v));
                Set("AirsAfterSeasonNumber", v => group.AirsAfterSeasonNumber = Number(v), fallback: !explicitOrdering && parsed?.AfterEpisode is not null ? group.ParentIndexNumber?.ToString() : null);
                Set("AirsAfterEpisodeNumber", v => group.AirsAfterEpisodeNumber = Number(v), fallback: explicitOrdering ? null : parsed?.AfterEpisode?.ToString());
            }
        }
    }

    public static string Normalize(string? value) => string.Join(" ", (value ?? "").Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Normalize().ToUpperInvariant();
    public static bool Compatible(int? a, int? b) => a is null || b is null || a == b;

    public static void ResolveAlbum(MediaImportGroupViewModel group, IEnumerable<MediaImportGroupViewModel> groups)
    {
        var name = Normalize(group.Album);
        if (name.Length == 0 || group.EditedFields.Contains("AlbumTarget")) return;
        var artist = Normalize(group.AlbumArtist);
        var file = group.Files.FirstOrDefault();
        var directory = file?.LocalMetadata?.AlbumDirectory;
        if (string.IsNullOrWhiteSpace(directory)) directory = file is null ? group.Id.ToString() : Path.GetDirectoryName(file.Path);
        var identity = name + "\u001f" + artist + "\u001fpath:" + Normalize(directory);
        group.AlbumIdentity = identity;
        var peers = groups.Where(g => g.Id != group.Id && g.AlbumIdentity == identity && Normalize(g.NewAlbumName) == name &&
            g.NewAlbumDraftId is not null && Compatible(g.AlbumYear, group.AlbumYear)).ToArray();
        // A stable session target survives partial commits, even without an album artist.
        if (peers.Length > 0)
        {
            if (peers.Select(g => g.AlbumYear).OfType<int>().Distinct().Count() > 1 || peers.Select(g => g.NewAlbumDraftId).Distinct().Count() > 1) return;
            group.NewAlbumDraftId = peers[0].NewAlbumDraftId;
            group.NewAlbumName = peers[0].NewAlbumName;
            group.AlbumYear ??= peers[0].AlbumYear;
            foreach (var peer in peers.Where(g => !g.IsCompleted)) peer.AlbumYear ??= group.AlbumYear;
            return;
        }
        group.NewAlbumDraftId = Guid.NewGuid();
        group.NewAlbumName = group.Album!.Trim();
    }
}


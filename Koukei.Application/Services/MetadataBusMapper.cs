using System.Collections;
using System.Globalization;
using Core = Koukei.Metadata.Models;
using DataDtos = Koukei.Data.Dtos;
using DataEnums = Koukei.Data.Enums;
using BusModels = Koukei.Application.Models;
using Merge = Koukei.Metadata.Merging;

namespace Koukei.Application.Services;

internal static class MetadataBusMapper
{
    public static Core.MetadataMediaKind ToCoreKind(DataEnums.MediaItemKind kind) => kind switch
    {
        DataEnums.MediaItemKind.Audio => Core.MetadataMediaKind.OtherAudio,
        DataEnums.MediaItemKind.AudioRecording => Core.MetadataMediaKind.AudioRecording,
        DataEnums.MediaItemKind.Music => Core.MetadataMediaKind.MusicTrack,
        DataEnums.MediaItemKind.MusicAlbum => Core.MetadataMediaKind.MusicAlbum,
        DataEnums.MediaItemKind.AudioBook => Core.MetadataMediaKind.AudioBook,
        DataEnums.MediaItemKind.AudioBookSeries => Core.MetadataMediaKind.AudioBookSeries,
        DataEnums.MediaItemKind.RadioEpisode => Core.MetadataMediaKind.RadioEpisode,
        DataEnums.MediaItemKind.Radio => Core.MetadataMediaKind.Radio,
        DataEnums.MediaItemKind.Video => Core.MetadataMediaKind.OtherVideo,
        DataEnums.MediaItemKind.VideoRecording => Core.MetadataMediaKind.VideoRecording,
        DataEnums.MediaItemKind.Movie => Core.MetadataMediaKind.Movie,
        DataEnums.MediaItemKind.MovieSeries => Core.MetadataMediaKind.MovieSeries,
        DataEnums.MediaItemKind.TvEpisode => Core.MetadataMediaKind.TvEpisode,
        DataEnums.MediaItemKind.TvSeason => Core.MetadataMediaKind.TvSeason,
        DataEnums.MediaItemKind.TvSeries => Core.MetadataMediaKind.TvSeries,
        DataEnums.MediaItemKind.MusicVideo => Core.MetadataMediaKind.MusicVideo,
        DataEnums.MediaItemKind.Book => Core.MetadataMediaKind.Book,
        DataEnums.MediaItemKind.BookSeries => Core.MetadataMediaKind.BookSeries,
        _ => Core.MetadataMediaKind.Unknown
    };

    public static BusModels.MetadataMediaKind ToBusKind(DataEnums.MediaItemKind kind) => kind switch
    {
        DataEnums.MediaItemKind.Audio => BusModels.MetadataMediaKind.OtherAudio,
        DataEnums.MediaItemKind.AudioRecording => BusModels.MetadataMediaKind.AudioRecording,
        DataEnums.MediaItemKind.Music => BusModels.MetadataMediaKind.MusicTrack,
        DataEnums.MediaItemKind.MusicAlbum => BusModels.MetadataMediaKind.MusicAlbum,
        DataEnums.MediaItemKind.AudioBook => BusModels.MetadataMediaKind.AudioBook,
        DataEnums.MediaItemKind.AudioBookSeries => BusModels.MetadataMediaKind.AudioBookSeries,
        DataEnums.MediaItemKind.RadioEpisode => BusModels.MetadataMediaKind.RadioEpisode,
        DataEnums.MediaItemKind.Radio => BusModels.MetadataMediaKind.Radio,
        DataEnums.MediaItemKind.Video => BusModels.MetadataMediaKind.OtherVideo,
        DataEnums.MediaItemKind.VideoRecording => BusModels.MetadataMediaKind.VideoRecording,
        DataEnums.MediaItemKind.Movie => BusModels.MetadataMediaKind.Movie,
        DataEnums.MediaItemKind.MovieSeries => BusModels.MetadataMediaKind.MovieSeries,
        DataEnums.MediaItemKind.TvEpisode => BusModels.MetadataMediaKind.TvEpisode,
        DataEnums.MediaItemKind.TvSeason => BusModels.MetadataMediaKind.TvSeason,
        DataEnums.MediaItemKind.TvSeries => BusModels.MetadataMediaKind.TvSeries,
        DataEnums.MediaItemKind.MusicVideo => BusModels.MetadataMediaKind.MusicVideo,
        DataEnums.MediaItemKind.Book => BusModels.MetadataMediaKind.Book,
        DataEnums.MediaItemKind.BookSeries => BusModels.MetadataMediaKind.BookSeries,
        _ => BusModels.MetadataMediaKind.Unknown
    };

    public static BusModels.MetadataMediaKind ToBusKind(Core.MetadataMediaKind kind) => kind switch
    {
        Core.MetadataMediaKind.OtherAudio => BusModels.MetadataMediaKind.OtherAudio,
        Core.MetadataMediaKind.AudioRecording => BusModels.MetadataMediaKind.AudioRecording,
        Core.MetadataMediaKind.MusicTrack => BusModels.MetadataMediaKind.MusicTrack,
        Core.MetadataMediaKind.MusicAlbum => BusModels.MetadataMediaKind.MusicAlbum,
        Core.MetadataMediaKind.AudioBook => BusModels.MetadataMediaKind.AudioBook,
        Core.MetadataMediaKind.AudioBookSeries => BusModels.MetadataMediaKind.AudioBookSeries,
        Core.MetadataMediaKind.RadioEpisode => BusModels.MetadataMediaKind.RadioEpisode,
        Core.MetadataMediaKind.Radio => BusModels.MetadataMediaKind.Radio,
        Core.MetadataMediaKind.OtherVideo => BusModels.MetadataMediaKind.OtherVideo,
        Core.MetadataMediaKind.VideoRecording => BusModels.MetadataMediaKind.VideoRecording,
        Core.MetadataMediaKind.Movie => BusModels.MetadataMediaKind.Movie,
        Core.MetadataMediaKind.MovieSeries => BusModels.MetadataMediaKind.MovieSeries,
        Core.MetadataMediaKind.TvEpisode => BusModels.MetadataMediaKind.TvEpisode,
        Core.MetadataMediaKind.TvSeason => BusModels.MetadataMediaKind.TvSeason,
        Core.MetadataMediaKind.TvSeries => BusModels.MetadataMediaKind.TvSeries,
        Core.MetadataMediaKind.MusicVideo => BusModels.MetadataMediaKind.MusicVideo,
        Core.MetadataMediaKind.Book => BusModels.MetadataMediaKind.Book,
        Core.MetadataMediaKind.BookSeries => BusModels.MetadataMediaKind.BookSeries,
        _ => BusModels.MetadataMediaKind.Unknown
    };

    public static Core.MetadataDocument ToCurrentDocument(DataDtos.MetadataItemSnapshot snapshot)
    {
        var fields = new Dictionary<Core.MetadataField, Core.MetadataValue>
        {
            [Core.MetadataField.Name] = Core.MetadataValue.Provided(snapshot.Name),
            [Core.MetadataField.SortName] = Core.MetadataValue.Provided(snapshot.SortName),
            [Core.MetadataField.OriginalTitle] = Core.MetadataValue.Provided(snapshot.OriginalTitle),
            [Core.MetadataField.Overview] = Core.MetadataValue.Provided(snapshot.Overview),
            [Core.MetadataField.Tagline] = Core.MetadataValue.Provided(snapshot.Tagline),
            [Core.MetadataField.OfficialRating] = Core.MetadataValue.Provided(snapshot.OfficialRating),
            [Core.MetadataField.Artist] = Core.MetadataValue.Provided(snapshot.Artist),
            [Core.MetadataField.Album] = Core.MetadataValue.Provided(snapshot.Album),
            [Core.MetadataField.ProductionYear] = Core.MetadataValue.Provided(snapshot.ProductionYear),
            [Core.MetadataField.PremiereDate] = Core.MetadataValue.Provided(snapshot.PremiereDate),
            [Core.MetadataField.ReleaseDate] = Core.MetadataValue.Provided(snapshot.ReleaseDate),
            [Core.MetadataField.IndexNumber] = Core.MetadataValue.Provided(snapshot.IndexNumber),
            [Core.MetadataField.ParentIndexNumber] = Core.MetadataValue.Provided(snapshot.ParentIndexNumber),
            [Core.MetadataField.EpisodeNumberText] = Core.MetadataValue.Provided(snapshot.EpisodeNumberText),
            [Core.MetadataField.EpisodeType] = Core.MetadataValue.Provided(snapshot.EpisodeType),
            [Core.MetadataField.AirsBeforeSeasonNumber] = Core.MetadataValue.Provided(snapshot.AirsBeforeSeasonNumber),
            [Core.MetadataField.AirsBeforeEpisodeNumber] = Core.MetadataValue.Provided(snapshot.AirsBeforeEpisodeNumber),
            [Core.MetadataField.AirsAfterSeasonNumber] = Core.MetadataValue.Provided(snapshot.AirsAfterSeasonNumber),
            [Core.MetadataField.AirsAfterEpisodeNumber] = Core.MetadataValue.Provided(snapshot.AirsAfterEpisodeNumber),
            [Core.MetadataField.Genres] = Core.MetadataValue.Provided(snapshot.Genres.ToArray()),
            [Core.MetadataField.Tags] = Core.MetadataValue.Provided(snapshot.Tags.ToArray()),
            [Core.MetadataField.Studios] = Core.MetadataValue.Provided(snapshot.Studios.Select(x => new Core.MetadataStudio(x.Name, x.StudioId, x.NewDraftId, x.ProviderKey, x.ResourceType, x.ExternalId, x.Disambiguation, snapshot.DatabaseId)).ToArray()),
            [Core.MetadataField.People] = Core.MetadataValue.Provided(
                snapshot.People.Select(x => ToCorePerson(x) with { LocalDatabaseId = snapshot.DatabaseId }).ToArray())
        };

        var rating = snapshot.Ratings.FirstOrDefault(value => value.Value is not null);
        fields[Core.MetadataField.CommunityRating] = Core.MetadataValue.Provided(
            rating?.Value is { } value ? Convert.ToDouble(value, CultureInfo.InvariantCulture) : null);

        return new Core.MetadataDocument(
            ToCoreKind(snapshot.ItemKind),
            new Core.MetadataSource(Core.MetadataSourceKind.FilenameFallback, "database"),
            fields,
            snapshot.ExternalIds.ToDictionary(
                value => value.ProviderKey,
                value => value.ExternalId,
                StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Providers expose hierarchy-specific number fields while Koukei stores a
    /// stable IndexNumber/ParentIndexNumber pair. Normalize before planning so
    /// one database field can never receive two competing proposals.
    /// </summary>
    public static Core.MetadataDocument NormalizeForStorage(Core.MetadataDocument document)
    {
        var fields = document.Fields.ToDictionary(entry => entry.Key, entry => entry.Value);
        if (document[Core.MetadataField.People].IsProvided) fields.Remove(Core.MetadataField.Artist);
        switch (document.MediaKind)
        {
            case Core.MetadataMediaKind.TvEpisode:
                Move(fields, Core.MetadataField.EpisodeNumber, Core.MetadataField.IndexNumber);
                Move(fields, Core.MetadataField.SeasonNumber, Core.MetadataField.ParentIndexNumber);
                break;
            case Core.MetadataMediaKind.TvSeason:
                Move(fields, Core.MetadataField.SeasonNumber, Core.MetadataField.IndexNumber);
                break;
            case Core.MetadataMediaKind.MusicTrack:
                Move(fields, Core.MetadataField.TrackNumber, Core.MetadataField.IndexNumber);
                Move(fields, Core.MetadataField.DiscNumber, Core.MetadataField.ParentIndexNumber);
                break;
        }

        return new Core.MetadataDocument(document.MediaKind, document.Source, fields, document.ExternalIds);
    }

    public static IReadOnlySet<Core.MetadataField> ToCoreLocks(DataDtos.MetadataItemSnapshot snapshot)
    {
        var fields = snapshot.FieldLocks
            .Select(value => TryToCoreField(value.Field, out var field) ? field : (Core.MetadataField?)null)
            .Where(field => field is not null).Select(field => field!.Value).ToHashSet();
        if (Koukei.Data.Services.MediaCreditProjection.HasArtistProjection(snapshot.ItemKind) &&
            fields.Overlaps([Core.MetadataField.People, Core.MetadataField.Artist]))
            fields.UnionWith([Core.MetadataField.People, Core.MetadataField.Artist]);
        return fields;
    }

    public static IReadOnlyDictionary<Core.MetadataField, Merge.MetadataFieldProvenance> ToCoreProvenance(
        DataDtos.MetadataItemSnapshot snapshot)
    {
        var result = new Dictionary<Core.MetadataField, Merge.MetadataFieldProvenance>();
        foreach (var source in snapshot.FieldSources)
        {
            if (!TryToCoreField(source.Field, out var field))
            {
                continue;
            }

            result[field] = new Merge.MetadataFieldProvenance(
                field,
                new Core.MetadataSource(
                    ToCoreSource(source.SourceKind),
                    source.ProviderKey ?? source.SourceKind.ToString(),
                    source.ExternalId,
                    source.DateApplied),
                source.DateApplied ?? DateTimeOffset.MinValue,
                source.PayloadHash);
        }

        return result;
    }

    public static bool TryToBusField(Core.MetadataField field, out BusModels.MetadataField mapped)
    {
        mapped = field switch
        {
            Core.MetadataField.Name => BusModels.MetadataField.Name,
            Core.MetadataField.SortName => BusModels.MetadataField.SortName,
            Core.MetadataField.OriginalTitle => BusModels.MetadataField.OriginalTitle,
            Core.MetadataField.Overview => BusModels.MetadataField.Overview,
            Core.MetadataField.Tagline => BusModels.MetadataField.Tagline,
            Core.MetadataField.OfficialRating => BusModels.MetadataField.OfficialRating,
            Core.MetadataField.Artist => BusModels.MetadataField.Artist,
            Core.MetadataField.Album => BusModels.MetadataField.Album,
            Core.MetadataField.ProductionYear => BusModels.MetadataField.ProductionYear,
            Core.MetadataField.PremiereDate => BusModels.MetadataField.PremiereDate,
            Core.MetadataField.ReleaseDate => BusModels.MetadataField.ReleaseDate,
            Core.MetadataField.IndexNumber => BusModels.MetadataField.IndexNumber,
            Core.MetadataField.ParentIndexNumber => BusModels.MetadataField.ParentIndexNumber,
            Core.MetadataField.EpisodeNumberText => BusModels.MetadataField.EpisodeNumberText,
            Core.MetadataField.EpisodeType => BusModels.MetadataField.EpisodeType,
            Core.MetadataField.AirsBeforeSeasonNumber => BusModels.MetadataField.AirsBeforeSeasonNumber,
            Core.MetadataField.AirsBeforeEpisodeNumber => BusModels.MetadataField.AirsBeforeEpisodeNumber,
            Core.MetadataField.AirsAfterSeasonNumber => BusModels.MetadataField.AirsAfterSeasonNumber,
            Core.MetadataField.AirsAfterEpisodeNumber => BusModels.MetadataField.AirsAfterEpisodeNumber,
            Core.MetadataField.Genres => BusModels.MetadataField.Genres,
            Core.MetadataField.Tags => BusModels.MetadataField.Tags,
            Core.MetadataField.Studios => BusModels.MetadataField.Studios,
            Core.MetadataField.People => BusModels.MetadataField.People,
            Core.MetadataField.CommunityRating => BusModels.MetadataField.Ratings,
            Core.MetadataField.ProviderIds => BusModels.MetadataField.ExternalIds,
            Core.MetadataField.PrimaryImage or Core.MetadataField.BackdropImages or
                Core.MetadataField.ThumbImage or Core.MetadataField.LogoImage or
                Core.MetadataField.BannerImage => BusModels.MetadataField.Images,
            _ => default
        };
        return field is Core.MetadataField.Name or Core.MetadataField.SortName or
            Core.MetadataField.OriginalTitle or Core.MetadataField.Overview or Core.MetadataField.Tagline or
            Core.MetadataField.OfficialRating or
            Core.MetadataField.Artist or Core.MetadataField.Album or
            Core.MetadataField.ProductionYear or Core.MetadataField.PremiereDate or
            Core.MetadataField.ReleaseDate or Core.MetadataField.IndexNumber or
            Core.MetadataField.EpisodeNumberText or Core.MetadataField.EpisodeType or Core.MetadataField.AirsBeforeSeasonNumber or Core.MetadataField.AirsBeforeEpisodeNumber or Core.MetadataField.AirsAfterSeasonNumber or Core.MetadataField.AirsAfterEpisodeNumber or
            Core.MetadataField.ParentIndexNumber or Core.MetadataField.Genres or
            Core.MetadataField.Tags or Core.MetadataField.Studios or Core.MetadataField.People or
            Core.MetadataField.CommunityRating or Core.MetadataField.ProviderIds or
            Core.MetadataField.PrimaryImage or Core.MetadataField.BackdropImages or
            Core.MetadataField.ThumbImage or Core.MetadataField.LogoImage or Core.MetadataField.BannerImage;
    }

    public static bool TryToCoreField(BusModels.MetadataField field, out Core.MetadataField mapped)
    {
        mapped = field switch
        {
            BusModels.MetadataField.Name => Core.MetadataField.Name,
            BusModels.MetadataField.SortName => Core.MetadataField.SortName,
            BusModels.MetadataField.OriginalTitle => Core.MetadataField.OriginalTitle,
            BusModels.MetadataField.Overview => Core.MetadataField.Overview,
            BusModels.MetadataField.Tagline => Core.MetadataField.Tagline,
            BusModels.MetadataField.OfficialRating => Core.MetadataField.OfficialRating,
            BusModels.MetadataField.Artist => Core.MetadataField.Artist,
            BusModels.MetadataField.Album => Core.MetadataField.Album,
            BusModels.MetadataField.ProductionYear => Core.MetadataField.ProductionYear,
            BusModels.MetadataField.PremiereDate => Core.MetadataField.PremiereDate,
            BusModels.MetadataField.ReleaseDate => Core.MetadataField.ReleaseDate,
            BusModels.MetadataField.IndexNumber => Core.MetadataField.IndexNumber,
            BusModels.MetadataField.ParentIndexNumber => Core.MetadataField.ParentIndexNumber,
            BusModels.MetadataField.EpisodeNumberText => Core.MetadataField.EpisodeNumberText,
            BusModels.MetadataField.EpisodeType => Core.MetadataField.EpisodeType,
            BusModels.MetadataField.AirsBeforeSeasonNumber => Core.MetadataField.AirsBeforeSeasonNumber,
            BusModels.MetadataField.AirsBeforeEpisodeNumber => Core.MetadataField.AirsBeforeEpisodeNumber,
            BusModels.MetadataField.AirsAfterSeasonNumber => Core.MetadataField.AirsAfterSeasonNumber,
            BusModels.MetadataField.AirsAfterEpisodeNumber => Core.MetadataField.AirsAfterEpisodeNumber,
            BusModels.MetadataField.Genres => Core.MetadataField.Genres,
            BusModels.MetadataField.Tags => Core.MetadataField.Tags,
            BusModels.MetadataField.Studios => Core.MetadataField.Studios,
            BusModels.MetadataField.People => Core.MetadataField.People,
            BusModels.MetadataField.Ratings => Core.MetadataField.CommunityRating,
            BusModels.MetadataField.ExternalIds => Core.MetadataField.ProviderIds,
            BusModels.MetadataField.Images => Core.MetadataField.PrimaryImage,
            _ => default
        };
        return field is BusModels.MetadataField.Name or BusModels.MetadataField.SortName or
            BusModels.MetadataField.OriginalTitle or BusModels.MetadataField.Overview or BusModels.MetadataField.Tagline or
            BusModels.MetadataField.OfficialRating or
            BusModels.MetadataField.Artist or BusModels.MetadataField.Album or
            BusModels.MetadataField.ProductionYear or BusModels.MetadataField.PremiereDate or
            BusModels.MetadataField.ReleaseDate or BusModels.MetadataField.IndexNumber or
            BusModels.MetadataField.EpisodeNumberText or BusModels.MetadataField.EpisodeType or BusModels.MetadataField.AirsBeforeSeasonNumber or BusModels.MetadataField.AirsBeforeEpisodeNumber or BusModels.MetadataField.AirsAfterSeasonNumber or BusModels.MetadataField.AirsAfterEpisodeNumber or
            BusModels.MetadataField.ParentIndexNumber or BusModels.MetadataField.Genres or
            BusModels.MetadataField.Tags or BusModels.MetadataField.Studios or
            BusModels.MetadataField.People or BusModels.MetadataField.Ratings or
            BusModels.MetadataField.ExternalIds or BusModels.MetadataField.Images;
    }

    public static bool TryToCoreField(DataEnums.MetadataField field, out Core.MetadataField mapped)
    {
        if (TryToBusField(field, out var busField))
        {
            return TryToCoreField(busField, out mapped);
        }

        mapped = default;
        return false;
    }

    public static bool TryToDataField(BusModels.MetadataField field, out DataEnums.MetadataField mapped)
    {
        mapped = field switch
        {
            BusModels.MetadataField.Name => DataEnums.MetadataField.Name,
            BusModels.MetadataField.SortName => DataEnums.MetadataField.SortName,
            BusModels.MetadataField.OriginalTitle => DataEnums.MetadataField.OriginalTitle,
            BusModels.MetadataField.Overview => DataEnums.MetadataField.Overview,
            BusModels.MetadataField.Tagline => DataEnums.MetadataField.Tagline,
            BusModels.MetadataField.OfficialRating => DataEnums.MetadataField.OfficialRating,
            BusModels.MetadataField.ProductionYear => DataEnums.MetadataField.ProductionYear,
            BusModels.MetadataField.PremiereDate => DataEnums.MetadataField.PremiereDate,
            BusModels.MetadataField.ReleaseDate => DataEnums.MetadataField.ReleaseDate,
            BusModels.MetadataField.Artist => DataEnums.MetadataField.Artist,
            BusModels.MetadataField.Album => DataEnums.MetadataField.Album,
            BusModels.MetadataField.IndexNumber => DataEnums.MetadataField.IndexNumber,
            BusModels.MetadataField.ParentIndexNumber => DataEnums.MetadataField.ParentIndexNumber,
            BusModels.MetadataField.EpisodeNumberText => DataEnums.MetadataField.EpisodeNumberText,
            BusModels.MetadataField.EpisodeType => DataEnums.MetadataField.EpisodeType,
            BusModels.MetadataField.AirsBeforeSeasonNumber => DataEnums.MetadataField.AirsBeforeSeasonNumber,
            BusModels.MetadataField.AirsBeforeEpisodeNumber => DataEnums.MetadataField.AirsBeforeEpisodeNumber,
            BusModels.MetadataField.AirsAfterSeasonNumber => DataEnums.MetadataField.AirsAfterSeasonNumber,
            BusModels.MetadataField.AirsAfterEpisodeNumber => DataEnums.MetadataField.AirsAfterEpisodeNumber,
            BusModels.MetadataField.Genres => DataEnums.MetadataField.Genres,
            BusModels.MetadataField.Tags => DataEnums.MetadataField.Tags,
            BusModels.MetadataField.Studios => DataEnums.MetadataField.Studios,
            BusModels.MetadataField.People => DataEnums.MetadataField.People,
            BusModels.MetadataField.Ratings => DataEnums.MetadataField.Ratings,
            BusModels.MetadataField.ExternalIds => DataEnums.MetadataField.ExternalIds,
            BusModels.MetadataField.Images => DataEnums.MetadataField.Images,
            _ => default
        };
        return Enum.IsDefined(field);
    }

    public static bool TryToBusField(DataEnums.MetadataField field, out BusModels.MetadataField mapped)
    {
        mapped = field switch
        {
            DataEnums.MetadataField.Name => BusModels.MetadataField.Name,
            DataEnums.MetadataField.SortName => BusModels.MetadataField.SortName,
            DataEnums.MetadataField.OriginalTitle => BusModels.MetadataField.OriginalTitle,
            DataEnums.MetadataField.Overview => BusModels.MetadataField.Overview,
            DataEnums.MetadataField.Tagline => BusModels.MetadataField.Tagline,
            DataEnums.MetadataField.OfficialRating => BusModels.MetadataField.OfficialRating,
            DataEnums.MetadataField.ProductionYear => BusModels.MetadataField.ProductionYear,
            DataEnums.MetadataField.PremiereDate => BusModels.MetadataField.PremiereDate,
            DataEnums.MetadataField.ReleaseDate => BusModels.MetadataField.ReleaseDate,
            DataEnums.MetadataField.Artist => BusModels.MetadataField.Artist,
            DataEnums.MetadataField.Album => BusModels.MetadataField.Album,
            DataEnums.MetadataField.IndexNumber => BusModels.MetadataField.IndexNumber,
            DataEnums.MetadataField.ParentIndexNumber => BusModels.MetadataField.ParentIndexNumber,
            DataEnums.MetadataField.EpisodeNumberText => BusModels.MetadataField.EpisodeNumberText,
            DataEnums.MetadataField.EpisodeType => BusModels.MetadataField.EpisodeType,
            DataEnums.MetadataField.AirsBeforeSeasonNumber => BusModels.MetadataField.AirsBeforeSeasonNumber,
            DataEnums.MetadataField.AirsBeforeEpisodeNumber => BusModels.MetadataField.AirsBeforeEpisodeNumber,
            DataEnums.MetadataField.AirsAfterSeasonNumber => BusModels.MetadataField.AirsAfterSeasonNumber,
            DataEnums.MetadataField.AirsAfterEpisodeNumber => BusModels.MetadataField.AirsAfterEpisodeNumber,
            DataEnums.MetadataField.Genres => BusModels.MetadataField.Genres,
            DataEnums.MetadataField.Tags => BusModels.MetadataField.Tags,
            DataEnums.MetadataField.Studios => BusModels.MetadataField.Studios,
            DataEnums.MetadataField.People => BusModels.MetadataField.People,
            DataEnums.MetadataField.Ratings => BusModels.MetadataField.Ratings,
            DataEnums.MetadataField.ExternalIds => BusModels.MetadataField.ExternalIds,
            DataEnums.MetadataField.Images => BusModels.MetadataField.Images,
            _ => default
        };
        return Enum.IsDefined(field);
    }

    public static DataEnums.MetadataSourceKind ToDataSource(Core.MetadataSourceKind source) => source switch
    {
        Core.MetadataSourceKind.User => DataEnums.MetadataSourceKind.User,
        Core.MetadataSourceKind.LocalNfo => DataEnums.MetadataSourceKind.LocalNfo,
        Core.MetadataSourceKind.EmbeddedTag => DataEnums.MetadataSourceKind.EmbeddedTag,
        Core.MetadataSourceKind.LocalImage => DataEnums.MetadataSourceKind.LocalFile,
        Core.MetadataSourceKind.RemoteProvider => DataEnums.MetadataSourceKind.RemoteProvider,
        _ => DataEnums.MetadataSourceKind.FileName
    };

    public static BusModels.MetadataSourceKind ToBusSource(Core.MetadataSourceKind source) => source switch
    {
        Core.MetadataSourceKind.User => BusModels.MetadataSourceKind.User,
        Core.MetadataSourceKind.LocalNfo => BusModels.MetadataSourceKind.LocalNfo,
        Core.MetadataSourceKind.EmbeddedTag => BusModels.MetadataSourceKind.EmbeddedTag,
        Core.MetadataSourceKind.LocalImage => BusModels.MetadataSourceKind.LocalImage,
        Core.MetadataSourceKind.RemoteProvider => BusModels.MetadataSourceKind.RemoteProvider,
        _ => BusModels.MetadataSourceKind.FileName
    };

    public static BusModels.MetadataSourceKind ToBusSource(DataEnums.MetadataSourceKind source) => source switch
    {
        DataEnums.MetadataSourceKind.User => BusModels.MetadataSourceKind.User,
        DataEnums.MetadataSourceKind.LocalNfo => BusModels.MetadataSourceKind.LocalNfo,
        DataEnums.MetadataSourceKind.EmbeddedTag => BusModels.MetadataSourceKind.EmbeddedTag,
        DataEnums.MetadataSourceKind.RemoteProvider => BusModels.MetadataSourceKind.RemoteProvider,
        DataEnums.MetadataSourceKind.FileName or DataEnums.MetadataSourceKind.LocalFile =>
            BusModels.MetadataSourceKind.FileName,
        _ => BusModels.MetadataSourceKind.Unknown
    };

    public static Core.MetadataSourceKind ToCoreSource(DataEnums.MetadataSourceKind source) => source switch
    {
        DataEnums.MetadataSourceKind.User => Core.MetadataSourceKind.User,
        DataEnums.MetadataSourceKind.LocalNfo => Core.MetadataSourceKind.LocalNfo,
        DataEnums.MetadataSourceKind.EmbeddedTag => Core.MetadataSourceKind.EmbeddedTag,
        DataEnums.MetadataSourceKind.LocalFile => Core.MetadataSourceKind.LocalImage,
        DataEnums.MetadataSourceKind.RemoteProvider => Core.MetadataSourceKind.RemoteProvider,
        _ => Core.MetadataSourceKind.FilenameFallback
    };

    public static IReadOnlyList<BusModels.MetadataCreditPreview>? CreditPreview(Core.MetadataValue value) =>
        value.Value is IEnumerable<Core.MetadataPerson> people ? people.OrderBy(person => person.SortOrder ?? 0)
            .Select(person => new BusModels.MetadataCreditPreview(person.Name,
                Enum.TryParse<BusModels.MediaCreditRole>(person.Kind.ToString(), out var role) ? role : BusModels.MediaCreditRole.Unknown,
                person.CreditedAs, person.Role)).ToArray() : null;

    public static string FormatValue(Core.MetadataValue value)
    {
        if (!value.IsProvided || value.Value is null)
        {
            return string.Empty;
        }

        return value.Value switch
        {
            string text => text,
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeSpan duration => duration.ToString("c", CultureInfo.InvariantCulture),
            IEnumerable<Core.MetadataPerson> people => string.Join(", ", people.Select(person => person.Name)),
            IEnumerable<string> items => string.Join(", ", items),
            IEnumerable items => string.Join(", ", items.Cast<object?>().Select(item => item?.ToString())),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty,
            _ => value.Value.ToString() ?? string.Empty
        };
    }

    public static Core.MetadataPerson ToCorePerson(DataDtos.MetadataPersonValue person) =>
        new(person.Name, ToCorePersonKind(person.Role), person.RoleName, person.SortOrder, person.ProviderIds, person.PersonId, person.CreditedAs, person.LocalDatabaseId);

    public static DataDtos.MetadataPersonValue ToDataPerson(Core.MetadataPerson person) =>
        new(person.Name, ToDataRole(person.Kind), person.SortOrder ?? 0, RoleName: person.Role, PersonId: person.LocalPersonId, ProviderIds: person.ProviderIds, CreditedAs: person.CreditedAs, LocalDatabaseId: person.LocalDatabaseId);

    private static Core.MetadataPersonKind ToCorePersonKind(DataEnums.RoleKind kind) => kind switch
    {
        DataEnums.RoleKind.Actor => Core.MetadataPersonKind.Actor,
        DataEnums.RoleKind.Director => Core.MetadataPersonKind.Director,
        DataEnums.RoleKind.Writer => Core.MetadataPersonKind.Writer,
        DataEnums.RoleKind.Producer => Core.MetadataPersonKind.Producer,
        DataEnums.RoleKind.Creator => Core.MetadataPersonKind.Creator,
        DataEnums.RoleKind.Artist => Core.MetadataPersonKind.Artist,
        DataEnums.RoleKind.AlbumArtist => Core.MetadataPersonKind.AlbumArtist,
        DataEnums.RoleKind.Composer => Core.MetadataPersonKind.Composer,
        DataEnums.RoleKind.Conductor => Core.MetadataPersonKind.Conductor,
        DataEnums.RoleKind.Lyricist => Core.MetadataPersonKind.Lyricist,
        DataEnums.RoleKind.Author => Core.MetadataPersonKind.Author,
        DataEnums.RoleKind.Illustrator => Core.MetadataPersonKind.Illustrator,
        DataEnums.RoleKind.GuestStar => Core.MetadataPersonKind.GuestStar,
        _ => Enum.TryParse<Core.MetadataPersonKind>(kind.ToString(), out var value) ? value : Core.MetadataPersonKind.Other
    };

    private static DataEnums.RoleKind ToDataRole(Core.MetadataPersonKind kind) => kind switch
    {
        Core.MetadataPersonKind.Actor => DataEnums.RoleKind.Actor,
        Core.MetadataPersonKind.Director => DataEnums.RoleKind.Director,
        Core.MetadataPersonKind.Writer => DataEnums.RoleKind.Writer,
        Core.MetadataPersonKind.Producer => DataEnums.RoleKind.Producer,
        Core.MetadataPersonKind.Creator => DataEnums.RoleKind.Creator,
        Core.MetadataPersonKind.Artist => DataEnums.RoleKind.Artist,
        Core.MetadataPersonKind.AlbumArtist => DataEnums.RoleKind.AlbumArtist,
        Core.MetadataPersonKind.Composer => DataEnums.RoleKind.Composer,
        Core.MetadataPersonKind.Conductor => DataEnums.RoleKind.Conductor,
        Core.MetadataPersonKind.Lyricist => DataEnums.RoleKind.Lyricist,
        Core.MetadataPersonKind.Author => DataEnums.RoleKind.Author,
        Core.MetadataPersonKind.Illustrator => DataEnums.RoleKind.Illustrator,
        Core.MetadataPersonKind.GuestStar => DataEnums.RoleKind.GuestStar,
        _ => Enum.TryParse<DataEnums.RoleKind>(kind.ToString(), out var value) ? value : DataEnums.RoleKind.Unknown
    };

    private static void Move(
        IDictionary<Core.MetadataField, Core.MetadataValue> fields,
        Core.MetadataField from,
        Core.MetadataField to)
    {
        if (fields.TryGetValue(from, out var value) && !fields.ContainsKey(to))
        {
            fields[to] = value;
        }

        fields.Remove(from);
    }
}



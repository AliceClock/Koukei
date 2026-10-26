using System.Collections;
using System.Collections.ObjectModel;

namespace Koukei.Metadata.Models;

public enum MetadataMediaKind
{
    Unknown = 0,
    Movie,
    MovieSeries,
    TvSeries,
    TvSeason,
    TvEpisode,
    MusicVideo,
    MusicAlbum,
    MusicTrack,
    AudioBookSeries,
    AudioBook,
    Radio,
    RadioEpisode,
    AudioRecording,
    VideoRecording,
    OtherAudio,
    OtherVideo,
    Book,
    BookSeries
}

public enum MetadataField
{
    Name = 0,
    OriginalTitle,
    SortName,
    Overview,
    Tagline,
    ProductionYear,
    PremiereDate,
    ReleaseDate,
    EndDate,
    Runtime,
    OfficialRating,
    CommunityRating,
    CriticRating,
    Status,
    Genres,
    Studios,
    Tags,
    People,
    ProductionCountries,
    SpokenLanguages,
    ProviderIds,
    IndexNumber,
    ParentIndexNumber,
    TrackNumber,
    DiscNumber,
    SeasonNumber,
    EpisodeNumber,
    PrimaryImage,
    BackdropImages,
    ThumbImage,
    LogoImage,
    BannerImage,
    Artist,
    Album,
    EpisodeNumberText,
    EpisodeType,
    AirsBeforeSeasonNumber,
    AirsBeforeEpisodeNumber,
    AirsAfterSeasonNumber,
    AirsAfterEpisodeNumber
}

public enum MetadataSourceKind
{
    FilenameFallback = 0,
    RemoteProvider = 10,
    EmbeddedTag = 20,
    LocalImage = 25,
    LocalNfo = 30,
    User = 40
}

public enum MetadataApplyMode
{
    FillMissing = 0,
    UpdateIdentified = 1,
    ReplaceWithConfirmation = 2
}

public enum MetadataImageType
{
    Primary = 0,
    Backdrop,
    Thumb,
    Logo,
    Banner
}

public enum MetadataPersonKind
{
    Actor = 0,
    Director,
    Writer,
    Producer,
    Creator,
    Artist,
    AlbumArtist,
    Composer,
    Conductor,
    Lyricist,
    Author,
    Illustrator,
    GuestStar,
    Other,
    Arranger, Engineer, Mixer, Remixer, Penciller, Inker, Colorist, Letterer, CoverArtist, Editor, Translator, Narrator, Performer
}

/// <summary>
/// A metadata value with an explicit presence bit. <see cref="NotProvided"/> means that a
/// provider made no statement about the field. <see cref="Provided"/> may contain null,
/// an empty string, or an empty collection and therefore can represent an explicit clear.
/// </summary>
public sealed class MetadataValue : IEquatable<MetadataValue>
{
    private MetadataValue(bool isProvided, object? value)
    {
        IsProvided = isProvided;
        Value = value;
    }

    public static MetadataValue NotProvided { get; } = new(false, null);

    public bool IsProvided { get; }

    public object? Value { get; }

    public bool IsEmpty => IsProvided && IsEmptyValue(Value);

    public static MetadataValue Provided(object? value) => new(true, Freeze(value));

    public static MetadataValue Empty() => Provided(null);

    public bool TryGet<T>(out T? value)
    {
        if (IsProvided && Value is T typed)
        {
            value = typed;
            return true;
        }

        value = default;
        return false;
    }

    public T? Get<T>() => Value is T typed ? typed : default;

    public bool Equals(MetadataValue? other)
    {
        if (other is null || IsProvided != other.IsProvided)
        {
            return false;
        }

        return ValuesEqual(Value, other.Value);
    }

    public override bool Equals(object? obj) => obj is MetadataValue other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsProvided);
        if (Value is IEnumerable enumerable and not string)
        {
            foreach (var item in enumerable)
            {
                hash.Add(item);
            }
        }
        else
        {
            hash.Add(Value);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => !IsProvided ? "<not provided>" : Value?.ToString() ?? "<empty>";

    internal static bool ValuesEqual(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
        {
            return true;
        }

        if (left is null || right is null)
        {
            return false;
        }

        if (left is IEnumerable leftItems && right is IEnumerable rightItems &&
            left is not string && right is not string)
        {
            return leftItems.Cast<object?>().SequenceEqual(rightItems.Cast<object?>());
        }

        return Equals(left, right);
    }

    private static bool IsEmptyValue(object? value)
    {
        return value switch
        {
            null => true,
            string text => string.IsNullOrWhiteSpace(text),
            IEnumerable enumerable => !enumerable.Cast<object?>().Any(),
            _ => false
        };
    }

    private static object? Freeze(object? value)
    {
        return value switch
        {
            null => null,
            string text => text,
            string[] items => Array.AsReadOnly(items.ToArray()),
            IReadOnlyCollection<string> items => Array.AsReadOnly(items.ToArray()),
            IEnumerable<string> items => Array.AsReadOnly(items.ToArray()),
            MetadataPerson[] people => Array.AsReadOnly(people.ToArray()),
            IEnumerable<MetadataPerson> people => Array.AsReadOnly(people.ToArray()),
            MetadataImageCandidate[] images => Array.AsReadOnly(images.ToArray()),
            IEnumerable<MetadataImageCandidate> images => Array.AsReadOnly(images.ToArray()),
            _ => value
        };
    }
}

public sealed record MetadataSource(
    MetadataSourceKind Kind,
    string Key,
    string? ExternalId = null,
    DateTimeOffset? RetrievedAt = null);

public sealed record MetadataPerson(
    string Name,
    MetadataPersonKind Kind,
    string? Role = null,
    int? SortOrder = null,
    IReadOnlyDictionary<string, string>? ProviderIds = null,
    Guid? LocalPersonId = null,
    string? CreditedAs = null, Guid? LocalDatabaseId = null);

public sealed record MetadataImageCandidate(
    MetadataImageType Type,
    Uri Uri,
    string ProviderKey,
    string? Language = null,
    int? Width = null,
    int? Height = null,
    double? Score = null,
    string? ContentHash = null,
    long? FileSize = null,
    bool IsLocal = false);

public sealed class MetadataDocument
{
    private readonly IReadOnlyDictionary<MetadataField, MetadataValue> _fields;
    private readonly IReadOnlyDictionary<string, string> _externalIds;

    public MetadataDocument(
        MetadataMediaKind mediaKind,
        MetadataSource source,
        IReadOnlyDictionary<MetadataField, MetadataValue>? fields = null,
        IReadOnlyDictionary<string, string>? externalIds = null)
    {
        MediaKind = mediaKind;
        Source = source ?? throw new ArgumentNullException(nameof(source));
        _fields = new ReadOnlyDictionary<MetadataField, MetadataValue>(
            new Dictionary<MetadataField, MetadataValue>(fields ?? new Dictionary<MetadataField, MetadataValue>()));
        _externalIds = new ReadOnlyDictionary<string, string>(
            new Dictionary<string, string>(externalIds ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase));
    }

    public MetadataMediaKind MediaKind { get; }

    public MetadataSource Source { get; }

    public IReadOnlyDictionary<MetadataField, MetadataValue> Fields => _fields;

    public IReadOnlyDictionary<string, string> ExternalIds => _externalIds;

    public MetadataValue this[MetadataField field] =>
        _fields.TryGetValue(field, out var value) ? value : MetadataValue.NotProvided;

    public MetadataDocument WithField(MetadataField field, object? value)
    {
        var fields = _fields.ToDictionary(entry => entry.Key, entry => entry.Value);
        fields[field] = MetadataValue.Provided(value);
        return new MetadataDocument(MediaKind, Source, fields, _externalIds);
    }

    public MetadataDocument WithoutField(MetadataField field)
    {
        var fields = _fields.ToDictionary(entry => entry.Key, entry => entry.Value);
        fields.Remove(field);
        return new MetadataDocument(MediaKind, Source, fields, _externalIds);
    }

    public MetadataDocument WithExternalId(string providerKey, string externalId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);
        var ids = new Dictionary<string, string>(_externalIds, StringComparer.OrdinalIgnoreCase)
        {
            [providerKey] = externalId
        };
        return new MetadataDocument(MediaKind, Source, _fields, ids);
    }
}

public sealed record MetadataHierarchyContext(
    string? ParentName = null,
    IReadOnlyDictionary<string, string>? ParentExternalIds = null,
    int? SeasonNumber = null,
    int? EpisodeNumber = null,
    int? DiscNumber = null,
    int? TrackNumber = null);

public sealed record MetadataLookup(
    Guid ItemId,
    MetadataMediaKind MediaKind,
    string? Name,
    string? OriginalTitle = null,
    int? ProductionYear = null,
    string? Path = null,
    string? Language = null,
    string? Region = null,
    IReadOnlyDictionary<string, string>? ExternalIds = null,
    MetadataHierarchyContext? Hierarchy = null);

public sealed record MetadataSearchRequest(
    MetadataMediaKind MediaKind,
    string Query,
    int? Year = null,
    string? Language = null,
    string? Region = null,
    MetadataHierarchyContext? Hierarchy = null,
    IReadOnlyDictionary<string, string>? ExternalIds = null,
    int Limit = 20);

public sealed record MetadataFetchRequest(
    MetadataMediaKind MediaKind,
    string ProviderItemId,
    string? Language = null,
    string? Region = null,
    MetadataHierarchyContext? Hierarchy = null);

public sealed record MetadataImageRequest(
    MetadataMediaKind MediaKind,
    string ProviderItemId,
    string? Language = null,
    string? Region = null,
    MetadataHierarchyContext? Hierarchy = null);

public sealed record MetadataCandidate(
    string ProviderKey,
    string ProviderItemId,
    MetadataMediaKind MediaKind,
    string Title,
    string? OriginalTitle = null,
    int? Year = null,
    string? Overview = null,
    Uri? ImageUri = null,
    IReadOnlyDictionary<string, string>? ExternalIds = null,
    MetadataHierarchyContext? Hierarchy = null,
    double ProviderScore = 0);

public sealed record MetadataProviderResult<T>(
    T? Value,
    bool IsFromCache = false,
    bool IsStale = false,
    string? Warning = null)
{
    public bool HasValue => Value is not null;
}

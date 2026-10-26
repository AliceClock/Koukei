using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Koukei.Metadata.Models;
using Koukei.Metadata.Providers;

namespace Koukei.Metadata.Local;

public sealed record NfoReaderOptions(long MaximumFileBytes = 4 * 1024 * 1024, long MaximumXmlCharacters = 8 * 1024 * 1024);

public sealed class NfoMetadataProvider : ILocalMetadataProvider
{
    public const string ProviderKey = "nfo";

    private static readonly IReadOnlySet<MetadataMediaKind> MediaKinds = Enum
        .GetValues<MetadataMediaKind>()
        .Where(kind => kind != MetadataMediaKind.Unknown)
        .ToHashSet();

    private readonly NfoReaderOptions _options;

    public NfoMetadataProvider(NfoReaderOptions? options = null)
    {
        _options = options ?? new NfoReaderOptions();
        if (_options.MaximumFileBytes <= 0 || _options.MaximumXmlCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(options));
        }
    }

    public string Key => ProviderKey;

    public string DisplayName => "Local NFO";

    public MetadataProviderCapabilities Capabilities => MetadataProviderCapabilities.LocalMetadata;

    public IReadOnlySet<MetadataMediaKind> SupportedMediaKinds => MediaKinds;

    public async ValueTask<MetadataProviderResult<MetadataDocument>> ReadAsync(
        MetadataLookup lookup,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (string.IsNullOrWhiteSpace(lookup.Path))
        {
            return new MetadataProviderResult<MetadataDocument>(null);
        }

        var nfoPath = NfoPathResolver.FindExisting(lookup.Path, lookup.MediaKind);
        if (nfoPath is null)
        {
            return new MetadataProviderResult<MetadataDocument>(null);
        }

        var root = await ReadRootAsync(nfoPath, cancellationToken).ConfigureAwait(false);
        var document = Parse(root, lookup.MediaKind, nfoPath, out var warning);
        return new MetadataProviderResult<MetadataDocument>(document, Warning: warning);
    }

    public async Task<XElement> ReadRootAsync(string nfoPath, CancellationToken cancellationToken = default)
    {
        var file = new FileInfo(nfoPath);
        if (file.Length > _options.MaximumFileBytes)
        {
            throw new InvalidDataException($"NFO file exceeds the {_options.MaximumFileBytes}-byte limit.");
        }

        var settings = new XmlReaderSettings
        {
            Async = true,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = _options.MaximumXmlCharacters,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true
        };

        await using var stream = new FileStream(
            nfoPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            16 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var reader = XmlReader.Create(stream, settings);
        var xml = await XDocument.LoadAsync(reader, LoadOptions.None, cancellationToken).ConfigureAwait(false);
        return xml.Root ?? throw new InvalidDataException("NFO document has no root element.");
    }

    internal static MetadataDocument Parse(XElement root, MetadataMediaKind mediaKind, string nfoPath) => Parse(root, mediaKind, nfoPath, out _);

    private static MetadataDocument Parse(XElement root, MetadataMediaKind mediaKind, string nfoPath, out string? warning)
    {
        var fields = new Dictionary<MetadataField, MetadataValue>();
        AddText(root, fields, MetadataField.Name, "title");
        AddText(root, fields, MetadataField.OriginalTitle, "originaltitle");
        AddText(root, fields, MetadataField.SortName, "sorttitle");
        AddText(root, fields, MetadataField.Overview, "plot", "overview");
        AddText(root, fields, MetadataField.Artist, "artist", "albumartist");
        AddText(root, fields, MetadataField.Album, "album");
        AddText(root, fields, MetadataField.Tagline, "tagline");
        AddText(root, fields, MetadataField.OfficialRating, "mpaa", "officialrating");
        AddText(root, fields, MetadataField.Status, "status");
        AddInteger(root, fields, MetadataField.ProductionYear, "year");
        AddInteger(root, fields, MetadataField.IndexNumber, "episode", "track");
        AddInteger(root, fields, MetadataField.ParentIndexNumber, "season", "disc");
        if (mediaKind == MetadataMediaKind.TvEpisode)
        {
            AddText(root, fields, MetadataField.EpisodeNumberText, "episodenumbertext");
            AddText(root, fields, MetadataField.EpisodeType, "episodetype");
            AddEpisodeInteger(root, fields, MetadataField.AirsBeforeSeasonNumber, "airsbefore_season");
            AddEpisodeInteger(root, fields, MetadataField.AirsBeforeEpisodeNumber, "airsbefore_episode");
            AddEpisodeInteger(root, fields, MetadataField.AirsAfterSeasonNumber, "airsafter_season");
            AddEpisodeInteger(root, fields, MetadataField.AirsAfterEpisodeNumber, "airsafter_episode");
            if (fields.TryGetValue(MetadataField.EpisodeType, out var episodeType) && episodeType.Value is string type)
                fields[MetadataField.EpisodeType] = MetadataValue.Provided(type.ToLowerInvariant());
            var label = FindFirst(root, "episode")?.Value.Trim();
            if (!fields.ContainsKey(MetadataField.EpisodeNumberText) && !string.IsNullOrEmpty(label) &&
                !int.TryParse(label, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                fields[MetadataField.EpisodeNumberText] = MetadataValue.Provided(label);
        }
        AddDate(root, fields, MetadataField.PremiereDate, "premiered");
        AddDate(root, fields, MetadataField.ReleaseDate, "releasedate");
        AddDouble(root, fields, MetadataField.CommunityRating, "rating");
        AddRuntime(root, fields);
        AddTextList(root, fields, MetadataField.Genres, "genre");
        var studios = root.Elements("studio").Select(x => x.Value.Trim()).Where(x => x.Length > 0)
            .Select(x => new MetadataStudio(x, NewDraftId: Guid.NewGuid())).ToArray();
        if (studios.Length > 0) fields[MetadataField.Studios] = MetadataValue.Provided(studios);
        AddTextList(root, fields, MetadataField.Tags, "tag");
        AddTextList(root, fields, MetadataField.ProductionCountries, "country");

        var extended = NfoCredits.Read(root, out warning);
        if (warning is null)
        {
            var people = ParsePeople(root, mediaKind);
            if (extended.IsProvided) fields[MetadataField.People] = extended;
            else if (people.Count > 0) fields[MetadataField.People] = MetadataValue.Provided(people);
        }
        if (extended.IsProvided || warning is not null) fields.Remove(MetadataField.Artist);

        AddNfoImages(root, nfoPath, fields);

        var ids = ParseExternalIds(root);
        var source = new MetadataSource(
            MetadataSourceKind.LocalNfo,
            ProviderKey,
            RetrievedAt: File.GetLastWriteTimeUtc(nfoPath));
        return new MetadataDocument(mediaKind, source, fields, ids);
    }

    private static void AddNfoImages(
        XElement root,
        string nfoPath,
        IDictionary<MetadataField, MetadataValue> fields)
    {
        var images = new List<MetadataImageCandidate>();
        foreach (var thumb in root.Elements().Where(element => NameEquals(element, "thumb")))
        {
            AddNfoImage(images, thumb.Value, ParseImageType(
                thumb.Attributes().FirstOrDefault(attribute =>
                    attribute.Name.LocalName.Equals("aspect", StringComparison.OrdinalIgnoreCase))?.Value), nfoPath);
        }

        foreach (var fanart in root.Elements().Where(element => NameEquals(element, "fanart")))
        {
            if (!fanart.HasElements)
            {
                AddNfoImage(images, fanart.Value, MetadataImageType.Backdrop, nfoPath);
                continue;
            }

            foreach (var thumb in fanart.Elements().Where(element => NameEquals(element, "thumb")))
            {
                AddNfoImage(images, thumb.Value, MetadataImageType.Backdrop, nfoPath);
            }
        }

        foreach (var art in root.Elements().Where(element => NameEquals(element, "art")))
        {
            foreach (var image in art.Elements())
            {
                AddNfoImage(images, image.Value, ParseImageType(image.Name.LocalName), nfoPath);
            }
        }

        AddSingle(MetadataImageType.Primary, MetadataField.PrimaryImage);
        AddMultiple(MetadataImageType.Backdrop, MetadataField.BackdropImages);
        AddSingle(MetadataImageType.Thumb, MetadataField.ThumbImage);
        AddSingle(MetadataImageType.Logo, MetadataField.LogoImage);
        AddSingle(MetadataImageType.Banner, MetadataField.BannerImage);
        return;

        void AddSingle(MetadataImageType type, MetadataField field)
        {
            var image = images.FirstOrDefault(candidate => candidate.Type == type);
            if (image is not null)
            {
                fields[field] = MetadataValue.Provided(image);
            }
        }

        void AddMultiple(MetadataImageType type, MetadataField field)
        {
            var matching = images.Where(candidate => candidate.Type == type).ToArray();
            if (matching.Length > 0)
            {
                fields[field] = MetadataValue.Provided(matching);
            }
        }
    }

    private static void AddNfoImage(
        ICollection<MetadataImageCandidate> images,
        string? rawValue,
        MetadataImageType type,
        string nfoPath)
    {
        if (!TryResolveNfoImage(rawValue, nfoPath, out var uri, out var isLocal))
        {
            return;
        }

        if (images.Any(image => image.Type == type && image.Uri == uri))
        {
            return;
        }

        images.Add(new MetadataImageCandidate(
            type,
            uri,
            ProviderKey,
            IsLocal: isLocal));
    }

    private static bool TryResolveNfoImage(
        string? rawValue,
        string nfoPath,
        out Uri uri,
        out bool isLocal)
    {
        uri = null!;
        isLocal = false;
        var value = rawValue?.Trim();
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute) &&
            absolute.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            uri = absolute;
            return true;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(nfoPath));
        if (directory is null)
        {
            return false;
        }

        string candidatePath;
        try
        {
            candidatePath = Path.GetFullPath(Path.IsPathFullyQualified(value)
                ? value
                : Path.Combine(directory, value));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }

        var relative = Path.GetRelativePath(directory, candidatePath);
        if (relative.Equals("..", StringComparison.Ordinal) ||
            relative.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            Path.IsPathFullyQualified(relative) ||
            !File.Exists(candidatePath))
        {
            return false;
        }

        uri = new Uri(candidatePath);
        isLocal = true;
        return true;
    }

    private static MetadataImageType ParseImageType(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "fanart" or "backdrop" or "background" => MetadataImageType.Backdrop,
        "thumb" or "landscape" => MetadataImageType.Thumb,
        "logo" or "clearlogo" => MetadataImageType.Logo,
        "banner" => MetadataImageType.Banner,
        _ => MetadataImageType.Primary
    };

    private static void AddText(
        XElement root,
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        params string[] elementNames)
    {
        var element = FindFirst(root, elementNames);
        if (element is not null)
        {
            fields[field] = MetadataValue.Provided(element.Value.Trim());
        }
    }

    private static void AddInteger(
        XElement root,
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        params string[] elementNames)
    {
        var element = FindFirst(root, elementNames);
        if (element is not null && int.TryParse(element.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            fields[field] = MetadataValue.Provided(value);
        }
    }

    private static void AddEpisodeInteger(XElement root, IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field, string elementName)
    {
        var element = FindFirst(root, elementName);
        if (element is null) return;
        if (string.IsNullOrWhiteSpace(element.Value)) fields[field] = MetadataValue.Empty();
        else if (int.TryParse(element.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            fields[field] = MetadataValue.Provided(value);
    }

    private static void AddDouble(
        XElement root,
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        params string[] elementNames)
    {
        var element = FindFirst(root, elementNames);
        if (element is not null && double.TryParse(element.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
        {
            fields[field] = MetadataValue.Provided(value);
        }
    }

    private static void AddDate(
        XElement root,
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        params string[] elementNames)
    {
        var element = FindFirst(root, elementNames);
        if (element is not null && DateOnly.TryParse(element.Value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
        {
            fields[field] = MetadataValue.Provided(value);
        }
    }

    private static void AddRuntime(XElement root, IDictionary<MetadataField, MetadataValue> fields)
    {
        var element = FindFirst(root, "runtime");
        if (element is not null && double.TryParse(element.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes))
        {
            fields[MetadataField.Runtime] = MetadataValue.Provided(TimeSpan.FromMinutes(minutes));
        }
    }

    private static void AddTextList(
        XElement root,
        IDictionary<MetadataField, MetadataValue> fields,
        MetadataField field,
        string elementName)
    {
        var elements = root.Elements().Where(element => NameEquals(element, elementName)).ToArray();
        if (elements.Length > 0)
        {
            fields[field] = MetadataValue.Provided(elements.Select(element => element.Value.Trim()).ToArray());
        }
    }

    private static IReadOnlyList<MetadataPerson> ParsePeople(XElement root, MetadataMediaKind mediaKind)
    {
        var people = new List<MetadataPerson>();
        foreach (var actor in root.Elements().Where(element => NameEquals(element, "actor")))
        {
            var name = ChildValue(actor, "name");
            if (!string.IsNullOrWhiteSpace(name))
            {
                people.Add(new MetadataPerson(
                    name,
                    MetadataPersonKind.Actor,
                    ChildValue(actor, "role"),
                    ParseInteger(ChildValue(actor, "order"))));
            }
        }

        AddSimplePeople(root, people, "director", MetadataPersonKind.Director);
        AddSimplePeople(root, people, "writer", MetadataPersonKind.Writer);
        AddSimplePeople(root, people, "credits", MetadataPersonKind.Writer);
        AddSimplePeople(root, people, "artist", mediaKind == MetadataMediaKind.MusicAlbum ? MetadataPersonKind.AlbumArtist : MetadataPersonKind.Artist);
        AddSimplePeople(root, people, "albumartist", MetadataPersonKind.AlbumArtist);
        AddSimplePeople(root, people, "author", MetadataPersonKind.Author);
        return people;
    }

    private static void AddSimplePeople(
        XElement root,
        ICollection<MetadataPerson> people,
        string elementName,
        MetadataPersonKind kind)
    {
        foreach (var element in root.Elements().Where(element => NameEquals(element, elementName)))
        {
            if (!string.IsNullOrWhiteSpace(element.Value))
            {
                people.Add(new MetadataPerson(element.Value.Trim(), kind, SortOrder: people.Count));
            }
        }
    }

    private static IReadOnlyDictionary<string, string> ParseExternalIds(XElement root)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in root.Elements().Where(element => NameEquals(element, "uniqueid")))
        {
            var type = element.Attributes().FirstOrDefault(attribute =>
                attribute.Name.LocalName.Equals("type", StringComparison.OrdinalIgnoreCase))?.Value;
            if (!string.IsNullOrWhiteSpace(type) && !string.IsNullOrWhiteSpace(element.Value))
            {
                ids[type.Trim()] = element.Value.Trim();
            }
        }

        AddLegacyId(root, ids, "tmdbid", TmdbMetadataProvider.ProviderKey);
        AddLegacyId(root, ids, "imdbid", "imdb");
        AddLegacyId(root, ids, "tvdbid", "tvdb");
        return ids;
    }

    private static void AddLegacyId(XElement root, IDictionary<string, string> ids, string elementName, string key)
    {
        var value = FindFirst(root, elementName)?.Value;
        if (!string.IsNullOrWhiteSpace(value))
        {
            ids[key] = value.Trim();
        }
    }

    // Kodi/Jellyfin-compatible NFO files may contain aliases such as both <plot> and
    // <overview>. The last matching element is authoritative, matching Jellyfin's
    // documented local-metadata precedence instead of depending on the alias order here.
    private static XElement? FindFirst(XElement root, params string[] names) =>
        root.Elements().LastOrDefault(element => names.Any(name => NameEquals(element, name)));

    private static bool NameEquals(XElement element, string name) =>
        element.Name.Namespace == XNamespace.None && element.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase);

    private static string? ChildValue(XElement element, string name) =>
        element.Elements().FirstOrDefault(child => NameEquals(child, name))?.Value.Trim();

    private static int? ParseInteger(string? value) =>
        int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) ? parsed : null;
}

public static class NfoPathResolver
{
    public static string? FindExisting(string mediaPath, MetadataMediaKind mediaKind) =>
        GetCandidates(mediaPath, mediaKind).FirstOrDefault(File.Exists);

    public static IReadOnlyList<string> GetCandidates(string mediaPath, MetadataMediaKind mediaKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaPath);
        var fullPath = Path.GetFullPath(mediaPath);
        var isDirectory = Directory.Exists(fullPath) || Path.GetExtension(fullPath).Length == 0;
        var directory = isDirectory ? fullPath : Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Media path has no parent directory.", nameof(mediaPath));
        var fileStem = isDirectory ? null : Path.GetFileNameWithoutExtension(fullPath);
        var names = mediaKind switch
        {
            MetadataMediaKind.Movie => new[] { "movie.nfo", FileName(fileStem) },
            MetadataMediaKind.MovieSeries => new[] { "collection.nfo" },
            MetadataMediaKind.TvSeries => new[] { "tvshow.nfo" },
            MetadataMediaKind.TvSeason => new[] { "season.nfo" },
            MetadataMediaKind.MusicAlbum => new[] { "album.nfo" },
            MetadataMediaKind.AudioBookSeries or MetadataMediaKind.BookSeries => new[] { "series.nfo" },
            MetadataMediaKind.Book => new[] { FileName(fileStem), "book.nfo" },
            MetadataMediaKind.Radio => new[] { "podcast.nfo" },
            _ => new[] { FileName(fileStem) }
        };

        return names
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => Path.GetFullPath(Path.Combine(directory, name!)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static string? FileName(string? stem) => string.IsNullOrWhiteSpace(stem) ? null : $"{stem}.nfo";
}


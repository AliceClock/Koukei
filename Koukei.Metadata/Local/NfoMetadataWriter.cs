using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Local;

public sealed record NfoWriteOptions(bool Enabled = false, bool CreateBackup = true);

/// <summary>
/// Optional NFO writer. Writing is disabled unless explicitly enabled. Files are created beside
/// the target and then atomically replaced so a cancelled or failed write cannot leave partial XML.
/// </summary>
public sealed class NfoWriteConflictException(string path)
    : IOException($"The local NFO changed during export: {path}");

public sealed class NfoMetadataWriter
{
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
    // Bounded stripes serialize the same path without retaining every exported media path forever.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();
    public async ValueTask WriteAsync(
        string nfoPath,
        MetadataDocument document,
        NfoWriteOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nfoPath);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            throw new InvalidOperationException("NFO writing is disabled.");
        }

        var targetPath = Path.GetFullPath(nfoPath);
        if (!Path.GetExtension(targetPath).Equals(".nfo", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("NFO target must use the .nfo extension.", nameof(nfoPath));
        }

        var gate = Gates[(uint)PathComparer.GetHashCode(targetPath) % (uint)Gates.Length];
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await WriteCoreAsync(targetPath, document, options, cancellationToken).ConfigureAwait(false); }
        finally { gate.Release(); }
    }

    private static async Task WriteCoreAsync(string targetPath, MetadataDocument document,
        NfoWriteOptions options, CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(targetPath)
            ?? throw new ArgumentException("NFO target has no parent directory.", nameof(targetPath));
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $".{Path.GetFileName(targetPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            XDocument? existing = null;
            byte[]? expectedContent = null;
            if (File.Exists(targetPath))
            {
                // Parse and fingerprint the same open file, without permitting in-place writes.
                await using var input = new FileStream(targetPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
                expectedContent = await SHA256.HashDataAsync(input, cancellationToken).ConfigureAwait(false);
                input.Position = 0;
                var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 8 * 1024 * 1024, Async = true };
                using var reader = XmlReader.Create(input, settings);
                existing = await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancellationToken).ConfigureAwait(false);
            }
            var original = existing is null ? null : new XDocument(existing);
            var xml = BuildDocument(document, existing);
            if (original is not null && SameXmlContent(original, xml)) return;
            await using (var stream = new FileStream(
                             temporaryPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             16 * 1024,
                             FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await xml.SaveAsync(stream, SaveOptions.None, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (expectedContent is null)
            {
                // A newly appeared file must never be overwritten by a create operation.
                File.Move(temporaryPath, targetPath, overwrite: false);
            }
            else
            {
                // Compute the no-op comparison before the final target check, leaving no
                // additional file reads between verification and atomic publication.
                await using (var prepared = new FileStream(temporaryPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                    16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    var proposedContent = await SHA256.HashDataAsync(prepared, cancellationToken).ConfigureAwait(false);
                    if (CryptographicOperations.FixedTimeEquals(expectedContent, proposedContent)) return;
                }
                await RequireUnchangedAsync(targetPath, expectedContent, cancellationToken).ConfigureAwait(false);
                File.Replace(temporaryPath, targetPath, options.CreateBackup ? targetPath + ".bak" : null,
                    ignoreMetadataErrors: true);
            }
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static async Task RequireUnchangedAsync(string path, byte[] expected, CancellationToken token)
    {
        try
        {
            await using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
            var actual = await SHA256.HashDataAsync(current, token).ConfigureAwait(false);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual)) throw new NfoWriteConflictException(path);
        }
        catch (FileNotFoundException) { throw new NfoWriteConflictException(path); }
        catch (DirectoryNotFoundException) { throw new NfoWriteConflictException(path); }
    }

    private static bool SameXmlContent(XDocument original, XDocument proposed)
    {
        // Managed-node replacement can introduce formatting-only whitespace. A no-op
        // must keep the exact original bytes and its backup rather than reformat it.
        static XDocument Normalize(XDocument value)
        {
            var copy = new XDocument(value);
            // Expanded XNames already carry namespace identity; prefix declarations are serialization details.
            copy.Descendants().Attributes().Where(x => x.IsNamespaceDeclaration).Remove();
            foreach (var element in copy.Descendants().Where(x => x.HasElements).ToArray())
            {
                if (element.AncestorsAndSelf().Any(x => (string?)x.Attribute(XNamespace.Xml + "space") == "preserve")) continue;
                element.Nodes().OfType<XText>().Where(x => string.IsNullOrWhiteSpace(x.Value)).Remove();
            }
            return copy;
        }
        return XNode.DeepEquals(Normalize(original), Normalize(proposed));
    }

    private static XDocument BuildDocument(MetadataDocument document, XDocument? existing)
    {
        var root = new XElement(RootName(document.MediaKind));
        Add(root, "title", document[MetadataField.Name]);
        Add(root, "originaltitle", document[MetadataField.OriginalTitle]);
        Add(root, "sorttitle", document[MetadataField.SortName]);
        Add(root, "plot", document[MetadataField.Overview]);
        Add(root, "artist", document[MetadataField.Artist]);
        Add(root, "album", document[MetadataField.Album]);
        Add(root, "tagline", document[MetadataField.Tagline]);
        Add(root, "year", document[MetadataField.ProductionYear]);
        if (document.MediaKind == MetadataMediaKind.TvEpisode)
        {
            Add(root, "season", document[MetadataField.ParentIndexNumber]);
            Add(root, "episode", document[MetadataField.IndexNumber]);
            Add(root, "episodenumbertext", document[MetadataField.EpisodeNumberText]);
            Add(root, "episodetype", document[MetadataField.EpisodeType]);
            Add(root, "airsbefore_season", document[MetadataField.AirsBeforeSeasonNumber]);
            Add(root, "airsbefore_episode", document[MetadataField.AirsBeforeEpisodeNumber]);
            Add(root, "airsafter_season", document[MetadataField.AirsAfterSeasonNumber]);
            Add(root, "airsafter_episode", document[MetadataField.AirsAfterEpisodeNumber]);
        }
        Add(root, "premiered", document[MetadataField.PremiereDate]);
        Add(root, "releasedate", document[MetadataField.ReleaseDate]);
        Add(root, "mpaa", document[MetadataField.OfficialRating]);
        Add(root, "rating", document[MetadataField.CommunityRating]);
        AddRuntime(root, document[MetadataField.Runtime]);
        AddList(root, "genre", document[MetadataField.Genres]);
        if (document[MetadataField.Studios].IsProvided)
            AddList(root, "studio", MetadataValue.Provided((document[MetadataField.Studios].Get<IReadOnlyList<MetadataStudio>>() ?? []).Select(x => x.Name).ToArray()));
        AddList(root, "tag", document[MetadataField.Tags]);
        AddPeople(root, document[MetadataField.People]);

        foreach (var externalId in document.ExternalIds.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            root.Add(new XElement("uniqueid", new XAttribute("type", externalId.Key), externalId.Value));
        }

        if (document[MetadataField.People].IsProvided)
        {
            var people = document[MetadataField.People].Get<IReadOnlyList<MetadataPerson>>() ?? [];
            root.Elements("artist").Remove();
            root.Elements().Where(NfoCredits.IsStandard).Remove();
            AddPeople(root, document[MetadataField.People]);
            root.Add(NfoCredits.Write(root, people));
        }
        if (existing?.Root is not { } previous)
            return new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        // Keep extension attributes/comments on managed nodes as well. For credit rows,
        // only transfer them when the same standard person/role can be matched.
        foreach (var replacement in root.Elements().Where(element => element.Name.Namespace == XNamespace.None))
        {
            var original = previous.Elements(replacement.Name).FirstOrDefault(element =>
                replacement.Name == "uniqueid" ? (string?)element.Attribute("type") == (string?)replacement.Attribute("type") :
                replacement.Name == "actor" ? (string?)element.Element("name") == (string?)replacement.Element("name") &&
                    (string?)element.Element("role") == (string?)replacement.Element("role") :
                NfoCredits.IsStandard(replacement) ? element.Value == replacement.Value : true);
            if (original is null) continue;
            foreach (var attribute in original.Attributes().Where(attribute => replacement.Attribute(attribute.Name) is null))
                replacement.Add(new XAttribute(attribute));
            foreach (var comment in original.Nodes().OfType<XComment>()) replacement.Add(new XComment(comment.Value));
            if (replacement.Name == "actor")
                foreach (var child in original.Elements().Where(element => element.Name.Namespace != XNamespace.None ||
                    element.Name.LocalName is not ("name" or "role" or "order")))
                    replacement.Add(new XElement(child));
        }
        root.Element(NfoCredits.Namespace + "credits")?.SetAttributeValue("projectionHash", NfoCredits.Fingerprint(root));
        // Only replace fields explicitly present in this document.
        var names = root.Elements().Where(x => x.Name != "uniqueid").Select(x => x.Name).ToHashSet();
        var providers = document.ExternalIds.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        previous.Elements("uniqueid").Where(x => providers.Contains((string?)x.Attribute("type") ?? "")).Remove();
        if (document[MetadataField.People].IsProvided)
        {
            previous.Elements().Where(x => NfoCredits.IsStandard(x) || x.Name.NamespaceName.StartsWith("urn:koukei:metadata:", StringComparison.Ordinal) && x.Name.LocalName == "credits").Remove();
        }
        foreach (var pair in new[] { (MetadataField.Genres, "genre"), (MetadataField.Studios, "studio"), (MetadataField.Tags, "tag") })
            if (document[pair.Item1].IsProvided) names.Add(pair.Item2);
        previous.Elements().Where(x => names.Contains(x.Name)).Remove();
        previous.Add(root.Elements());
        return existing;
    }

    private static void Add(XElement root, string name, MetadataValue value)
    {
        if (!value.IsProvided)
        {
            return;
        }

        var text = value.Value switch
        {
            null => string.Empty,
            DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => value.Value.ToString() ?? string.Empty
        };
        root.Add(new XElement(name, text));
    }

    private static void AddRuntime(XElement root, MetadataValue value)
    {
        if (!value.IsProvided)
        {
            return;
        }

        var minutes = value.Value is TimeSpan duration
            ? duration.TotalMinutes.ToString("0.##", CultureInfo.InvariantCulture)
            : value.Value?.ToString() ?? string.Empty;
        root.Add(new XElement("runtime", minutes));
    }

    private static void AddList(XElement root, string name, MetadataValue value)
    {
        if (!value.IsProvided)
        {
            return;
        }

        if (value.Value is IEnumerable<string> items)
        {
            foreach (var item in items)
            {
                root.Add(new XElement(name, item));
            }
        }
        else if (value.Value is null)
        {
            root.Add(new XElement(name));
        }
    }

    private static void AddPeople(XElement root, MetadataValue value)
    {
        if (!value.IsProvided || value.Value is not IEnumerable<MetadataPerson> people)
        {
            return;
        }

        foreach (var person in people)
        {
            var displayName = string.IsNullOrWhiteSpace(person.CreditedAs) ? person.Name : person.CreditedAs;
            switch (person.Kind)
            {
                case MetadataPersonKind.Actor:
                case MetadataPersonKind.GuestStar:
                    root.Add(new XElement("actor",
                        new XElement("name", displayName),
                        person.Role is null ? null : new XElement("role", person.Role),
                        person.SortOrder is null ? null : new XElement("order", person.SortOrder.Value)));
                    break;
                case MetadataPersonKind.Director:
                    root.Add(new XElement("director", displayName));
                    break;
                case MetadataPersonKind.Writer:
                    root.Add(new XElement("writer", displayName));
                    break;
                case MetadataPersonKind.Artist:
                    root.Add(new XElement("artist", displayName));
                    break;
                case MetadataPersonKind.AlbumArtist:
                    root.Add(new XElement("albumartist", displayName));
                    break;
                case MetadataPersonKind.Author:
                    root.Add(new XElement("author", displayName));
                    break;
            }
        }
    }

    private static string RootName(MetadataMediaKind kind) => kind switch
    {
        MetadataMediaKind.Movie => "movie",
        MetadataMediaKind.TvSeries => "tvshow",
        MetadataMediaKind.TvSeason => "season",
        MetadataMediaKind.TvEpisode => "episodedetails",
        MetadataMediaKind.MusicAlbum => "album",
        MetadataMediaKind.MusicTrack => "song",
        MetadataMediaKind.AudioBook or MetadataMediaKind.Book => "book",
        MetadataMediaKind.BookSeries => "bookseries",
        _ => "media"
    };
}


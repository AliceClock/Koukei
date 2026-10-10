using System.Xml;
using System.Xml.Linq;
using Koukei.Metadata.Local;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class NfoCreditsTests
{
    private static MetadataDocument Document(MetadataValue people) => new(MetadataMediaKind.Book,
        new(MetadataSourceKind.User, "user"), new Dictionary<MetadataField, MetadataValue> { [MetadataField.People] = people });
    private static ValueTask<MetadataProviderResult<MetadataDocument>> Read(string directory) => new NfoMetadataProvider().ReadAsync(
        new(Guid.NewGuid(), MetadataMediaKind.Book, "Book", Path: Path.Combine(directory, "book.epub")));

    [Fact]
    public async Task All_roles_names_ids_and_order_round_trip_without_duplicate_standard_entries()
    {
        using var directory = new TemporaryDirectory("nfo-credits"); var path = Path.Combine(directory.Path, "book.nfo");
        var person = Guid.NewGuid(); var origin = Guid.NewGuid();
        var credits = Enum.GetValues<MetadataPersonKind>().Select((role, i) => new MetadataPerson("Identity", role,
            "Job " + i, i, new Dictionary<string, string> { ["tmdb"] = "42" }, person, "Pen name", origin)).ToArray();
        await new NfoMetadataWriter().WriteAsync(path, Document(MetadataValue.Provided(credits)), new(true));
        var read = await Read(directory.Path); Assert.Null(read.Warning);
        var actual = read.Value![MetadataField.People].Get<IReadOnlyList<MetadataPerson>>()!;
        Assert.Equal(credits.Length, actual.Count);
        for (var i = 0; i < credits.Length; i++)
        {
            Assert.Equal(credits[i].Kind, actual[i].Kind); Assert.Equal(credits[i].SortOrder, actual[i].SortOrder);
            Assert.Equal("Identity", actual[i].Name); Assert.Equal("Pen name", actual[i].CreditedAs);
            Assert.Equal(person, actual[i].LocalPersonId); Assert.Equal(origin, actual[i].LocalDatabaseId);
            Assert.Equal("42", actual[i].ProviderIds!["tmdb"]); Assert.Equal("Job " + i, actual[i].Role);
        }
        Assert.All(XDocument.Load(path).Root!.Elements("author"), x => Assert.Equal("Pen name", x.Value));
    }

    [Fact]
    public async Task Updates_preserve_unknown_xml_and_missing_people_while_empty_is_an_explicit_clear()
    {
        using var directory = new TemporaryDirectory("nfo-preserve"); var path = Path.Combine(directory.Path, "book.nfo");
        await File.WriteAllTextAsync(path, "<book custom='yes' xmlns:x='urn:external'><!--keep--><x:note a='1'>extra</x:note><title extra='keep'><!--title note-->Old title</title><author>Old</author><uniqueid type='external'>old-id</uniqueid></book>");
        var writer = new NfoMetadataWriter();
        await writer.WriteAsync(path, new(MetadataMediaKind.Book, new(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue> { [MetadataField.Name] = MetadataValue.Provided("New title") }), new(true));
        var xml = XDocument.Load(path); Assert.Equal("Old", xml.Root!.Element("author")!.Value);
        Assert.Equal("yes", (string?)xml.Root.Attribute("custom")); Assert.Single(xml.Root.Nodes().OfType<XComment>());
        Assert.Equal("keep", (string?)xml.Root.Element("title")!.Attribute("extra"));
        Assert.Single(xml.Root.Element("title")!.Nodes().OfType<XComment>());
        Assert.Equal("extra", xml.Root.Element(XName.Get("note", "urn:external"))!.Value);
        Assert.Equal("old-id", xml.Root.Element("uniqueid")!.Value); Assert.True(File.Exists(path + ".bak"));
        await writer.WriteAsync(path, Document(MetadataValue.Provided(Array.Empty<MetadataPerson>())), new(true));
        var read = await Read(directory.Path); Assert.Null(read.Warning);
        Assert.True(read.Value![MetadataField.People].IsProvided); Assert.True(read.Value[MetadataField.People].IsEmpty);
        Assert.Empty(XDocument.Load(path).Root!.Elements("author"));
        await File.WriteAllTextAsync(path, "<book><title>No statement</title></book>");
        Assert.False((await Read(directory.Path)).Value![MetadataField.People].IsProvided);
    }

    [Fact]
    public async Task External_edits_and_unsupported_extensions_warn_without_applying_partial_people()
    {
        using var directory = new TemporaryDirectory("nfo-conflict"); var path = Path.Combine(directory.Path, "book.nfo");
        await new NfoMetadataWriter().WriteAsync(path, Document(MetadataValue.Provided(new[] { new MetadataPerson("Author", MetadataPersonKind.Author) })), new(true));
        var xml = XDocument.Load(path); xml.Root!.Element("author")!.Value = "External edit"; xml.Save(path);
        var conflict = await Read(directory.Path); Assert.Equal("CreditAssociation_NfoConflict", conflict.Warning);
        Assert.False(conflict.Value![MetadataField.People].IsProvided); Assert.False(conflict.Value[MetadataField.Artist].IsProvided);
        xml.Root.Elements().Single(x => x.Name.LocalName == "credits").SetAttributeValue("version", "99"); xml.Save(path);
        Assert.Equal("CreditAssociation_NfoInvalid", (await Read(directory.Path)).Warning);
    }

    [Fact]
    public async Task Malformed_existing_xml_is_not_overwritten()
    {
        using var directory = new TemporaryDirectory("nfo-invalid"); var path = Path.Combine(directory.Path, "book.nfo");
        const string broken = "<book><author>unfinished"; await File.WriteAllTextAsync(path, broken);
        await Assert.ThrowsAsync<XmlException>(async () => await new NfoMetadataWriter().WriteAsync(path,
            Document(MetadataValue.Provided(Array.Empty<MetadataPerson>())), new(true)));
        Assert.Equal(broken, await File.ReadAllTextAsync(path));
    }
}

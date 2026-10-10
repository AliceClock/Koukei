using System.Xml.Linq;
using Koukei.Metadata.Local;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class NfoWriteConcurrencyTests
{
    [Theory]
    [InlineData("replaced", false)] [InlineData("replaced", true)]
    [InlineData("deleted", false)] [InlineData("deleted", true)]
    [InlineData("appeared", false)] [InlineData("appeared", true)]
    public async Task Observed_external_changes_are_not_overwritten_or_backed_up(string change, bool backup)
    {
        using var directory = new TemporaryDirectory("nfo-external-change");
        var target = Path.Combine(directory.Path, "movie.nfo");
        if (change != "appeared") await File.WriteAllTextAsync(target, "<movie><title>Original</title></movie>");
        await File.WriteAllTextAsync(target + ".bak", "Prior backup");
        const string external = "<movie><title>External change</title><custom/></movie>";
        var value = new MutatingValue(() =>
        {
            if (change == "deleted") File.Delete(target);
            else
            {
                var replacement = Path.Combine(directory.Path, "external.xml");
                File.WriteAllText(replacement, external);
                File.Move(replacement, target, overwrite: true);
            }
        });
        var document = new MetadataDocument(MetadataMediaKind.Movie, new(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue> { [MetadataField.Name] = MetadataValue.Provided(value) });
        await Assert.ThrowsAnyAsync<IOException>(() => new NfoMetadataWriter().WriteAsync(target, document,
            new(Enabled: true, CreateBackup: backup)).AsTask());
        if (change == "deleted") Assert.False(File.Exists(target));
        else Assert.Equal(external, await File.ReadAllTextAsync(target));
        Assert.Equal("Prior backup", await File.ReadAllTextAsync(target + ".bak"));
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    [Fact]
    public async Task Concurrent_partial_exports_preserve_each_others_fields_and_unknown_xml()
    {
        using var directory = new TemporaryDirectory("nfo-parallel");
        var target = Path.Combine(directory.Path, "movie.nfo");
        await File.WriteAllTextAsync(target, "<movie><!-- retain --><title>Old</title><plot>Old plot</plot><custom/></movie>");
        MetadataDocument Document(MetadataField field, string text) => new(MetadataMediaKind.Movie,
            new(MetadataSourceKind.User, "user"), new Dictionary<MetadataField, MetadataValue> { [field] = MetadataValue.Provided(text) });
        var first = new NfoMetadataWriter(); var second = new NfoMetadataWriter();
        await Task.WhenAll(first.WriteAsync(target, Document(MetadataField.Name, "New title"), new(true)).AsTask(),
            second.WriteAsync(target, Document(MetadataField.Overview, "New plot"), new(true)).AsTask());
        var result = XDocument.Load(target);
        Assert.Equal("New title", result.Root!.Element("title")!.Value);
        Assert.Equal("New plot", result.Root!.Element("plot")!.Value);
        Assert.NotNull(result.Root!.Element("custom")); Assert.Single(result.DescendantNodes().OfType<XComment>());
        Assert.Empty(Directory.EnumerateFiles(directory.Path, "*.tmp"));
    }

    private sealed class MutatingValue(Action mutate)
    {
        public override string ToString() { mutate(); return "New title"; }
    }
}

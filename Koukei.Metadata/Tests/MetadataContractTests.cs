using Koukei.Metadata.Models;

namespace Koukei.Metadata.Tests;

public sealed class MetadataContractTests
{
    [Fact]
    public void MetadataValue_DistinguishesMissingFromExplicitEmpty()
    {
        Assert.False(MetadataValue.NotProvided.IsProvided);
        Assert.False(MetadataValue.NotProvided.IsEmpty);

        var emptyText = MetadataValue.Provided("   ");
        var emptyCollection = MetadataValue.Provided(Array.Empty<string>());

        Assert.True(emptyText.IsProvided);
        Assert.True(emptyText.IsEmpty);
        Assert.True(emptyCollection.IsEmpty);
        Assert.NotEqual(MetadataValue.NotProvided, emptyText);
    }

    [Fact]
    public void MetadataValue_FreezesCollectionsAtCreation()
    {
        var genres = new[] { "Drama", "Mystery" };
        var value = MetadataValue.Provided(genres);

        genres[0] = "Changed";

        Assert.Equal(["Drama", "Mystery"], value.Get<IReadOnlyCollection<string>>());
    }

    [Fact]
    public void MetadataDocument_WithMethods_ReturnNewDocumentsWithoutMutatingOriginal()
    {
        var original = new MetadataDocument(
            MetadataMediaKind.Movie,
            new MetadataSource(MetadataSourceKind.User, "user"),
            new Dictionary<MetadataField, MetadataValue>
            {
                [MetadataField.Name] = MetadataValue.Provided("Original")
            },
            new Dictionary<string, string> { ["tmdb"] = "1" });

        var changed = original
            .WithField(MetadataField.Name, "Changed")
            .WithExternalId("TMDB", "2");

        Assert.Equal("Original", original[MetadataField.Name].Get<string>());
        Assert.Equal("1", original.ExternalIds["TMDB"]);
        Assert.Equal("Changed", changed[MetadataField.Name].Get<string>());
        Assert.Equal("2", changed.ExternalIds["tmdb"]);
    }
}

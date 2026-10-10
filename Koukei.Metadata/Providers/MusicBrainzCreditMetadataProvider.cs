namespace Koukei.Metadata.Providers;

public sealed partial class MusicBrainzMetadataProvider
{
    public async Task<IReadOnlyList<CreditProviderCandidate>> SearchCreditsAsync(bool person, string query, string language, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var resource = person ? "artist" : "label";
        var response = await GetAsync(resource, $"credit:search:{resource}:{query}",
            Query(("query", $"{resource}:\"{EscapeLucene(query)}\""), ("fmt", "json"), ("limit", "20")), token).ConfigureAwait(false);
        using (response.Document)
            return response.Document.RootElement.Array(resource == "artist" ? "artists" : "labels")
                .Where(x => Guid.TryParse(x.String("id"), out _)).Take(20)
                .Select(x => new CreditProviderCandidate(Key, resource, x.String("id")!, x.String("name") ?? "",
                    string.Join(" · ", new[] { x.String("type"), x.String("country"), x.String("disambiguation") }.Where(x => !string.IsNullOrWhiteSpace(x))),
                    $"https://musicbrainz.org/{resource}/{x.String("id")}")).ToArray();
    }

    public async Task<CreditProviderDocument> FetchCreditAsync(bool person, string externalId, string language, CancellationToken token = default)
    {
        if (!Guid.TryParse(externalId, out var id)) throw new ArgumentException("Invalid MusicBrainz identity.");
        var resource = person ? "artist" : "label";
        var response = await GetAsync($"{resource}/{id:D}", $"credit:fetch:{resource}:{id:D}",
            Query(("fmt", "json"), ("inc", "url-rels")), token).ConfigureAwait(false);
        using (response.Document)
        {
            var root = response.Document.RootElement;
            if (!Guid.TryParse(root.String("id"), out var returned) || returned != id)
                throw new MetadataProviderException(Key, "The returned identity does not match the request.");
            var identity = new CreditProviderCandidate(Key, resource, id.ToString("D"), root.String("name") ?? "", null,
                $"https://musicbrainz.org/{resource}/{id:D}");
            var links = new List<CreditProviderLink> { new("MusicBrainz", identity.CanonicalUrl) };
            foreach (var relation in root.Array("relations"))
                if (Uri.TryCreate(relation.Object("url")?.String("resource"), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                    links.Add(new(uri.Host, uri.AbsoluteUri));
            // Annotations/disambiguation are cataloguing notes, not biographies. Links are never scraped.
            return new(identity, null, links.DistinctBy(x => x.Url).ToArray(), null, null);
        }
    }
}

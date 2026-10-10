using System.Globalization;
using Koukei.Metadata.Models;

namespace Koukei.Metadata.Providers;

public sealed partial class TmdbMetadataProvider
{
    public async Task<IReadOnlyList<CreditProviderCandidate>> SearchCreditsAsync(bool person, string query, string language, CancellationToken token = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        var resource = person ? "person" : "company";
        var credential = await RequireTokenAsync(token).ConfigureAwait(false);
        var response = await GetAsync($"search/{resource}", $"credit:search:{resource}:{query}:{language}", credential,
            Query(("query", query), ("language", language), ("include_adult", "false")), token).ConfigureAwait(false);
        using (response.Document)
            return response.Document.RootElement.Array("results").Where(x => x.Integer("id") > 0).Take(20)
                .Select(x => new CreditProviderCandidate(Key, resource, x.Integer("id")!.Value.ToString(CultureInfo.InvariantCulture),
                    x.String("name") ?? "", x.String(person ? "known_for_department" : "origin_country"),
                    $"https://www.themoviedb.org/{resource}/{x.Integer("id")}")).ToArray();
    }

    public async Task<CreditProviderDocument> FetchCreditAsync(bool person, string externalId, string language, CancellationToken token = default)
    {
        if (!int.TryParse(externalId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0)
            throw new ArgumentException("Invalid TMDB identity.", nameof(externalId));
        var resource = person ? "person" : "company";
        var credential = await RequireTokenAsync(token).ConfigureAwait(false);
        var response = await GetAsync($"{resource}/{id}", $"credit:fetch:{resource}:{id}:{language}", credential,
            Query(("language", language)), token).ConfigureAwait(false);
        using (response.Document)
        {
            var root = response.Document.RootElement;
            if (root.Integer("id") != id) throw new MetadataProviderException(Key, "The returned identity does not match the request.");
            var identity = new CreditProviderCandidate(Key, resource, externalId, root.String("name") ?? "", null,
                $"https://www.themoviedb.org/{resource}/{id}");
            var links = new List<CreditProviderLink> { new("TMDB", identity.CanonicalUrl) };
            if (Uri.TryCreate(root.String("homepage"), UriKind.Absolute, out var homepage) && homepage.Scheme is "https" or "http")
                links.Add(new(homepage.Host, homepage.AbsoluteUri));
            var image = ImageUri(root.String(person ? "profile_path" : "logo_path"));
            // These endpoints do not supply a personal backdrop. Never borrow work artwork.
            return new(identity, root.String(person ? "biography" : "description"), links,
                image is null ? null : new MetadataImageCandidate(person ? MetadataImageType.Primary : MetadataImageType.Logo, image, Key), null);
        }
    }
}

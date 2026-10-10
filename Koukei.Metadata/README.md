# Koukei.Metadata

`Koukei.Metadata` is a UI- and persistence-independent metadata scraping core. It deliberately
does not update `MediaItem` directly: callers obtain candidates, fetch a neutral document, build a
field-level merge plan, show that plan to the user when required, and persist approved changes in
their own transaction.

## Public surface

- `MetadataDocument` and `MetadataValue` preserve the difference between a field a provider did
  not return and an explicit empty value.
- `MetadataCandidateScorer` normalizes titles, detects exact provider IDs, scores hierarchy/year,
  and marks close candidates as ambiguous.
- `MetadataMergePlanner` implements `FillMissing`, `UpdateIdentified`, and
  `ReplaceWithConfirmation`; field locks, source priority, identity checks, and explicit clears are
  represented in the returned diff.
- `ILocalMetadataProvider`, `IMetadataSearchProvider`, `IMetadataFetchProvider`, and
  `IMetadataImageProvider` keep provider capabilities separate.
- Built-in HTTP providers cover TMDb, MusicBrainz, Cover Art Archive, and Google Books. Credentials
  are resolved through `IMetadataCredentialProvider` at request time and are never embedded in
  cache keys.
- `ProviderJsonClient` enforces HTTPS, bounded JSON responses, conditional caching, cancellable
  provider rate limits, and stale-cache fallback for transient failures.
- `NfoMetadataProvider`, `NfoMetadataWriter`, and `LocalImageDiscovery` provide safe local-first
  behavior. NFO writing is disabled by default and uses same-directory replacement.

## Typical integration

```csharp
var search = await provider.SearchAsync(request, cancellationToken);
var ranked = scorer.Rank(request, search.Value ?? []);

// Automatic application should normally require ExactIdentifier. Text matches go through Identify.
var selected = ranked[0].Candidate;
var fetched = await provider.FetchAsync(
    new MetadataFetchRequest(selected.MediaKind, selected.ProviderItemId),
    cancellationToken);

var plan = mergePlanner.Plan(
    currentDocument,
    [localNfo, embeddedTags, fetched.Value!],
    new MetadataMergeOptions(
        MetadataApplyMode.UpdateIdentified,
        LockedFields: lockedFields),
    currentProvenance);
```

The Bus/Data adapter should map `MetadataMediaKind` to Koukei's category/entity types, perform an
optimistic-concurrency check after preview, and apply `MetadataMergePlan` plus provenance in one
database transaction. Ordinary metadata application must not modify paths, media streams, playback
state, playlists, library ownership, or collection relationships.

MusicBrainz clients should use a dedicated `ProviderJsonClient` configured with
`FixedIntervalProviderRateLimiter(TimeSpan.FromSeconds(1))` and an identifying User-Agent. A durable
`IMetadataHttpCache` implementation should preserve ETag/Last-Modified values; request keys passed
to the cache are already SHA-256 hashed.

## Verification

```powershell
dotnet build Koukei.Metadata\Koukei.Metadata.csproj
dotnet test Koukei.Metadata\Tests\Koukei.Metadata.Tests.csproj
```

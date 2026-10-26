using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.Application.Models;
using Koukei.Data.Dtos;
using Koukei.Data.Entities;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Local;
using Koukei.Metadata.Matching;
using Koukei.Metadata.Merging;
using Koukei.Metadata.Providers;
using Core = Koukei.Metadata.Models;
using DataEnums = Koukei.Data.Enums;

namespace Koukei.Application.Services;

/// <summary>
/// Application boundary for metadata discovery and editing. A preview is never
/// trusted as a mutation: apply re-loads the item, re-fetches provider data and
/// validates both the item revision and a deterministic document fingerprint.
/// </summary>
internal sealed class MetadataScraperBus : IMetadataScraperBus
{
    private static readonly IReadOnlySet<MetadataField> UnsupportedEditorFields =
        new HashSet<MetadataField> { MetadataField.People, MetadataField.Ratings, MetadataField.Images };

    private readonly MetadataStore _store;
    private readonly MetadataProviderRegistry _registry;
    private readonly MetadataCandidateScorer _scorer;
    private readonly MetadataMergePlanner _mergePlanner;
    private readonly IMetadataCredentialProvider _credentials;
    private readonly LocalImageDiscovery _localImages;
    private readonly IMetadataImageStore _imageStore;
    private readonly LocalMetadataExportBus _exports;
    private readonly MediaContentChangeNotifier _changes;

    public MetadataScraperBus(
        MetadataStore store,
        MetadataProviderRegistry registry,
        MetadataCandidateScorer scorer,
        MetadataMergePlanner mergePlanner,
        IMetadataCredentialProvider credentials,
        LocalImageDiscovery localImages,
        IMetadataImageStore imageStore,
        LocalMetadataExportBus exports, MediaContentChangeNotifier changes)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _scorer = scorer ?? throw new ArgumentNullException(nameof(scorer));
        _mergePlanner = mergePlanner ?? throw new ArgumentNullException(nameof(mergePlanner));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _localImages = localImages ?? throw new ArgumentNullException(nameof(localImages));
        _imageStore = imageStore ?? throw new ArgumentNullException(nameof(imageStore));
        _exports = exports ?? throw new ArgumentNullException(nameof(exports));
        _changes = changes ?? throw new ArgumentNullException(nameof(changes));
    }

    public async Task<IReadOnlyList<MetadataProviderInfo>> GetProvidersAsync(
        Guid? itemId = null,
        CancellationToken cancellationToken = default)
    {
        Core.MetadataMediaKind? kind = null;
        EffectiveOptions? options = null;
        if (itemId is { } id)
        {
            var itemKind = await _store.GetItemKindAsync(id, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Media item '{id}' does not exist.");
            kind = RequireSupportedKind(itemKind);
            options = await GetEffectiveOptionsAsync(kind.Value, cancellationToken)
                .ConfigureAwait(false);
        }

        var providers = _registry.Providers
            .Where(provider => kind is null || provider.SupportedMediaKinds.Contains(kind.Value))
            // Item-scoped provider lists drive Identify and therefore honor the
            // library's enable list. Library-scoped lists drive settings and
            // intentionally include disabled providers.
            .Where(provider => itemId is null || options!.EnabledProviderKeys.Contains(provider.Key))
            .ToArray();
        var results = new List<MetadataProviderInfo>(providers.Length);
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var requiresCredential = RequiresCredential(provider.Key);
            var configured = !requiresCredential ||
                             !string.IsNullOrWhiteSpace(await _credentials
                                 .GetCredentialAsync(provider.Key, cancellationToken)
                                 .ConfigureAwait(false));
            results.Add(new MetadataProviderInfo
            {
                Key = provider.Key,
                DisplayName = provider.DisplayName,
                SupportedKinds = provider.SupportedMediaKinds.Select(MetadataBusMapper.ToBusKind).ToArray(),
                SupportsSearch = provider.Capabilities.HasFlag(MetadataProviderCapabilities.Search),
                SupportsFetch = provider.Capabilities.HasFlag(MetadataProviderCapabilities.Fetch),
                SupportsImages = provider.Capabilities.HasFlag(MetadataProviderCapabilities.Images),
                SupportsStructureCandidates = provider.Capabilities.HasFlag(
                    MetadataProviderCapabilities.StructureCandidates),
                IsLocal = provider.Capabilities.HasFlag(MetadataProviderCapabilities.LocalMetadata),
                RequiresCredential = requiresCredential,
                IsConfigured = configured,
                ConfigurationMessage = configured ? null : "A provider credential is required."
            });
        }

        return results;
    }

    public async Task<IReadOnlyList<MetadataCandidate>> SearchAsync(
        MetadataSearchRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(request));
        }

        var snapshot = await RequireSnapshotAsync(request.ItemId, cancellationToken).ConfigureAwait(false);
        var kind = RequireSupportedKind(snapshot);
        var options = await GetEffectiveOptionsAsync(kind, cancellationToken)
            .ConfigureAwait(false);
        var language = NormalizeOptional(request.Language) ?? options.Language;
        var region = NormalizeOptional(request.Region) ?? options.Region;
        var hierarchy = await BuildHierarchyAsync(snapshot, cancellationToken).ConfigureAwait(false);
        var externalIds = snapshot.ExternalIds.ToDictionary(
            value => value.ProviderKey,
            value => value.ExternalId,
            StringComparer.OrdinalIgnoreCase);
        foreach (var externalId in NormalizeExternalIds(request.ExternalIds))
        {
            externalIds[externalId.ProviderKey] = externalId.Value;
        }

        var query = NormalizeOptional(request.Query) ?? snapshot.Name;
        if (string.IsNullOrWhiteSpace(query) && externalIds.Count == 0)
        {
            throw new ArgumentException("A title or external identifier is required.", nameof(request));
        }

        var providers = GetEnabledSearchProviders(kind, options, request.ProviderKey);
        var candidates = new List<Core.MetadataCandidate>();
        var failures = new List<Exception>();
        var providerWarnings = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var searchWarnings = new List<string>();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureProviderConfiguredAsync(provider, cancellationToken).ConfigureAwait(false);
            try
            {
                if (TryGetIgnoreCase(externalIds, provider.Key, out var providerItemId) &&
                    provider is IMetadataFetchProvider fetchProvider)
                {
                    var fetched = await fetchProvider.FetchAsync(
                        new Core.MetadataFetchRequest(kind, providerItemId, language, region, hierarchy),
                        cancellationToken).ConfigureAwait(false);
                    if (fetched.Value is { } document)
                    {
                        AddProviderWarning(
                            GetWarnings(providerWarnings, provider.Key),
                            provider.DisplayName,
                            fetched.IsStale,
                            fetched.Warning);
                        candidates.Add(ToCoreCandidate(
                            MetadataBusMapper.NormalizeForStorage(document),
                            provider.Key,
                            providerItemId,
                            hierarchy,
                            providerScore: 1));
                        continue;
                    }
                }

                var result = await provider.SearchAsync(
                    new Core.MetadataSearchRequest(
                        kind,
                        query,
                        request.Year ?? snapshot.ProductionYear,
                        language,
                        region,
                        hierarchy,
                        externalIds,
                        Limit: 30),
                    cancellationToken).ConfigureAwait(false);
                if (result.Value is not null)
                {
                    candidates.AddRange(result.Value);
                }
                AddProviderWarning(
                    GetWarnings(providerWarnings, provider.Key),
                    provider.DisplayName,
                    result.IsStale,
                    result.Warning);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(exception);
                searchWarnings.Add($"{provider.DisplayName} search failed: {exception.Message}");
                if (!string.IsNullOrWhiteSpace(request.ProviderKey))
                {
                    throw;
                }
            }
        }

        if (candidates.Count == 0 && failures.Count > 0)
        {
            throw new AggregateException("All configured metadata searches failed.", failures);
        }

        var scoreRequest = new Core.MetadataSearchRequest(
            kind,
            query,
            request.Year ?? snapshot.ProductionYear,
            language,
            region,
            hierarchy,
            externalIds,
            Limit: 30);
        var providerOrder = options.ProviderOrder
            .Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        return _scorer.Rank(scoreRequest, candidates)
            .OrderByDescending(value => value.Score)
            .ThenBy(value => providerOrder.TryGetValue(value.Candidate.ProviderKey, out var index)
                ? index
                : int.MaxValue)
            .ThenBy(value => value.Candidate.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(50)
            .Select(value => ToBusCandidate(
                value,
                providerWarnings.TryGetValue(value.Candidate.ProviderKey, out var warnings)
                    ? warnings.Concat(searchWarnings).Distinct().ToArray()
                    : searchWarnings))
            .ToArray();
    }

    public async Task<IReadOnlyList<MetadataStructureCandidate>> GetStructureCandidatesAsync(
        MetadataStructureLookupRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(request));
        }

        if (request.Limit is < 1 or > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "The candidate limit must be between 1 and 50.");
        }

        var snapshot = await RequireSnapshotAsync(request.ItemId, cancellationToken).ConfigureAwait(false);
        var kind = RequireSupportedKind(snapshot);
        if (request.ProposedCategory is { } proposedCategory)
        {
            var storedCategory = MediaBusMapper.ToCategory(snapshot.ItemKind);
            var storedFamily = MediaBusMapper.GetFamily(storedCategory);
            var proposedFamily = MediaBusMapper.GetFamily(proposedCategory);
            if (storedFamily == MediaLibraryItemKind.Unknown || proposedFamily != storedFamily)
            {
                throw new ArgumentException(
                    "A structure lookup category hint must stay in the detected media family.",
                    nameof(request));
            }

            kind = MetadataBusMapper.ToCoreKind(MediaBusMapper.ToDataKind(proposedCategory));
        }
        var options = await GetEffectiveOptionsAsync(kind, cancellationToken)
            .ConfigureAwait(false);
        var language = NormalizeOptional(request.Language) ?? options.Language;
        var region = NormalizeOptional(request.Region) ?? options.Region;
        var hierarchy = await BuildHierarchyAsync(snapshot, cancellationToken).ConfigureAwait(false);
        var externalIds = snapshot.ExternalIds.ToDictionary(
            value => value.ProviderKey,
            value => value.ExternalId,
            StringComparer.OrdinalIgnoreCase);
        var structureName = NormalizeOptional(request.StructureName) ?? kind switch
        {
            Core.MetadataMediaKind.MusicTrack => NormalizeOptional(snapshot.Album),
            Core.MetadataMediaKind.TvEpisode => NormalizeOptional(hierarchy?.ParentName),
            _ => null
        };

        var providers = _registry.StructureProviders(kind)
            .Where(provider => options.EnabledProviderKeys.Contains(provider.Key))
            .Where(provider => string.IsNullOrWhiteSpace(request.ProviderKey) ||
                               provider.Key.Equals(request.ProviderKey.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();
        if (!string.IsNullOrWhiteSpace(request.ProviderKey) && providers.Length == 0)
        {
            throw new InvalidOperationException(
                $"Metadata structure provider '{request.ProviderKey}' is unavailable or disabled for this item.");
        }

        var values = new List<(Core.MetadataStructureCandidate Candidate, IReadOnlyList<string> Warnings)>();
        var failures = new List<Exception>();
        foreach (var provider in providers)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await EnsureProviderConfiguredAsync(provider, cancellationToken).ConfigureAwait(false);
            try
            {
                var result = await provider.GetStructureCandidatesAsync(
                    new Core.MetadataStructureLookup(
                        snapshot.ItemId,
                        kind,
                        snapshot.Name,
                        structureName,
                        request.Year ?? snapshot.ProductionYear,
                        language,
                        region,
                        externalIds,
                        hierarchy,
                        request.Limit),
                    cancellationToken).ConfigureAwait(false);
                var warnings = new List<string>();
                AddProviderWarning(warnings, provider.DisplayName, result.IsStale, result.Warning);
                if (result.Value is not null)
                {
                    values.AddRange(result.Value.Select(candidate =>
                        (candidate, (IReadOnlyList<string>)warnings.ToArray())));
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failures.Add(exception);
                if (!string.IsNullOrWhiteSpace(request.ProviderKey))
                {
                    throw;
                }
            }
        }

        if (values.Count == 0 && failures.Count > 0)
        {
            throw new AggregateException("All configured structure lookups failed.", failures);
        }

        var providerOrder = options.ProviderOrder
            .Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        return values
            .Where(value => IsCompatibleStructure(kind, value.Candidate.StructureKind))
            .GroupBy(value => new
            {
                Provider = value.Candidate.ProviderKey.ToLowerInvariant(),
                value.Candidate.StructureKind,
                ExternalId = value.Candidate.ProviderItemId.ToLowerInvariant()
            })
            .Select(group => group
                .OrderByDescending(value => value.Candidate.IsExactIdentifierMatch)
                .ThenByDescending(value => value.Candidate.Confidence)
                .First())
            .OrderByDescending(value => value.Candidate.IsExactIdentifierMatch)
            .ThenByDescending(value => value.Candidate.Confidence)
            .ThenBy(value => providerOrder.TryGetValue(value.Candidate.ProviderKey, out var index)
                ? index
                : int.MaxValue)
            .ThenBy(value => value.Candidate.Name, StringComparer.CurrentCultureIgnoreCase)
            .Take(request.Limit)
            .Select(value => new MetadataStructureCandidate
            {
                ProviderKey = value.Candidate.ProviderKey,
                ExternalId = value.Candidate.ProviderItemId,
                Kind = ToBusStructureKind(value.Candidate.StructureKind),
                Name = value.Candidate.Name,
                ParentExternalId = value.Candidate.ParentProviderItemId,
                IndexNumber = value.Candidate.IndexNumber,
                Confidence = value.Candidate.Confidence,
                IsExactIdentifierMatch = value.Candidate.IsExactIdentifierMatch,
                Evidence = (value.Candidate.Evidence ?? []).Select(evidence => new MetadataStructureEvidence
                {
                    Kind = (MetadataStructureEvidenceKind)(int)evidence.Kind,
                    Description = evidence.Description,
                    Value = evidence.Value
                }).ToArray(),
                Warnings = value.Warnings
            })
            .ToArray();
    }

    public async Task<MetadataApplyPreview> PreviewAsync(
        MetadataPreviewRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ValidatePreviewRequest(request);
        var payload = await BuildPreviewPayloadAsync(request, cancellationToken).ConfigureAwait(false);
        return await BuildPreviewAsync(payload, request.Mode, request.ImagePolicy, cancellationToken);
    }

    public async Task<MetadataApplyResult> ApplyAsync(
        MetadataApplyRequest request,
        CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareApplyAsync(request, cancellationToken).ConfigureAwait(false);
        return await ApplyPreparedAsync(prepared, cancellationToken).ConfigureAwait(false);
    }

    public async Task<MetadataPreparedApply> PrepareApplyAsync(MetadataApplyRequest request, CancellationToken cancellationToken = default)
    {
        if (_store.HasTransaction) throw new InvalidOperationException("Prepare provider metadata before opening the write transaction.");
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Preview);
        request = request with { SelectedFields = request.SelectedFields.ToFrozenSet(), SelectedImages = request.SelectedImages.ToImmutableArray() };
        ValidateSelectedFields(request.SelectedFields);
        var preview = request.Preview;
        var snapshot = await RequireSnapshotAsync(preview.ItemId, cancellationToken).ConfigureAwait(false);
        if (snapshot.Revision != preview.ExpectedRevision)
        {
            throw new MetadataConcurrencyException(snapshot.ItemId);
        }

        var freshPayload = await BuildPreviewPayloadAsync(
            new MetadataPreviewRequest
            {
                ItemId = preview.ItemId,
                ProviderKey = preview.Candidate.ProviderKey,
                ExternalId = preview.Candidate.ExternalId,
                Mode = preview.Mode,
                ImagePolicy = preview.ImagePolicy,
                Language = preview.Language,
                Region = preview.Region
            },
            cancellationToken).ConfigureAwait(false);
        var freshFingerprint = CreateFingerprint(
            freshPayload,
            preview.Mode,
            preview.ImagePolicy);
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(freshFingerprint),
                Encoding.UTF8.GetBytes(preview.DocumentFingerprint)))
        {
            throw new InvalidOperationException(
                "Provider metadata changed after this preview was created. Review a new preview before applying it.");
        }

        var lockedBusFields = snapshot.FieldLocks
            .Select(value => MetadataBusMapper.TryToBusField(value.Field, out var field)
                ? field
                : (MetadataField?)null)
            .Where(field => field is not null)
            .Select(field => field!.Value)
            .ToHashSet();
        if (MediaCreditProjection.HasArtistProjection(snapshot.ItemKind) &&
            lockedBusFields.Overlaps([MetadataField.People, MetadataField.Artist]))
            lockedBusFields.UnionWith([MetadataField.People, MetadataField.Artist]);
        var selectedLocked = request.SelectedFields
            .Where(field => field != MetadataField.Images || request.SelectedImages.Count > 0)
            .Intersect(lockedBusFields)
            .ToArray();
        if (request.SelectedImages.Count > 0 && lockedBusFields.Contains(MetadataField.Images))
        {
            selectedLocked = selectedLocked.Append(MetadataField.Images).Distinct().ToArray();
        }

        if (!request.OverwriteLockedFields && selectedLocked.Length > 0)
        {
            throw new InvalidOperationException(
                $"The following metadata fields are locked: {string.Join(", ", selectedLocked)}.");
        }

        var confirmedCoreFields = request.SelectedFields
            .Select(field => MetadataBusMapper.TryToCoreField(field, out var coreField)
                ? coreField
                : (Core.MetadataField?)null)
            .Where(field => field is not null)
            .Select(field => field!.Value)
            .ToHashSet();
        var plan = _mergePlanner.Plan(
            MetadataBusMapper.ToCurrentDocument(snapshot),
            freshPayload.Documents,
            new MetadataMergeOptions(
                ToCoreMode(preview.Mode),
                MetadataBusMapper.ToCoreLocks(snapshot),
                confirmedCoreFields,
                request.OverwriteLockedFields,
                AllowExplicitClears: preview.Mode == MetadataApplyMode.ReplaceSelected,
                PreserveHigherPrioritySources: true),
            MetadataBusMapper.ToCoreProvenance(snapshot));

        var selectedChanges = plan.FieldChanges
            .Where(change => change.WillApply &&
                             MetadataBusMapper.TryToBusField(change.Field, out var field) &&
                             request.SelectedFields.Contains(field) &&
                             CanPersist(snapshot.ItemKind, change.Field))
            .ToArray();
        var peopleBlocked = await UnresolvedPeopleFieldsAsync(snapshot, selectedChanges, cancellationToken);
        selectedChanges = selectedChanges.Where(x => !peopleBlocked.Contains(x.Field)).ToArray();
        if (selectedChanges.Any(change => change.Field == Core.MetadataField.Name && change.ProposedValue.IsEmpty))
        {
            throw new InvalidOperationException("A media item name cannot be cleared.");
        }

        var selectedExternalIds = request.SelectedFields.Contains(MetadataField.ExternalIds)
            ? plan.ExternalIdChanges.Where(change => change.WillApply).ToArray()
            : [];
        var imageChanges = await PrepareImageChangesAsync(
            snapshot,
            freshPayload.Images,
            request.SelectedImages,
            preview.ImagePolicy,
            cancellationToken).ConfigureAwait(false);
        var update = BuildProviderUpdate(
            snapshot,
            selectedChanges,
            selectedExternalIds,
            imageChanges,
            request.OverwriteLockedFields,
            freshFingerprint, freshPayload.Options.WriteLocalNfo && !string.IsNullOrWhiteSpace(snapshot.Path));

        var changedFieldCount = selectedChanges
            .Select(change => MetadataBusMapper.TryToBusField(change.Field, out var field) ? field : default)
            .Distinct()
            .Count();
        if (selectedExternalIds.Length > 0)
        {
            changedFieldCount++;
        }

        var warnings = freshPayload.Warnings.ToList();
        if (peopleBlocked.Count > 0) warnings.Add("CreditAssociation_IdentityRequired");
        var prepared = await _store.PrepareItemMetadataAsync(update, cancellationToken).ConfigureAwait(false);
        return new(snapshot.ItemId, snapshot.Revision, prepared, prepared, changedFieldCount,
            imageChanges.Writes.Count + imageChanges.Removals.Count, freshPayload.Options.WriteLocalNfo, warnings.ToImmutableArray());
    }

    public async Task<MetadataApplyResult> ApplyPreparedAsync(MetadataPreparedApply prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        if (prepared.Payload is not PreparedMetadataItemUpdate write || write.Update.ItemId != prepared.ItemId ||
            write.Update.ExpectedRevision != prepared.ExpectedRevision)
            throw new ArgumentException("Invalid prepared metadata request.", nameof(prepared));
        var hasChanges = prepared.ChangedFieldCount > 0 || prepared.ChangedImageCount > 0;
        var ownsCommit = !_store.HasTransaction;
        DateTimeOffset appliedAt;
        if (hasChanges)
        {
            var applied = await _store.ApplyPreparedItemMetadataAsync(write, cancellationToken).ConfigureAwait(false);
            if (ownsCommit) _changes.Publish();
            appliedAt = applied.DateLastRefreshed;
        }
        else
        {
            await _store.ValidatePreparedItemMetadataAsync(write, cancellationToken).ConfigureAwait(false);
            appliedAt = DateTimeOffset.UtcNow;
        }
        var warnings = prepared.Warnings.ToList();
        if (hasChanges && prepared.ExportNfo && ownsCommit)
        {
            try
            {
                var exported = await _exports.FlushItemAsync(prepared.ItemId, CancellationToken.None).ConfigureAwait(false);
                warnings.AddRange(exported.Warnings);
            }
            catch (Exception error)
            {
                warnings.Add($"Metadata was saved, but the local NFO could not be written: {error.Message}");
            }
        }
        return new MetadataApplyResult
        {
            ItemId = prepared.ItemId, ChangedFieldCount = prepared.ChangedFieldCount, ChangedImageCount = prepared.ChangedImageCount,
            StructureChanged = false, AppliedAt = appliedAt, Warnings = warnings
        };
    }

    public async Task<MetadataItemEditor?> GetItemEditorAsync(
        Guid itemId,
        CancellationToken cancellationToken = default)
    {
        if (itemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(itemId));
        }

        var snapshot = await _store.GetItemSnapshotAsync(itemId, cancellationToken).ConfigureAwait(false);
        return snapshot is null ? null : ToEditor(snapshot);
    }

    public async Task<MetadataItemEditor> SaveItemEditorAsync(
        MetadataEditRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Item);
        if (request.Item.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(request));
        }

        ValidateSelectedFields(request.ChangedFields);
        ValidateSelectedFields(request.LockedFields);
        if (request.ChangedFields.Overlaps(UnsupportedEditorFields))
        {
            throw new ArgumentException(
                "People, ratings, and images must be edited with their dedicated workflows.",
                nameof(request));
        }

        var snapshot = await RequireSnapshotAsync(request.Item.ItemId, cancellationToken).ConfigureAwait(false);
        if (MediaCreditProjection.HasArtistProjection(snapshot.ItemKind) && request.ChangedFields.Contains(MetadataField.Artist))
            throw new MediaCreditAssociationException("UseEditor");
        if (snapshot.Revision != request.Item.Revision)
        {
            throw new MetadataConcurrencyException(snapshot.ItemId);
        }

        ValidateEditorValues(snapshot, request);
        var existingLocks = snapshot.FieldLocks.Select(value => value.Field).ToHashSet();
        var requestedLocks = request.LockedFields
            .Select(field => MetadataBusMapper.TryToDataField(field, out var dataField)
                ? dataField
                : throw new ArgumentOutOfRangeException(nameof(request), field, "Unknown metadata field."))
            .ToHashSet();
        // These relationships have a dedicated editor. A generic metadata form must
        // not unlock them simply because it does not render a People lock checkbox.
        requestedLocks.UnionWith(existingLocks.Where(field => field == DataEnums.MetadataField.People ||
            MediaCreditProjection.HasArtistProjection(snapshot.ItemKind) && field == DataEnums.MetadataField.Artist));
        var normalizedIds = NormalizeExternalIds(request.Item.ExternalIds);
        var externalIdsChanged = request.ChangedFields.Contains(MetadataField.ExternalIds);

        var sources = request.ChangedFields
            .Select(field => MetadataBusMapper.TryToDataField(field, out var dataField)
                ? new MetadataFieldSourceValue(
                    dataField,
                    DataEnums.MetadataSourceKind.User,
                    DateApplied: DateTimeOffset.UtcNow)
                : null)
            .Where(source => source is not null)
            .Cast<MetadataFieldSourceValue>()
            .ToArray();
        var update = new MetadataItemUpdate
        {
            ItemId = snapshot.ItemId,
            ExpectedRevision = request.Item.Revision,
            RelatedRevisions = request.Item.RelatedRevisions,
            LibraryRevisions = request.Item.LibraryRevisions,
            // The editor is an explicit user action. Field locks protect
            // automated refreshes; they do not block reviewed manual edits.
            OverwriteLockedFields = true,
            Name = EditorValue<string?>(request, MetadataField.Name, request.Item.Name),
            SortName = EditorValue(request, MetadataField.SortName, NormalizeOptional(request.Item.SortName)),
            OriginalTitle = EditorValue(request, MetadataField.OriginalTitle, NormalizeOptional(request.Item.OriginalTitle)),
            Overview = EditorValue(request, MetadataField.Overview, NormalizeOptional(request.Item.Overview)),
            Tagline = EditorValue(request, MetadataField.Tagline, NormalizeOptional(request.Item.Tagline)),
            OfficialRating = EditorValue(request, MetadataField.OfficialRating, NormalizeOptional(request.Item.OfficialRating)),
            Artist = EditorValue(request, MetadataField.Artist, NormalizeOptional(request.Item.Artist)),
            Album = EditorValue(request, MetadataField.Album, NormalizeOptional(request.Item.Album)),
            ExistingAlbumId = request.Item.ExistingAlbumId,
            NewAlbumDraftId = request.Item.NewAlbumDraftId,
            NewAlbumName = request.Item.NewAlbumName,
            ProductionYear = EditorValue(request, MetadataField.ProductionYear, request.Item.ProductionYear),
            PremiereDate = EditorValue(request, MetadataField.PremiereDate, ToDateOnly(request.Item.PremiereDate)),
            ReleaseDate = EditorValue(request, MetadataField.ReleaseDate, ToDateOnly(request.Item.ReleaseDate)),
            IndexNumber = EditorValue(request, MetadataField.IndexNumber, request.Item.IndexNumber),
            ParentIndexNumber = EditorValue(request, MetadataField.ParentIndexNumber, request.Item.ParentIndexNumber),
            EpisodeNumberText = EditorValue(request, MetadataField.EpisodeNumberText, request.Item.EpisodeNumberText),
            EpisodeType = EditorValue(request, MetadataField.EpisodeType, request.Item.EpisodeType),
            AirsBeforeSeasonNumber = EditorValue(request, MetadataField.AirsBeforeSeasonNumber, request.Item.AirsBeforeSeasonNumber),
            AirsBeforeEpisodeNumber = EditorValue(request, MetadataField.AirsBeforeEpisodeNumber, request.Item.AirsBeforeEpisodeNumber),
            AirsAfterSeasonNumber = EditorValue(request, MetadataField.AirsAfterSeasonNumber, request.Item.AirsAfterSeasonNumber),
            AirsAfterEpisodeNumber = EditorValue(request, MetadataField.AirsAfterEpisodeNumber, request.Item.AirsAfterEpisodeNumber),
            Genres = EditorValue<IReadOnlyList<string>>(
                request,
                MetadataField.Genres,
                NormalizeNames(request.Item.Genres)),
            Tags = EditorValue<IReadOnlyList<string>>(
                request,
                MetadataField.Tags,
                NormalizeNames(request.Item.Tags)),
            Studios = EditorValue<IReadOnlyList<MetadataStudioValue>>(
                request,
                MetadataField.Studios,
                request.Item.Studios.Select(x => new MetadataStudioValue(x.Name, x.StudioId, x.NewDraftId, x.ProviderKey, x.ResourceType, x.ExternalId, x.Disambiguation)).ToArray()),
            ExternalIdsToUpsert = externalIdsChanged
                ? normalizedIds.Select(value => new MetadataExternalIdValue(
                    value.ProviderKey,
                    value.Value,
                    IsPrimary: value.IsPrimary,
                    DateVerified: DateTimeOffset.UtcNow, ResourceType: value.ResourceType)).ToArray()
                : [],
            ExternalIdProviderKeysToRemove = externalIdsChanged
                ? snapshot.ExternalIds.Select(value => value.ProviderKey)
                    .Except(normalizedIds.Select(value => value.ProviderKey), StringComparer.OrdinalIgnoreCase)
                    .ToArray()
                : [],
            FieldSourcesToUpsert = sources,
            FieldsToLock = requestedLocks.Except(existingLocks).ToArray(),
            FieldsToUnlock = existingLocks.Except(requestedLocks).ToArray()
        };

        var hasChanges = request.ChangedFields.Count > 0 ||
                         update.FieldsToLock.Count > 0 ||
                         update.FieldsToUnlock.Count > 0;
        if (hasChanges)
        {
            var ownsCommit = !_store.HasTransaction;
            await _store.ApplyItemMetadataAsync(update, cancellationToken).ConfigureAwait(false);
            if (ownsCommit) _changes.Publish();
        }

        return ToEditor(await RequireSnapshotAsync(snapshot.ItemId, cancellationToken).ConfigureAwait(false));
    }

    public async Task<string?> SetItemImageAsync(
        Guid itemId,
        MediaArtworkKind kind,
        string? localPath,
        CancellationToken cancellationToken = default)
    {
        var snapshot = await RequireSnapshotAsync(itemId, cancellationToken).ConfigureAwait(false);
        var type = kind switch
        {
            MediaArtworkKind.Poster => DataEnums.LinkedImageType.Primary,
            MediaArtworkKind.Backdrop => DataEnums.LinkedImageType.Backdrop,
            MediaArtworkKind.Thumbnail => DataEnums.LinkedImageType.Thumb,
            MediaArtworkKind.Logo => DataEnums.LinkedImageType.Logo,
            MediaArtworkKind.Banner => DataEnums.LinkedImageType.Banner,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown image type.")
        };
        var current = snapshot.Images.Where(image => image.ImageType == type).OrderBy(image => image.ImageIndex).FirstOrDefault();
        if (localPath is null && current is null)
        {
            return null;
        }

        var writes = new List<MetadataImageWrite>();
        if (localPath is not null)
        {
            var fullPath = Path.GetFullPath(localPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException("The selected image no longer exists.", fullPath);
            }
            var stored = await _imageStore.StoreAsync(
                new Core.MetadataImageCandidate(ToCoreImageType(type), new Uri(fullPath), "local-image", IsLocal: true),
                cancellationToken).ConfigureAwait(false);
            writes.Add(new MetadataImageWrite(
                type,
                current?.ImageIndex ?? 0,
                stored.Path,
                DataEnums.MetadataImageSourceKind.User,
                "local-image",
                null,
                stored.Width,
                stored.Height,
                null,
                stored.ContentHash,
                IsUserSelected: true,
                ContentType: stored.ContentType));
        }

        var update = new MetadataItemUpdate
        {
            ItemId = snapshot.ItemId,
            ExpectedRevision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions,
            LibraryRevisions = snapshot.LibraryRevisions,
            // An explicit choice in the editor, like other manual edits, is not blocked by field locks.
            OverwriteLockedFields = true,
            ImagesToUpsert = writes,
            ImageSlotsToRemove = localPath is null && current is not null ? [new MetadataImageSlot(type, current.ImageIndex)] : [],
            FieldSourcesToUpsert = [new MetadataFieldSourceValue(
                DataEnums.MetadataField.Images,
                DataEnums.MetadataSourceKind.User,
                DateApplied: DateTimeOffset.UtcNow)]
        };
        var ownsCommit = !_store.HasTransaction;
        await _store.ApplyItemMetadataAsync(update, cancellationToken).ConfigureAwait(false);
        if (ownsCommit) _changes.Publish();
        return current?.Path;
    }

    public async Task<Koukei.Application.Models.PagedResult<MetadataRefreshJobSummary>> GetJobsAsync(
        Guid? libraryId = null,
        string? cursor = null,
        int take = 50,
        CancellationToken cancellationToken = default)
    {
        var jobs = await _store.GetRefreshJobsAsync(libraryId, cursor, take, cancellationToken)
            .ConfigureAwait(false);
        return new() { Items = jobs.Items.Select(ToJobSummary).ToArray(), TotalCount = jobs.TotalCount,
            Skip = jobs.Skip, Take = jobs.Take, NextCursor = jobs.NextCursor };
    }

    public async Task<MetadataRefreshJobDetail?> GetJobAsync(
        Guid jobId,
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty)
        {
            throw new ArgumentException("A metadata refresh job ID is required.", nameof(jobId));
        }

        var job = await _store.GetRefreshJobAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return null;
        }

        return new MetadataRefreshJobDetail
        {
            Summary = ToJobSummary(job),
            Items = job.Items.OrderBy(item => item.Id).Select(item => new Models.MetadataRefreshJobItem
            {
                Id = item.Id,
                JobId = item.MetadataRefreshJobId,
                ItemId = item.ItemId,
                ItemName = item.ItemName,
                OutcomeCode = ReadOutcomeCode(item.ChangeSummaryJson),
                Status = ToBusStatus(item.Status),
                ProviderKey = item.ProviderKey,
                ExternalId = item.ExternalId,
                MatchScore = item.CandidateScore,
                Error = item.ErrorMessage
            }).ToArray()
        };
    }

    internal static string? ReadOutcomeCode(string? summary)
    {
        if (string.IsNullOrWhiteSpace(summary)) return null;
        try { using var json = JsonDocument.Parse(summary); return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("OutcomeCode", out var code) && code.ValueKind == JsonValueKind.String ? code.GetString() : null; }
        catch (JsonException) { return null; }
    }

    public Task<bool> CompleteJobItemReviewAsync(
        Guid jobId,
        Guid itemId,
        MetadataApplyResult result,
        CancellationToken cancellationToken = default)
    {
        if (jobId == Guid.Empty || itemId == Guid.Empty)
        {
            throw new ArgumentException("A metadata job ID and media item ID are required.");
        }

        ArgumentNullException.ThrowIfNull(result);
        if (result.ItemId != itemId)
        {
            throw new ArgumentException("The applied metadata result belongs to a different media item.", nameof(result));
        }

        var summary = JsonSerializer.Serialize(new
        {
            Reviewed = true,
            result.ChangedFieldCount,
            result.ChangedImageCount,
            result.AppliedAt
        });
        return _store.CompleteAwaitingRefreshJobItemAsync(
            jobId,
            itemId,
            summary,
            cancellationToken);
    }

    private async Task<PreviewPayload> BuildPreviewPayloadAsync(
        MetadataPreviewRequest request,
        CancellationToken cancellationToken)
    {
        var snapshot = await RequireSnapshotAsync(request.ItemId, cancellationToken).ConfigureAwait(false);
        var kind = RequireSupportedKind(snapshot);
        var options = await GetEffectiveOptionsAsync(kind, cancellationToken)
            .ConfigureAwait(false);
        var provider = _registry.Find(request.ProviderKey)
            ?? throw new InvalidOperationException($"Metadata provider '{request.ProviderKey}' is not registered.");
        if (provider is ILocalMetadataProvider requestedLocalProvider && provider.SupportedMediaKinds.Contains(kind))
        {
            var localHierarchy = await BuildHierarchyAsync(snapshot, cancellationToken).ConfigureAwait(false);
            var localLookup = new Core.MetadataLookup(snapshot.ItemId, kind, snapshot.Name, snapshot.OriginalTitle,
                snapshot.ProductionYear, snapshot.Path, options.Language, options.Region,
                snapshot.ExternalIds.ToDictionary(value => value.ProviderKey, value => value.ExternalId), localHierarchy);
            var localResult = await requestedLocalProvider.ReadAsync(localLookup, cancellationToken).ConfigureAwait(false);
            var localDocument = localResult.Value is { } value ? MetadataBusMapper.NormalizeForStorage(value)
                : throw new InvalidOperationException("CreditAssociation_NfoMissing");
            var localWarnings = new List<string>();
            AddProviderWarning(localWarnings, provider.DisplayName, localResult.IsStale, localResult.Warning);
            var localImages = options.DiscoverLocalImages
                ? await _localImages.DiscoverAsync(localLookup, cancellationToken).ConfigureAwait(false) : [];
            return new PreviewPayload(snapshot, options, [localDocument], localDocument,
                ToCoreCandidate(localDocument, provider.Key, request.ExternalId, localHierarchy, providerScore: 1),
                NormalizeImages(localImages, options), localHierarchy, options.Language, options.Region, localWarnings);
        }
        if (provider is not IMetadataFetchProvider fetchProvider ||
            !provider.SupportedMediaKinds.Contains(kind))
        {
            throw new NotSupportedException(
                $"Metadata provider '{request.ProviderKey}' cannot fetch {kind} metadata.");
        }

        if (!options.EnabledProviderKeys.Contains(provider.Key))
        {
            throw new InvalidOperationException($"Metadata provider '{provider.Key}' is disabled for this library.");
        }

        await EnsureProviderConfiguredAsync(provider, cancellationToken).ConfigureAwait(false);
        var language = NormalizeOptional(request.Language) ?? options.Language;
        var region = NormalizeOptional(request.Region) ?? options.Region;
        var hierarchy = await BuildHierarchyAsync(snapshot, cancellationToken).ConfigureAwait(false);
        var warnings = new List<string>();
        var fetched = await fetchProvider.FetchAsync(
            new Core.MetadataFetchRequest(kind, request.ExternalId.Trim(), language, region, hierarchy),
            cancellationToken).ConfigureAwait(false);
        AddProviderWarning(warnings, provider.DisplayName, fetched.IsStale, fetched.Warning);
        var remote = fetched.Value is { } remoteDocument
            ? MetadataBusMapper.NormalizeForStorage(remoteDocument)
            : throw new InvalidOperationException(
                $"Metadata provider '{provider.Key}' did not return an item for '{request.ExternalId}'.");
        if (remote.MediaKind != kind)
        {
            throw new InvalidOperationException("The provider returned metadata for a different media kind.");
        }

        var lookup = new Core.MetadataLookup(
            snapshot.ItemId,
            kind,
            snapshot.Name,
            snapshot.OriginalTitle,
            snapshot.ProductionYear,
            snapshot.Path,
            language,
            region,
            snapshot.ExternalIds.ToDictionary(
                value => value.ProviderKey,
                value => value.ExternalId,
                StringComparer.OrdinalIgnoreCase),
            hierarchy);
        var documents = new List<Core.MetadataDocument> { remote };
        if (options.ReadLocalNfo)
        {
            foreach (var localProvider in _registry.LocalProviders(kind))
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var local = await localProvider.ReadAsync(lookup, cancellationToken).ConfigureAwait(false);
                    AddProviderWarning(warnings, localProvider.DisplayName, local.IsStale, local.Warning);
                    if (local.Value is { } localDocument && localDocument.MediaKind == kind)
                    {
                        documents.Add(MetadataBusMapper.NormalizeForStorage(localDocument));
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    warnings.Add($"{localProvider.DisplayName} could not be read: {exception.Message}");
                }
            }
        }

        // An invalid or externally changed credit extension blocks the entire People unit,
        // including lower-priority online data, until the user resolves it in the shared editor.
        if (warnings.Any(warning => warning.StartsWith("CreditAssociation_Nfo", StringComparison.Ordinal)))
            documents = documents.Select(document => document.WithoutField(Core.MetadataField.People)
                .WithoutField(Core.MetadataField.Artist)).ToList();
        var images = new List<Core.MetadataImageCandidate>();
        foreach (var document in documents)
        {
            images.AddRange(ExtractDocumentImages(document));
        }

        foreach (var imageProvider in GetEnabledImageProviders(kind, options))
        {
            var providerId = ResolveImageProviderId(imageProvider.Key, provider.Key, request.ExternalId, remote, hierarchy);
            if (string.IsNullOrWhiteSpace(providerId))
            {
                continue;
            }

            try
            {
                var imageResult = await imageProvider.GetImagesAsync(
                    new Core.MetadataImageRequest(kind, providerId, language, region, hierarchy),
                    cancellationToken).ConfigureAwait(false);
                if (imageResult.Value is not null)
                {
                    images.AddRange(imageResult.Value);
                }
                AddProviderWarning(warnings, imageProvider.DisplayName, imageResult.IsStale, imageResult.Warning);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Image discovery is supplemental. Metadata fields remain
                // reviewable even when one image endpoint is unavailable.
                warnings.Add($"{imageProvider.DisplayName} image lookup failed: {exception.Message}");
            }
        }

        if (options.DiscoverLocalImages)
        {
            images.AddRange(await _localImages.DiscoverAsync(lookup, cancellationToken).ConfigureAwait(false));
        }

        var normalizedImages = NormalizeImages(images, options);
        var coreCandidate = ToCoreCandidate(remote, provider.Key, request.ExternalId, hierarchy, providerScore: 1);
        return new PreviewPayload(
            snapshot,
            options,
            documents,
            remote,
            coreCandidate,
            normalizedImages,
            hierarchy,
            language,
            region,
            warnings);
    }

    private async Task<MetadataApplyPreview> BuildPreviewAsync(
        PreviewPayload payload,
        MetadataApplyMode mode,
        MetadataImagePolicy imagePolicy,
        CancellationToken cancellationToken)
    {
        var current = MetadataBusMapper.ToCurrentDocument(payload.Snapshot);
        var allConfirmed = Enum.GetValues<Core.MetadataField>().ToHashSet();
        var plan = _mergePlanner.Plan(
            current,
            payload.Documents,
            new MetadataMergeOptions(
                ToCoreMode(mode),
                MetadataBusMapper.ToCoreLocks(payload.Snapshot),
                mode == MetadataApplyMode.ReplaceSelected ? allConfirmed : null,
                OverrideLockedFields: false,
                AllowExplicitClears: mode == MetadataApplyMode.ReplaceSelected,
                PreserveHigherPrioritySources: true),
            MetadataBusMapper.ToCoreProvenance(payload.Snapshot));
        var locks = payload.Snapshot.FieldLocks.Select(value => value.Field).ToHashSet();
        var unresolved = await UnresolvedPeopleFieldsAsync(payload.Snapshot, plan.FieldChanges, cancellationToken);
        if (MediaCreditProjection.HasArtistProjection(payload.Snapshot.ItemKind) &&
            locks.Overlaps([DataEnums.MetadataField.People, DataEnums.MetadataField.Artist]))
            locks.UnionWith([DataEnums.MetadataField.People, DataEnums.MetadataField.Artist]);
        var fieldChanges = plan.FieldChanges
            .Where(change => MetadataBusMapper.TryToBusField(change.Field, out _) &&
                             CanPersist(payload.Snapshot.ItemKind, change.Field))
            .Select(change =>
            {
                MetadataBusMapper.TryToBusField(change.Field, out var field);
                MetadataBusMapper.TryToDataField(field, out var dataField);
                var validName = change.Field != Core.MetadataField.Name || !change.ProposedValue.IsEmpty;
                return new Models.MetadataFieldChange
                {
                    Field = field,
                    CurrentValue = MetadataBusMapper.FormatValue(change.CurrentValue),
                    ProposedValue = MetadataBusMapper.FormatValue(change.ProposedValue),
                    CurrentPeople = MetadataBusMapper.CreditPreview(change.CurrentValue),
                    ProposedPeople = MetadataBusMapper.CreditPreview(change.ProposedValue),
                    CreditPresentationKind = MediaCreditAssociationBus.Presentation(payload.Snapshot.ItemKind),
                    ProposedSource = MetadataBusMapper.ToBusSource(change.ProposedSource.Kind),
                    ProviderKey = change.ProposedSource.Key,
                    IsLocked = locks.Contains(dataField),
                    WillApply = change.WillApply && validName && !unresolved.Contains(change.Field) && !locks.Contains(dataField),
                    IsConflict = unresolved.Contains(change.Field) || !validName || change.Disposition is
                        MetadataMergeDisposition.Locked or
                        MetadataMergeDisposition.ExistingSourceHasPriority or
                        MetadataMergeDisposition.IdentityMismatch or
                        MetadataMergeDisposition.ExplicitClearBlocked or
                        MetadataMergeDisposition.MediaKindMismatch
                };
            })
            .ToList();

        var externalChanges = plan.ExternalIdChanges
            .Where(change => change.Disposition != MetadataMergeDisposition.Unchanged)
            .ToArray();
        if (externalChanges.Length > 0)
        {
            var externalLocked = locks.Contains(DataEnums.MetadataField.ExternalIds);
            fieldChanges.Add(new Models.MetadataFieldChange
            {
                Field = MetadataField.ExternalIds,
                CurrentValue = string.Join(", ", externalChanges
                    .Where(change => change.CurrentId is not null)
                    .Select(change => $"{change.ProviderKey}={change.CurrentId}")),
                ProposedValue = string.Join(", ", externalChanges
                    .Select(change => $"{change.ProviderKey}={change.ProposedId}")),
                ProposedSource = MetadataBusMapper.ToBusSource(externalChanges[0].ProposedSource.Kind),
                ProviderKey = externalChanges[0].ProposedSource.Key,
                IsLocked = externalLocked,
                WillApply = !externalLocked && externalChanges.Any(change => change.WillApply),
                IsConflict = externalLocked || externalChanges.Any(change =>
                    change.Disposition is MetadataMergeDisposition.IdentityMismatch or
                        MetadataMergeDisposition.ConfirmationRequired)
            });
        }

        var imageLocked = locks.Contains(DataEnums.MetadataField.Images);
        var existingTypes = payload.Snapshot.Images.Select(image => ToCoreImageType(image.ImageType)).ToHashSet();
        var selectedTypes = new HashSet<Core.MetadataImageType>();
        var images = payload.Images.Select(image =>
        {
            var selected = !imageLocked && imagePolicy == MetadataImagePolicy.FillMissing &&
                           !existingTypes.Contains(image.Type) && selectedTypes.Add(image.Type);
            return ToBusImage(image, selected);
        }).ToArray();
        var candidate = ToBusCandidate(new ScoredMetadataCandidate(
            payload.Candidate,
            1,
            MetadataMatchClassification.ExactIdentifier,
            [new MetadataMatchReason("selected", "The user selected this provider item.", 1)]));
        return new MetadataApplyPreview
        {
            ItemId = payload.Snapshot.ItemId,
            Kind = MetadataBusMapper.ToBusKind(payload.Snapshot.ItemKind),
            Candidate = candidate,
            ExpectedRevision = payload.Snapshot.Revision,
            DocumentFingerprint = CreateFingerprint(payload, mode, imagePolicy),
            Mode = mode,
            ImagePolicy = imagePolicy,
            Language = payload.Language,
            Region = payload.Region,
            FieldChanges = fieldChanges.OrderBy(change => change.Field).ToArray(),
            Images = images,
            // Grouping is deliberately never inferred by this layer. A future
            // structure proposer can populate this list, but application must
            // remain an explicit collection command.
            StructureSuggestions = [],
            RequiresPersonSelection = unresolved.Count > 0,
            Warnings = unresolved.Count > 0 ? payload.Warnings.Append("CreditAssociation_IdentityRequired").ToArray() : payload.Warnings
        };
    }

    private async Task<HashSet<Core.MetadataField>> UnresolvedPeopleFieldsAsync(MetadataItemSnapshot snapshot,
        IReadOnlyList<Koukei.Metadata.Merging.MetadataFieldChange> changes, CancellationToken token)
    {
        var people = changes.FirstOrDefault(x => x.Field == Core.MetadataField.People);
        var artist = changes.FirstOrDefault(x => x.Field == Core.MetadataField.Artist);
        IReadOnlyList<MetadataPersonValue>? values = people?.ProposedValue.Value is IEnumerable<Core.MetadataPerson> credits
            ? credits.Select(MetadataBusMapper.ToDataPerson).ToArray() : null;
        if (values is null && artist is not null)
            return [Core.MetadataField.Artist];
        if (values is null || await _store.CanResolvePeopleAsync(snapshot.ItemId, values, token)) return [];
        return MediaCreditProjection.HasArtistProjection(snapshot.ItemKind)
            ? [Core.MetadataField.People, Core.MetadataField.Artist] : [Core.MetadataField.People];
    }

    private MetadataItemUpdate BuildProviderUpdate(
        MetadataItemSnapshot snapshot,
        IReadOnlyList<Koukei.Metadata.Merging.MetadataFieldChange> changes,
        IReadOnlyList<MetadataExternalIdChange> externalIds,
        PreparedImageChanges images,
        bool overwriteLocked,
        string payloadHash, bool requestNfoExport)
    {
        var byField = changes.ToDictionary(change => change.Field);
        var sources = new List<MetadataFieldSourceValue>();
        foreach (var change in changes)
        {
            if (!MetadataBusMapper.TryToBusField(change.Field, out var busField) ||
                !MetadataBusMapper.TryToDataField(busField, out var dataField))
            {
                continue;
            }

            sources.Add(new MetadataFieldSourceValue(
                dataField,
                MetadataBusMapper.ToDataSource(change.ProposedSource.Kind),
                change.ProposedSource.Key,
                change.ProposedSource.ExternalId,
                payloadHash,
                DateTimeOffset.UtcNow));
        }

        if (externalIds.Count > 0)
        {
            var source = externalIds[0].ProposedSource;
            sources.Add(new MetadataFieldSourceValue(
                DataEnums.MetadataField.ExternalIds,
                MetadataBusMapper.ToDataSource(source.Kind),
                source.Key,
                source.ExternalId,
                payloadHash,
                DateTimeOffset.UtcNow));
        }

        if (images.Writes.Count > 0 || images.Removals.Count > 0)
        {
            var source = images.Source ?? new Core.MetadataSource(Core.MetadataSourceKind.User, "user");
            sources.Add(new MetadataFieldSourceValue(
                DataEnums.MetadataField.Images,
                MetadataBusMapper.ToDataSource(source.Kind),
                source.Key,
                source.ExternalId,
                payloadHash,
                DateTimeOffset.UtcNow));
        }

        return new MetadataItemUpdate
        {
            RequestNfoExport = requestNfoExport,
            ItemId = snapshot.ItemId,
            ExpectedRevision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions,
            LibraryRevisions = snapshot.LibraryRevisions,
            OverwriteLockedFields = overwriteLocked,
            Name = CoreValue<string?>(byField, Core.MetadataField.Name, value => value as string),
            SortName = CoreValue<string?>(byField, Core.MetadataField.SortName, value => NormalizeOptional(value as string)),
            OriginalTitle = CoreValue<string?>(byField, Core.MetadataField.OriginalTitle, value => NormalizeOptional(value as string)),
            Overview = CoreValue<string?>(byField, Core.MetadataField.Overview, value => NormalizeOptional(value as string)),
            Tagline = CoreValue<string?>(byField, Core.MetadataField.Tagline, value => NormalizeOptional(value as string)),
            OfficialRating = CoreValue<string?>(byField, Core.MetadataField.OfficialRating, value => NormalizeOptional(value as string)),
            Artist = CoreValue<string?>(byField, Core.MetadataField.Artist, value => NormalizeOptional(value as string)),
            Album = CoreValue<string?>(byField, Core.MetadataField.Album, value => NormalizeOptional(value as string)),
            ProductionYear = CoreValue<int?>(byField, Core.MetadataField.ProductionYear, ToNullableInt),
            PremiereDate = CoreValue<DateOnly?>(byField, Core.MetadataField.PremiereDate, ToDateOnly),
            ReleaseDate = CoreValue<DateOnly?>(byField, Core.MetadataField.ReleaseDate, ToDateOnly),
            IndexNumber = CoreValue<int?>(byField, Core.MetadataField.IndexNumber, ToNullableInt),
            ParentIndexNumber = CoreValue<int?>(byField, Core.MetadataField.ParentIndexNumber, ToNullableInt),
            EpisodeNumberText = CoreValue<string?>(byField, Core.MetadataField.EpisodeNumberText, value => NormalizeOptional(value as string)),
            EpisodeType = CoreValue<string?>(byField, Core.MetadataField.EpisodeType, value => NormalizeOptional(value as string)),
            AirsBeforeSeasonNumber = CoreValue<int?>(byField, Core.MetadataField.AirsBeforeSeasonNumber, ToNullableInt),
            AirsBeforeEpisodeNumber = CoreValue<int?>(byField, Core.MetadataField.AirsBeforeEpisodeNumber, ToNullableInt),
            AirsAfterSeasonNumber = CoreValue<int?>(byField, Core.MetadataField.AirsAfterSeasonNumber, ToNullableInt),
            AirsAfterEpisodeNumber = CoreValue<int?>(byField, Core.MetadataField.AirsAfterEpisodeNumber, ToNullableInt),
            Genres = CoreValue<IReadOnlyList<string>>(
                byField,
                Core.MetadataField.Genres,
                value => NormalizeNames(ToStrings(value))),
            Tags = CoreValue<IReadOnlyList<string>>(
                byField,
                Core.MetadataField.Tags,
                value => NormalizeNames(ToStrings(value))),
            Studios = CoreValue<IReadOnlyList<MetadataStudioValue>>(
                byField,
                Core.MetadataField.Studios,
                value => value is IEnumerable<Core.MetadataStudio> studios ? studios.Select(x => new MetadataStudioValue(x.Name, x.LocalStudioId, x.NewDraftId, x.ProviderKey, x.ResourceType, x.ExternalId, x.Disambiguation, x.LocalDatabaseId)).ToArray() : []),
            People = CoreValue<IReadOnlyList<MetadataPersonValue>>(
                byField,
                Core.MetadataField.People,
                value => value is IEnumerable<Core.MetadataPerson> people
                    ? people.Select(MetadataBusMapper.ToDataPerson).ToArray()
                    : []),
            Ratings = BuildRatingValue(snapshot, byField),
            ExternalIdsToUpsert = externalIds.Select(change => new MetadataExternalIdValue(
                change.ProviderKey,
                change.ProposedId,
                IsPrimary: change.ProviderKey.Equals(change.ProposedSource.Key, StringComparison.OrdinalIgnoreCase),
                DateVerified: DateTimeOffset.UtcNow)).ToArray(),
            FieldSourcesToUpsert = sources.DistinctBy(source => source.Field).ToArray(),
            ImagesToUpsert = images.Writes,
            ImageSlotsToRemove = images.Removals
        };
    }

    private async Task<PreparedImageChanges> PrepareImageChangesAsync(
        MetadataItemSnapshot snapshot,
        IReadOnlyList<Core.MetadataImageCandidate> available,
        IReadOnlyList<Models.MetadataImageCandidate> selected,
        MetadataImagePolicy policy,
        CancellationToken cancellationToken)
    {
        if (selected.Count == 0)
        {
            return PreparedImageChanges.Empty;
        }

        if (policy == MetadataImagePolicy.KeepExisting)
        {
            throw new InvalidOperationException("The current image policy does not allow image changes.");
        }

        var resolved = new List<Core.MetadataImageCandidate>();
        foreach (var requested in selected.DistinctBy(value =>
                     $"{value.ProviderKey}\u001f{value.ImageType}\u001f{value.Url}",
                     StringComparer.OrdinalIgnoreCase))
        {
            if (!Enum.TryParse<Core.MetadataImageType>(requested.ImageType, ignoreCase: true, out var type) ||
                !Uri.TryCreate(requested.Url, UriKind.Absolute, out var uri))
            {
                throw new InvalidOperationException("An invalid metadata image was selected.");
            }

            var match = available.FirstOrDefault(candidate =>
                candidate.Type == type &&
                candidate.ProviderKey.Equals(requested.ProviderKey, StringComparison.OrdinalIgnoreCase) &&
                Uri.Compare(candidate.Uri, uri, UriComponents.AbsoluteUri, UriFormat.SafeUnescaped,
                    StringComparison.OrdinalIgnoreCase) == 0);
            if (match is null)
            {
                throw new InvalidOperationException(
                    "A selected image is no longer present in the provider response. Review a new preview.");
            }

            resolved.Add(match);
        }

        var existingTypes = snapshot.Images.Select(image => ToCoreImageType(image.ImageType)).ToHashSet();
        if (policy == MetadataImagePolicy.FillMissing && resolved.Any(image => existingTypes.Contains(image.Type)))
        {
            throw new InvalidOperationException("Fill-missing image mode cannot replace an existing image type.");
        }

        foreach (var group in resolved.GroupBy(image => image.Type))
        {
            if (group.Key != Core.MetadataImageType.Backdrop && group.Count() > 1)
            {
                throw new InvalidOperationException("Only one image may be selected for this image type.");
            }
        }

        var removals = policy == MetadataImagePolicy.ReplaceSelected
            ? snapshot.Images
                .Where(image => resolved.Any(candidate => ToDataImageType(candidate.Type) == image.ImageType))
                .Select(image => new MetadataImageSlot(image.ImageType, image.ImageIndex))
                .ToArray()
            : [];
        var writes = new List<MetadataImageWrite>();
        foreach (var group in resolved.GroupBy(image => image.Type).OrderBy(group => group.Key))
        {
            var index = 0;
            foreach (var image in group
                         .OrderByDescending(ImagePriority)
                         .ThenByDescending(candidate => candidate.Score ?? 0)
                         .ThenBy(candidate => candidate.Uri.AbsoluteUri, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var stored = await _imageStore.StoreAsync(image, cancellationToken).ConfigureAwait(false);
                writes.Add(new MetadataImageWrite(
                    ToDataImageType(image.Type),
                    index++,
                    stored.Path,
                    image.ProviderKey.Equals(NfoMetadataProvider.ProviderKey, StringComparison.OrdinalIgnoreCase)
                        ? DataEnums.MetadataImageSourceKind.LocalNfo
                        : image.IsLocal ? DataEnums.MetadataImageSourceKind.LocalFile
                            : DataEnums.MetadataImageSourceKind.RemoteProvider,
                    image.ProviderKey,
                    image.IsLocal ? null : image.Uri.AbsoluteUri,
                    stored.Width,
                    stored.Height,
                    image.Language,
                    stored.ContentHash,
                    IsUserSelected: true, ContentType: stored.ContentType));
            }
        }

        var winningSource = resolved.OrderByDescending(ImagePriority).FirstOrDefault();
        return new PreparedImageChanges(
            writes,
            removals,
            winningSource is null
                ? null
                : new Core.MetadataSource(
                    winningSource.ProviderKey.Equals(NfoMetadataProvider.ProviderKey, StringComparison.OrdinalIgnoreCase)
                        ? Core.MetadataSourceKind.LocalNfo
                        : winningSource.IsLocal ? Core.MetadataSourceKind.LocalImage
                            : Core.MetadataSourceKind.RemoteProvider,
                    winningSource.ProviderKey));
    }

    private async Task<EffectiveOptions> GetEffectiveOptionsAsync(
        Core.MetadataMediaKind kind,
        CancellationToken cancellationToken)
    {
        await Task.CompletedTask;
        return CreateDefaultOptions(kind);
    }

    private EffectiveOptions CreateDefaultOptions(Core.MetadataMediaKind kind)
    {
        var compatible = _registry.Providers
            .Where(provider => provider.SupportedMediaKinds.Contains(kind) &&
                               !provider.Capabilities.HasFlag(MetadataProviderCapabilities.LocalMetadata))
            .Select(provider => provider.Key)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return new EffectiveOptions(
            "zh-CN",
            "CN",
            compatible.ToHashSet(StringComparer.OrdinalIgnoreCase),
            compatible,
            ReadLocalNfo: true,
            WriteLocalNfo: false,
            DiscoverLocalImages: true,
            AutomaticallySearchAfterImport: false,
            AutomaticallyApplyExactMatches: true,
            AutomaticallyApplyHighConfidenceMatches: false,
            HighConfidenceThreshold: 0.93,
            MinimumScoreGap: 0.10,
            ImagePolicy: MetadataImagePolicy.FillMissing);
    }

    private IReadOnlyList<IMetadataSearchProvider> GetEnabledSearchProviders(
        Core.MetadataMediaKind kind,
        EffectiveOptions options,
        string? requestedProviderKey)
    {
        var providers = _registry.SearchProviders(kind)
            .Where(provider => options.EnabledProviderKeys.Contains(provider.Key));
        if (!string.IsNullOrWhiteSpace(requestedProviderKey))
        {
            var key = requestedProviderKey.Trim();
            var provider = _registry.Find(key)
                ?? throw new InvalidOperationException($"Metadata provider '{key}' is not registered.");
            if (provider is not IMetadataSearchProvider search || !provider.SupportedMediaKinds.Contains(kind))
            {
                throw new NotSupportedException($"Metadata provider '{key}' cannot search {kind} metadata.");
            }

            if (!options.EnabledProviderKeys.Contains(key))
            {
                throw new InvalidOperationException($"Metadata provider '{key}' is disabled for this library.");
            }

            return [search];
        }

        var order = options.ProviderOrder.Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        return providers.OrderBy(provider => order.TryGetValue(provider.Key, out var index) ? index : int.MaxValue)
            .ThenBy(provider => provider.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private IReadOnlyList<IMetadataImageProvider> GetEnabledImageProviders(
        Core.MetadataMediaKind kind,
        EffectiveOptions options)
    {
        var order = options.ProviderOrder.Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        return _registry.ImageProviders(kind)
            .Where(provider => options.EnabledProviderKeys.Contains(provider.Key))
            .OrderBy(provider => order.TryGetValue(provider.Key, out var index) ? index : int.MaxValue)
            .ThenBy(provider => provider.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();
    }

    private async Task<Core.MetadataHierarchyContext?> BuildHierarchyAsync(
        MetadataItemSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        MetadataItemSnapshot? parent = null;
        MetadataItemSnapshot? topParent = null;
        if (snapshot.ParentId is { } parentId)
        {
            parent = await _store.GetItemSnapshotAsync(parentId, cancellationToken).ConfigureAwait(false);
        }

        if (snapshot.RootAncestorId is { } topParentId && topParentId != snapshot.ParentId)
        {
            topParent = await _store.GetItemSnapshotAsync(topParentId, cancellationToken).ConfigureAwait(false);
        }

        var kind = MetadataBusMapper.ToCoreKind(snapshot.ItemKind);
        var identityParent = kind is Core.MetadataMediaKind.TvEpisode or Core.MetadataMediaKind.TvSeason
            ? topParent ?? parent
            : parent ?? topParent;
        if (identityParent is null && snapshot.IndexNumber is null && snapshot.ParentIndexNumber is null)
        {
            return null;
        }

        return new Core.MetadataHierarchyContext(
            identityParent?.Name,
            identityParent?.ExternalIds.ToDictionary(
                value => value.ProviderKey,
                value => value.ExternalId,
                StringComparer.OrdinalIgnoreCase),
            SeasonNumber: kind switch
            {
                Core.MetadataMediaKind.TvEpisode => snapshot.ParentIndexNumber ?? parent?.IndexNumber,
                Core.MetadataMediaKind.TvSeason => snapshot.IndexNumber,
                _ => null
            },
            EpisodeNumber: kind == Core.MetadataMediaKind.TvEpisode ? snapshot.IndexNumber : null,
            DiscNumber: kind == Core.MetadataMediaKind.MusicTrack ? snapshot.ParentIndexNumber : null,
            TrackNumber: kind == Core.MetadataMediaKind.MusicTrack ? snapshot.IndexNumber : null);
    }

    private async Task EnsureProviderConfiguredAsync(
        IMetadataProvider provider,
        CancellationToken cancellationToken)
    {
        if (RequiresCredential(provider.Key) && string.IsNullOrWhiteSpace(
                await _credentials.GetCredentialAsync(provider.Key, cancellationToken).ConfigureAwait(false)))
        {
            throw new InvalidOperationException($"Metadata provider '{provider.DisplayName}' requires a credential.");
        }
    }

    private static List<string> GetWarnings(
        IDictionary<string, List<string>> warnings,
        string providerKey)
    {
        if (!warnings.TryGetValue(providerKey, out var values))
        {
            values = [];
            warnings[providerKey] = values;
        }

        return values;
    }

    private static void AddProviderWarning(
        ICollection<string> warnings,
        string providerName,
        bool isStale,
        string? warning)
    {
        if (isStale)
        {
            warnings.Add($"{providerName} returned cached metadata because its live service was unavailable.");
        }

        if (!string.IsNullOrWhiteSpace(warning))
        {
            warnings.Add(warning.StartsWith("CreditAssociation_", StringComparison.Ordinal) ? warning.Trim() : $"{providerName}: {warning.Trim()}");
        }
    }

    private async Task<MetadataItemSnapshot> RequireSnapshotAsync(
        Guid itemId,
        CancellationToken cancellationToken) =>
        await _store.GetItemSnapshotAsync(itemId, cancellationToken).ConfigureAwait(false)
        ?? throw new InvalidOperationException($"Media item '{itemId}' does not exist.");

    private static Core.MetadataMediaKind RequireSupportedKind(MetadataItemSnapshot snapshot)
        => RequireSupportedKind(snapshot.ItemKind);

    private static Core.MetadataMediaKind RequireSupportedKind(DataEnums.MediaItemKind itemKind)
    {
        var kind = MetadataBusMapper.ToCoreKind(itemKind);
        return kind == Core.MetadataMediaKind.Unknown
            ? throw new NotSupportedException($"Media item kind '{itemKind}' is not supported by metadata scraping.")
            : kind;
    }

    private static Core.MetadataMediaKind RequireSupportedKind(MediaLibrary library)
    {
        var kind = MetadataBusMapper.ToCoreKind(library.ItemKind);
        return kind == Core.MetadataMediaKind.Unknown
            ? throw new NotSupportedException($"Media library kind '{library.ItemKind}' is not supported by metadata scraping.")
            : kind;
    }

    private static Core.MetadataCandidate ToCoreCandidate(
        Core.MetadataDocument document,
        string providerKey,
        string providerItemId,
        Core.MetadataHierarchyContext? hierarchy,
        double providerScore)
    {
        var image = ExtractDocumentImages(document)
            .Where(candidate => candidate.Type == Core.MetadataImageType.Primary)
            .OrderByDescending(ImagePriority)
            .FirstOrDefault()?.Uri;
        return new Core.MetadataCandidate(
            providerKey,
            providerItemId,
            document.MediaKind,
            document[Core.MetadataField.Name].Get<string>() ?? providerItemId,
            document[Core.MetadataField.OriginalTitle].Get<string>(),
            document[Core.MetadataField.ProductionYear].Get<int?>(),
            document[Core.MetadataField.Overview].Get<string>(),
            image,
            document.ExternalIds,
            hierarchy,
            providerScore);
    }

    private static MetadataCandidate ToBusCandidate(
        ScoredMetadataCandidate scored,
        IReadOnlyList<string>? warnings = null)
    {
        var candidate = scored.Candidate;
        var externalIds = new Dictionary<string, string>(
            candidate.ExternalIds ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase)
        {
            [candidate.ProviderKey] = candidate.ProviderItemId
        };
        return new MetadataCandidate
        {
            ProviderKey = candidate.ProviderKey,
            ExternalId = candidate.ProviderItemId,
            Kind = MetadataBusMapper.ToBusKind(candidate.MediaKind),
            Name = candidate.Title,
            OriginalTitle = candidate.OriginalTitle,
            Year = candidate.Year,
            Overview = candidate.Overview,
            PrimaryImageUrl = candidate.ImageUri?.AbsoluteUri,
            MatchScore = scored.Score,
            IsExactIdMatch = scored.Classification == MetadataMatchClassification.ExactIdentifier,
            MatchReasons = scored.Reasons.Select(reason => reason.Description).ToArray(),
            ExternalIds = externalIds.Select(entry => new MetadataExternalId(
                entry.Key,
                entry.Value,
                entry.Key.Equals(candidate.ProviderKey, StringComparison.OrdinalIgnoreCase))).ToArray(),
            Warnings = warnings ?? []
        };
    }

    private static IEnumerable<Core.MetadataImageCandidate> ExtractDocumentImages(Core.MetadataDocument document)
    {
        foreach (var (field, type) in new[]
                 {
                     (Core.MetadataField.PrimaryImage, Core.MetadataImageType.Primary),
                     (Core.MetadataField.BackdropImages, Core.MetadataImageType.Backdrop),
                     (Core.MetadataField.ThumbImage, Core.MetadataImageType.Thumb),
                     (Core.MetadataField.LogoImage, Core.MetadataImageType.Logo),
                     (Core.MetadataField.BannerImage, Core.MetadataImageType.Banner)
                 })
        {
            var value = document[field];
            if (!value.IsProvided)
            {
                continue;
            }

            if (value.Value is Core.MetadataImageCandidate candidate)
            {
                yield return candidate.Type == type ? candidate : candidate with { Type = type };
            }
            else if (value.Value is IEnumerable<Core.MetadataImageCandidate> candidates)
            {
                foreach (var image in candidates)
                {
                    yield return image.Type == type ? image : image with { Type = type };
                }
            }
            else if (value.Value is Uri uri)
            {
                yield return new Core.MetadataImageCandidate(type, uri, document.Source.Key,
                    IsLocal: uri.IsFile || document.Source.Kind >= Core.MetadataSourceKind.LocalImage);
            }
            else if (value.Value is string text && Uri.TryCreate(text, UriKind.Absolute, out var parsed))
            {
                yield return new Core.MetadataImageCandidate(type, parsed, document.Source.Key,
                    IsLocal: parsed.IsFile || document.Source.Kind >= Core.MetadataSourceKind.LocalImage);
            }
        }
    }

    private static IReadOnlyList<Core.MetadataImageCandidate> NormalizeImages(
        IEnumerable<Core.MetadataImageCandidate> images,
        EffectiveOptions options)
    {
        var order = options.ProviderOrder.Select((key, index) => (key, index))
            .ToDictionary(pair => pair.key, pair => pair.index, StringComparer.OrdinalIgnoreCase);
        return images
            .Where(image => image.Uri.IsAbsoluteUri &&
                            (image.Uri.IsFile || image.Uri.Scheme.Equals(Uri.UriSchemeHttps,
                                StringComparison.OrdinalIgnoreCase)))
            .Where(image => !string.IsNullOrWhiteSpace(image.ProviderKey))
            .DistinctBy(image => $"{image.Type}\u001f{image.ProviderKey}\u001f{image.Uri.AbsoluteUri}",
                StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(ImagePriority)
            .ThenBy(image => order.TryGetValue(image.ProviderKey, out var index) ? index : int.MaxValue)
            .ThenByDescending(image => image.Score ?? 0)
            .ThenByDescending(image => (long)(image.Width ?? 0) * (image.Height ?? 0))
            .ThenBy(image => image.Uri.AbsoluteUri, StringComparer.Ordinal)
            .Take(100)
            .ToArray();
    }

    private static int ImagePriority(Core.MetadataImageCandidate image) =>
        image.ProviderKey.Equals(NfoMetadataProvider.ProviderKey, StringComparison.OrdinalIgnoreCase) ? 4 :
        image.IsLocal || image.ProviderKey.Equals("local-image", StringComparison.OrdinalIgnoreCase) ? 3 : 1;

    private static Models.MetadataImageCandidate ToBusImage(
        Core.MetadataImageCandidate image,
        bool selected) => new()
        {
            ProviderKey = image.ProviderKey,
            Url = image.Uri.AbsoluteUri,
            ImageType = image.Type.ToString(),
            Width = image.Width,
            Height = image.Height,
            Language = image.Language,
            Score = image.Score,
            IsSelected = selected
        };

    private static string? ResolveImageProviderId(
        string imageProviderKey,
        string selectedProviderKey,
        string selectedId,
        Core.MetadataDocument document,
        Core.MetadataHierarchyContext? hierarchy)
    {
        if (imageProviderKey.Equals(selectedProviderKey, StringComparison.OrdinalIgnoreCase))
        {
            return selectedId;
        }

        if (imageProviderKey.Equals(CoverArtArchiveImageProvider.ProviderKey, StringComparison.OrdinalIgnoreCase))
        {
            return TryGetIgnoreCase(document.ExternalIds, MusicBrainzMetadataProvider.ProviderKey, out var id)
                ? id
                : TryGetIgnoreCase(hierarchy?.ParentExternalIds, MusicBrainzMetadataProvider.ProviderKey, out id)
                    ? id
                    : null;
        }

        return TryGetIgnoreCase(document.ExternalIds, imageProviderKey, out var providerId)
            ? providerId
            : null;
    }

    private static MetadataItemEditor ToEditor(MetadataItemSnapshot snapshot)
    {
        var locks = snapshot.FieldLocks
            .Select(value => MetadataBusMapper.TryToBusField(value.Field, out var field)
                ? field
                : (MetadataField?)null)
            .Where(field => field is not null)
            .Select(field => field!.Value)
            .ToHashSet();
        var sources = snapshot.FieldSources
            .Select(value => MetadataBusMapper.TryToBusField(value.Field, out var field)
                ? new KeyValuePair<MetadataField, string>(
                    field,
                    value.ProviderKey ?? MetadataBusMapper.ToBusSource(value.SourceKind).ToString())
                : (KeyValuePair<MetadataField, string>?)null)
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToDictionary(value => value.Key, value => value.Value);
        return new MetadataItemEditor
        {
            ItemId = snapshot.ItemId,
            Kind = MetadataBusMapper.ToBusKind(snapshot.ItemKind),
            Name = snapshot.Name,
            SortName = snapshot.SortName,
            OriginalTitle = snapshot.OriginalTitle,
            Overview = snapshot.Overview,
            Tagline = snapshot.Tagline,
            OfficialRating = snapshot.OfficialRating,
            ProductionYear = snapshot.ProductionYear,
            PremiereDate = ToDateTimeOffset(snapshot.PremiereDate),
            ReleaseDate = ToDateTimeOffset(snapshot.ReleaseDate),
            Artist = snapshot.Artist,
            Album = snapshot.Album,
            ExistingAlbumId = snapshot.ExistingAlbumId,
            IndexNumber = snapshot.IndexNumber,
            ParentIndexNumber = snapshot.ParentIndexNumber,
            EpisodeNumberText = snapshot.EpisodeNumberText,
            EpisodeType = snapshot.EpisodeType,
            AirsBeforeSeasonNumber = snapshot.AirsBeforeSeasonNumber,
            AirsBeforeEpisodeNumber = snapshot.AirsBeforeEpisodeNumber,
            AirsAfterSeasonNumber = snapshot.AirsAfterSeasonNumber,
            AirsAfterEpisodeNumber = snapshot.AirsAfterEpisodeNumber,
            Genres = snapshot.Genres,
            Tags = snapshot.Tags,
            Studios = snapshot.Studios.Select(x => new MetadataStudioSelection(x.Name, x.StudioId, x.NewDraftId, x.ProviderKey, x.ResourceType, x.ExternalId, x.Disambiguation)).ToArray(),
            ExternalIds = snapshot.ExternalIds.Select(value => new MetadataExternalId(
                value.ProviderKey,
                value.ExternalId,
                value.IsPrimary, value.ResourceType)).ToArray(),
            LockedFields = locks,
            FieldSources = sources,
            Revision = snapshot.Revision,
            RelatedRevisions = snapshot.RelatedRevisions,
            LibraryRevisions = snapshot.LibraryRevisions,
            LastRefreshedAt = snapshot.DateLastRefreshed
        };
    }

    private static MetadataRefreshJobSummary ToJobSummary(Koukei.Data.Dtos.MetadataRefreshJobCard job) => new()
    {
        Id = job.Id, LibraryId = job.MediaLibraryId, Status = ToBusStatus(job.Status), TotalCount = job.TotalItems,
        CompletedCount = job.CompletedItems, AwaitingConfirmationCount = job.AmbiguousItems, FailedCount = job.FailedItems,
        CreatedAt = job.CreatedAt, CompletedAt = job.CompletedAt, Error = job.ErrorMessage
    };

    private static MetadataRefreshJobSummary ToJobSummary(Koukei.Data.Dtos.MetadataRefreshJobDetailSnapshot job) => new()
    {
        Id = job.Id,
        LibraryId = job.MediaLibraryId,
        Status = ToBusStatus(job.Status),
        TotalCount = job.TotalItems,
        CompletedCount = job.CompletedItems,
        AwaitingConfirmationCount = job.AmbiguousItems,
        FailedCount = job.FailedItems,
        CreatedAt = job.CreatedAt,
        CompletedAt = job.CompletedAt,
        Error = job.ErrorMessage
    };

    private static MetadataJobStatus ToBusStatus(DataEnums.MetadataRefreshJobStatus status) => status switch
    {
        DataEnums.MetadataRefreshJobStatus.Pending => MetadataJobStatus.Pending,
        DataEnums.MetadataRefreshJobStatus.Running => MetadataJobStatus.Running,
        DataEnums.MetadataRefreshJobStatus.Completed => MetadataJobStatus.Completed,
        DataEnums.MetadataRefreshJobStatus.CompletedWithErrors => MetadataJobStatus.PartiallyCompleted,
        DataEnums.MetadataRefreshJobStatus.Failed => MetadataJobStatus.Failed,
        DataEnums.MetadataRefreshJobStatus.Canceled => MetadataJobStatus.Canceled,
        DataEnums.MetadataRefreshJobStatus.Interrupted => MetadataJobStatus.Interrupted,
        _ => MetadataJobStatus.Failed
    };

    private static MetadataJobItemStatus ToBusStatus(DataEnums.MetadataRefreshItemStatus status) => status switch
    {
        DataEnums.MetadataRefreshItemStatus.Pending => MetadataJobItemStatus.Pending,
        DataEnums.MetadataRefreshItemStatus.Searching => MetadataJobItemStatus.Searching,
        DataEnums.MetadataRefreshItemStatus.AwaitingConfirmation => MetadataJobItemStatus.AwaitingConfirmation,
        DataEnums.MetadataRefreshItemStatus.Applying => MetadataJobItemStatus.Applying,
        DataEnums.MetadataRefreshItemStatus.Completed => MetadataJobItemStatus.Completed,
        DataEnums.MetadataRefreshItemStatus.Skipped => MetadataJobItemStatus.Skipped,
        DataEnums.MetadataRefreshItemStatus.Failed => MetadataJobItemStatus.Failed,
        DataEnums.MetadataRefreshItemStatus.Canceled => MetadataJobItemStatus.Canceled,
        _ => MetadataJobItemStatus.Failed
    };

    private static Core.MetadataApplyMode ToCoreMode(MetadataApplyMode mode) => mode switch
    {
        MetadataApplyMode.FillMissing => Core.MetadataApplyMode.FillMissing,
        MetadataApplyMode.UpdateIdentified => Core.MetadataApplyMode.UpdateIdentified,
        MetadataApplyMode.ReplaceSelected => Core.MetadataApplyMode.ReplaceWithConfirmation,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unknown metadata apply mode.")
    };

    private static DataEnums.MetadataImageRefreshPolicy ToDataImagePolicy(MetadataImagePolicy policy) => policy switch
    {
        MetadataImagePolicy.KeepExisting => DataEnums.MetadataImageRefreshPolicy.KeepExisting,
        MetadataImagePolicy.FillMissing => DataEnums.MetadataImageRefreshPolicy.FillMissing,
        MetadataImagePolicy.ReplaceSelected => DataEnums.MetadataImageRefreshPolicy.ReplaceSelectedTypes,
        _ => throw new ArgumentOutOfRangeException(nameof(policy), policy, "Unknown metadata image policy.")
    };

    private static DataEnums.LinkedImageType ToDataImageType(Core.MetadataImageType type) => type switch
    {
        Core.MetadataImageType.Primary => DataEnums.LinkedImageType.Primary,
        Core.MetadataImageType.Backdrop => DataEnums.LinkedImageType.Backdrop,
        Core.MetadataImageType.Thumb => DataEnums.LinkedImageType.Thumb,
        Core.MetadataImageType.Logo => DataEnums.LinkedImageType.Logo,
        Core.MetadataImageType.Banner => DataEnums.LinkedImageType.Banner,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown image type.")
    };

    private static Core.MetadataImageType ToCoreImageType(DataEnums.LinkedImageType type) => type switch
    {
        DataEnums.LinkedImageType.Primary => Core.MetadataImageType.Primary,
        DataEnums.LinkedImageType.Backdrop => Core.MetadataImageType.Backdrop,
        DataEnums.LinkedImageType.Thumb => Core.MetadataImageType.Thumb,
        DataEnums.LinkedImageType.Logo => Core.MetadataImageType.Logo,
        DataEnums.LinkedImageType.Banner => Core.MetadataImageType.Banner,
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown image type.")
    };

    private static bool CanPersist(DataEnums.MediaItemKind kind, Core.MetadataField field)
    {
        if (!MetadataBusMapper.TryToBusField(field, out _))
        {
            return false;
        }

        return field switch
        {
            Core.MetadataField.Artist => StoresAudioFields(kind) || kind == DataEnums.MediaItemKind.MusicAlbum,
            Core.MetadataField.Album => StoresAudioFields(kind),
            Core.MetadataField.EpisodeNumberText or Core.MetadataField.EpisodeType or Core.MetadataField.AirsBeforeSeasonNumber or Core.MetadataField.AirsBeforeEpisodeNumber or Core.MetadataField.AirsAfterSeasonNumber or Core.MetadataField.AirsAfterEpisodeNumber => kind == DataEnums.MediaItemKind.TvEpisode,
            Core.MetadataField.PremiereDate => kind is DataEnums.MediaItemKind.Movie or DataEnums.MediaItemKind.TvEpisode,
            Core.MetadataField.ReleaseDate => kind is DataEnums.MediaItemKind.Music or
                DataEnums.MediaItemKind.MusicAlbum or DataEnums.MediaItemKind.AudioBook,
            Core.MetadataField.PrimaryImage or Core.MetadataField.BackdropImages or
                Core.MetadataField.ThumbImage or Core.MetadataField.LogoImage or
                Core.MetadataField.BannerImage => false,
            _ => true
        };
    }

    private static bool StoresAudioFields(DataEnums.MediaItemKind kind) => kind is
        DataEnums.MediaItemKind.Audio or
        DataEnums.MediaItemKind.AudioRecording or
        DataEnums.MediaItemKind.Music or
        DataEnums.MediaItemKind.AudioBook or
        DataEnums.MediaItemKind.RadioEpisode;

    private static MetadataValue<IReadOnlyList<MetadataRatingValue>> BuildRatingValue(
        MetadataItemSnapshot snapshot,
        IReadOnlyDictionary<Core.MetadataField, Koukei.Metadata.Merging.MetadataFieldChange> changes)
    {
        if (!changes.TryGetValue(Core.MetadataField.CommunityRating, out var change))
        {
            return default;
        }

        var source = change.ProposedSource.Key;
        var ratings = snapshot.Ratings
            .Where(value => !value.Source.Equals(source, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var value = ToNullableDouble(change.ProposedValue.Value);
        if (value is not null)
        {
            ratings.Add(new MetadataRatingValue(source, (float)value.Value));
        }

        return MetadataValue<IReadOnlyList<MetadataRatingValue>>.From(ratings);
    }

    private static MetadataValue<T> CoreValue<T>(
        IReadOnlyDictionary<Core.MetadataField, Koukei.Metadata.Merging.MetadataFieldChange> changes,
        Core.MetadataField field,
        Func<object?, T> convert) =>
        changes.TryGetValue(field, out var change)
            ? MetadataValue<T>.From(convert(change.ProposedValue.Value))
            : default;

    private static MetadataValue<T> EditorValue<T>(
        MetadataEditRequest request,
        MetadataField field,
        T value) => request.ChangedFields.Contains(field) ? MetadataValue<T>.From(value) : default;

    private static IReadOnlyList<MetadataExternalId> NormalizeExternalIds(
        IEnumerable<MetadataExternalId> externalIds)
    {
        ArgumentNullException.ThrowIfNull(externalIds);
        var result = new Dictionary<string, MetadataExternalId>(StringComparer.OrdinalIgnoreCase);
        foreach (var value in externalIds)
        {
            if (string.IsNullOrWhiteSpace(value.ProviderKey) || string.IsNullOrWhiteSpace(value.Value))
            {
                throw new ArgumentException("External identifier keys and values cannot be empty.", nameof(externalIds));
            }

            var key = value.ProviderKey.Trim().ToLowerInvariant();
            var id = value.Value.Trim();
            if (result.TryGetValue(key, out var existing) &&
                !existing.Value.Equals(id, StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException($"External identifier provider '{key}' was supplied more than once.",
                    nameof(externalIds));
            }

            var resourceType = value.ResourceType?.Trim().ToLowerInvariant();
            if (resourceType is not null && (resourceType.Length == 0 || resourceType.Length > 128))
                throw new ArgumentException("External identifier resource types must contain 1 to 128 characters.", nameof(externalIds));
            if (existing?.ResourceType is not null && resourceType is not null && existing.ResourceType != resourceType)
                throw new ArgumentException($"External identifier provider '{key}' has conflicting resource types.", nameof(externalIds));
            result[key] = new MetadataExternalId(key, id, value.IsPrimary, resourceType ?? existing?.ResourceType);
        }

        return result.Values.OrderBy(value => value.ProviderKey, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static IReadOnlyList<string> NormalizeNames(IEnumerable<string> values) => values
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Select(value => value.Trim())
        .Distinct(StringComparer.CurrentCultureIgnoreCase)
        .ToArray();

    private static string CreateFingerprint(
        PreviewPayload payload,
        MetadataApplyMode mode,
        MetadataImagePolicy imagePolicy)
    {
        var canonical = new
        {
            item = payload.Snapshot.ItemId,
            provider = payload.Candidate.ProviderKey,
            externalId = payload.Candidate.ProviderItemId,
            language = payload.Language,
            region = payload.Region,
            mode,
            imagePolicy,
            options = new
            {
                payload.Options.ReadLocalNfo,
                payload.Options.WriteLocalNfo,
                payload.Options.DiscoverLocalImages,
                enabled = payload.Options.EnabledProviderKeys.Order(StringComparer.OrdinalIgnoreCase),
                order = payload.Options.ProviderOrder
            },
            documents = payload.Documents.Select(document => new
            {
                kind = document.MediaKind,
                sourceKind = document.Source.Kind,
                source = document.Source.Key,
                sourceId = document.Source.ExternalId,
                fields = document.Fields.OrderBy(entry => entry.Key).Select(entry => new
                {
                    field = entry.Key,
                    provided = entry.Value.IsProvided,
                    value = CanonicalValue(entry.Value.Value)
                }),
                externalIds = document.ExternalIds.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            }),
            images = payload.Images.OrderBy(image => image.Type)
                .ThenBy(image => image.ProviderKey, StringComparer.OrdinalIgnoreCase)
                .ThenBy(image => image.Uri.AbsoluteUri, StringComparer.Ordinal)
                .Select(image => new
                {
                    type = image.Type,
                    provider = image.ProviderKey,
                    url = image.Uri.AbsoluteUri,
                    image.Language,
                    image.Width,
                    image.Height,
                    image.Score,
                    image.ContentHash,
                    image.FileSize,
                    image.IsLocal
                })
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(canonical);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static object? CanonicalValue(object? value) => value switch
    {
        null => null,
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateTimeOffset date => date.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        TimeSpan duration => duration.Ticks,
        Core.MetadataImageCandidate image => CanonicalImage(image),
        IEnumerable<Core.MetadataImageCandidate> images => images.Select(CanonicalImage).ToArray(),
        Core.MetadataPerson person => CanonicalPerson(person),
        IEnumerable<Core.MetadataPerson> people => people.Select(CanonicalPerson).ToArray(),
        IEnumerable<string> strings => strings.ToArray(),
        IEnumerable items => items.Cast<object?>().Select(CanonicalValue).ToArray(),
        _ => value
    };

    private static object CanonicalImage(Core.MetadataImageCandidate image) => new
    {
        image.Type,
        url = image.Uri.AbsoluteUri,
        image.ProviderKey,
        image.Language,
        image.Width,
        image.Height,
        image.Score,
        image.ContentHash,
        image.FileSize,
        image.IsLocal
    };

    private static object CanonicalPerson(Core.MetadataPerson person) => new
    {
        person.Name,
        person.Kind,
        person.Role,
        person.SortOrder,
        person.CreditedAs,
        person.LocalPersonId,
        person.LocalDatabaseId,
        ids = person.ProviderIds?.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
    };

    private static bool RequiresCredential(string providerKey) =>
        providerKey.Equals(TmdbMetadataProvider.ProviderKey, StringComparison.OrdinalIgnoreCase);

    private static bool IsCompatibleStructure(
        Core.MetadataMediaKind itemKind,
        Core.MetadataStructureKind structureKind) => itemKind switch
    {
        Core.MetadataMediaKind.MusicTrack => structureKind == Core.MetadataStructureKind.MusicAlbum,
        Core.MetadataMediaKind.AudioBook => structureKind == Core.MetadataStructureKind.AudioBookSeries,
        Core.MetadataMediaKind.RadioEpisode => structureKind == Core.MetadataStructureKind.Radio,
        Core.MetadataMediaKind.Movie => structureKind == Core.MetadataStructureKind.MovieSeries,
        Core.MetadataMediaKind.TvEpisode => structureKind is
            Core.MetadataStructureKind.TvSeries or Core.MetadataStructureKind.TvSeason,
        _ => false
    };

    private static MediaCollectionKind ToBusStructureKind(Core.MetadataStructureKind kind) => kind switch
    {
        Core.MetadataStructureKind.MusicAlbum => MediaCollectionKind.MusicAlbum,
        Core.MetadataStructureKind.AudioBookSeries => MediaCollectionKind.AudioBookSeries,
        Core.MetadataStructureKind.Radio => MediaCollectionKind.Radio,
        Core.MetadataStructureKind.MovieSeries => MediaCollectionKind.MovieSeries,
        Core.MetadataStructureKind.TvSeason => MediaCollectionKind.TvSeason,
        Core.MetadataStructureKind.TvSeries => MediaCollectionKind.TvSeries,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown metadata structure kind.")
    };

    private static void ValidatePreviewRequest(MetadataPreviewRequest request)
    {
        if (request.ItemId == Guid.Empty)
        {
            throw new ArgumentException("A media item ID is required.", nameof(request));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(request.ProviderKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ExternalId);
        _ = ToCoreMode(request.Mode);
        _ = ToDataImagePolicy(request.ImagePolicy);
    }

    private static void ValidateSelectedFields(IEnumerable<MetadataField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        foreach (var field in fields)
        {
            if (!Enum.IsDefined(field))
            {
                throw new ArgumentOutOfRangeException(nameof(fields), field, "Unknown metadata field.");
            }
        }
    }

    private static void ValidateEditorValues(MetadataItemSnapshot snapshot, MetadataEditRequest request)
    {
        if (request.ChangedFields.Contains(MetadataField.Name) && string.IsNullOrWhiteSpace(request.Item.Name))
        {
            throw new ArgumentException("A media item name cannot be empty.", nameof(request));
        }

        if (request.Item.ProductionYear is < 0 || request.Item.IndexNumber is < 0 ||
            request.Item.ParentIndexNumber is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(request), "Years and index numbers cannot be negative.");
        }

        if (!StoresAudioFields(snapshot.ItemKind) &&
            (request.ChangedFields.Contains(MetadataField.Album) ||
             snapshot.ItemKind != DataEnums.MediaItemKind.MusicAlbum && request.ChangedFields.Contains(MetadataField.Artist)))
        {
            throw new InvalidOperationException("Artist and album fields are only valid for audio items.");
        }

        if (request.ChangedFields.Contains(MetadataField.PremiereDate) &&
            snapshot.ItemKind is not DataEnums.MediaItemKind.Movie and not DataEnums.MediaItemKind.TvEpisode)
        {
            throw new InvalidOperationException("This media kind does not store a premiere date.");
        }

        if (request.ChangedFields.Contains(MetadataField.ReleaseDate) &&
            snapshot.ItemKind is not DataEnums.MediaItemKind.Music and
            not DataEnums.MediaItemKind.MusicAlbum and not DataEnums.MediaItemKind.AudioBook)
        {
            throw new InvalidOperationException("This media kind does not store a release date.");
        }
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? ToNullableInt(object? value) => value switch
    {
        null => null,
        int number => number,
        long number when number is >= int.MinValue and <= int.MaxValue => (int)number,
        IConvertible convertible => convertible.ToInt32(CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("Provider returned an invalid integer metadata value.")
    };

    private static double? ToNullableDouble(object? value) => value switch
    {
        null => null,
        double number => number,
        float number => number,
        decimal number => (double)number,
        IConvertible convertible => convertible.ToDouble(CultureInfo.InvariantCulture),
        _ => throw new InvalidDataException("Provider returned an invalid rating value.")
    };

    private static DateOnly? ToDateOnly(object? value) => value switch
    {
        null => null,
        DateOnly date => date,
        DateTimeOffset date => DateOnly.FromDateTime(date.UtcDateTime),
        DateTime date => DateOnly.FromDateTime(date),
        string text when DateOnly.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) => date,
        _ => throw new InvalidDataException("Provider returned an invalid date metadata value.")
    };

    private static DateOnly? ToDateOnly(DateTimeOffset? value) =>
        value is null ? null : DateOnly.FromDateTime(value.Value.UtcDateTime);

    private static DateTimeOffset? ToDateTimeOffset(DateOnly? value) => value is null
        ? null
        : new DateTimeOffset(value.Value.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

    private static IReadOnlyList<string> ToStrings(object? value) => value switch
    {
        null => [],
        IEnumerable<string> strings => strings.ToArray(),
        string text => [text],
        _ => throw new InvalidDataException("Provider returned an invalid list metadata value.")
    };

    private static bool TryGetIgnoreCase(
        IReadOnlyDictionary<string, string>? values,
        string key,
        out string value)
    {
        if (values is not null)
        {
            if (values.TryGetValue(key, out value!))
            {
                return true;
            }

            foreach (var entry in values)
            {
                if (entry.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                {
                    value = entry.Value;
                    return true;
                }
            }
        }

        value = string.Empty;
        return false;
    }

    private sealed record PreviewPayload(
        MetadataItemSnapshot Snapshot,
        EffectiveOptions Options,
        IReadOnlyList<Core.MetadataDocument> Documents,
        Core.MetadataDocument RemoteDocument,
        Core.MetadataCandidate Candidate,
        IReadOnlyList<Core.MetadataImageCandidate> Images,
        Core.MetadataHierarchyContext? Hierarchy,
        string Language,
        string Region,
        IReadOnlyList<string> Warnings);

    private sealed record EffectiveOptions(
        string Language,
        string Region,
        IReadOnlySet<string> EnabledProviderKeys,
        IReadOnlyList<string> ProviderOrder,
        bool ReadLocalNfo,
        bool WriteLocalNfo,
        bool DiscoverLocalImages,
        bool AutomaticallySearchAfterImport,
        bool AutomaticallyApplyExactMatches,
        bool AutomaticallyApplyHighConfidenceMatches,
        double HighConfidenceThreshold,
        double MinimumScoreGap,
        MetadataImagePolicy ImagePolicy);

    private sealed record PreparedImageChanges(
        IReadOnlyList<MetadataImageWrite> Writes,
        IReadOnlyList<MetadataImageSlot> Removals,
        Core.MetadataSource? Source)
    {
        public static PreparedImageChanges Empty { get; } = new([], [], null);
    }
}


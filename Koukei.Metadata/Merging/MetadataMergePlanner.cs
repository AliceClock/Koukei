using Koukei.Metadata.Models;

namespace Koukei.Metadata.Merging;

public enum MetadataMergeDisposition
{
    Apply = 0,
    Unchanged,
    NotProvided,
    Locked,
    ExistingValuePresent,
    ExistingSourceHasPriority,
    IdentityMismatch,
    ConfirmationRequired,
    ExplicitClearBlocked,
    MediaKindMismatch
}

public sealed record MetadataFieldProvenance(
    MetadataField Field,
    MetadataSource Source,
    DateTimeOffset AppliedAt,
    string? PayloadHash = null);

public sealed record MetadataFieldChange(
    MetadataField Field,
    MetadataValue CurrentValue,
    MetadataValue ProposedValue,
    MetadataSource ProposedSource,
    MetadataMergeDisposition Disposition,
    string Explanation)
{
    public bool WillApply => Disposition == MetadataMergeDisposition.Apply;
}

public sealed record MetadataExternalIdChange(
    string ProviderKey,
    string? CurrentId,
    string ProposedId,
    MetadataSource ProposedSource,
    MetadataMergeDisposition Disposition,
    string Explanation)
{
    public bool WillApply => Disposition == MetadataMergeDisposition.Apply;
}

public sealed record MetadataMergeOptions(
    MetadataApplyMode Mode,
    IReadOnlySet<MetadataField>? LockedFields = null,
    IReadOnlySet<MetadataField>? ConfirmedFields = null,
    bool OverrideLockedFields = false,
    bool AllowExplicitClears = false,
    bool PreserveHigherPrioritySources = true);

public sealed class MetadataMergePlan
{
    public MetadataMergePlan(
        MetadataDocument current,
        IReadOnlyList<MetadataFieldChange> fieldChanges,
        IReadOnlyList<MetadataExternalIdChange> externalIdChanges)
    {
        Current = current;
        FieldChanges = fieldChanges;
        ExternalIdChanges = externalIdChanges;
    }

    public MetadataDocument Current { get; }

    public IReadOnlyList<MetadataFieldChange> FieldChanges { get; }

    public IReadOnlyList<MetadataExternalIdChange> ExternalIdChanges { get; }

    public bool HasChanges => FieldChanges.Any(change => change.WillApply) ||
                              ExternalIdChanges.Any(change => change.WillApply);

    /// <summary>
    /// Materializes the reviewed plan in memory. Persistence and optimistic-concurrency checks are
    /// intentionally owned by the application layer.
    /// </summary>
    public MetadataDocument Materialize(MetadataSource resultSource)
    {
        ArgumentNullException.ThrowIfNull(resultSource);
        var fields = Current.Fields.ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var change in FieldChanges.Where(change => change.WillApply))
        {
            fields[change.Field] = change.ProposedValue;
        }

        var externalIds = new Dictionary<string, string>(Current.ExternalIds, StringComparer.OrdinalIgnoreCase);
        foreach (var change in ExternalIdChanges.Where(change => change.WillApply))
        {
            externalIds[change.ProviderKey] = change.ProposedId;
        }

        return new MetadataDocument(Current.MediaKind, resultSource, fields, externalIds);
    }
}

/// <summary>
/// Produces a deterministic, reviewable merge plan. It never persists data and never interprets a
/// missing provider field as a request to clear an existing value.
/// </summary>
public sealed class MetadataMergePlanner
{
    public MetadataMergePlan Plan(
        MetadataDocument current,
        IEnumerable<MetadataDocument> incomingDocuments,
        MetadataMergeOptions options,
        IReadOnlyDictionary<MetadataField, MetadataFieldProvenance>? provenance = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(incomingDocuments);
        ArgumentNullException.ThrowIfNull(options);

        var incoming = incomingDocuments.ToArray();
        var winningFields = SelectWinningFields(incoming);
        var changes = new List<MetadataFieldChange>();
        foreach (var field in winningFields.Keys.OrderBy(field => field))
        {
            var proposal = winningFields[field];
            var currentValue = current[field];
            changes.Add(EvaluateField(current, field, currentValue, proposal.Document, proposal.Value, options, provenance));
        }

        var externalIdChanges = EvaluateExternalIds(current, incoming, options);
        return new MetadataMergePlan(current, changes, externalIdChanges);
    }

    private static Dictionary<MetadataField, ProposedField> SelectWinningFields(
        IEnumerable<MetadataDocument> documents)
    {
        var result = new Dictionary<MetadataField, ProposedField>();
        foreach (var document in documents)
        {
            foreach (var entry in document.Fields)
            {
                if (!entry.Value.IsProvided)
                {
                    continue;
                }

                if (!result.TryGetValue(entry.Key, out var existing) || IsPreferred(document.Source, existing.Document.Source))
                {
                    result[entry.Key] = new ProposedField(document, entry.Value);
                }
            }
        }

        return result;
    }

    private static MetadataFieldChange EvaluateField(
        MetadataDocument current,
        MetadataField field,
        MetadataValue currentValue,
        MetadataDocument incomingDocument,
        MetadataValue proposedValue,
        MetadataMergeOptions options,
        IReadOnlyDictionary<MetadataField, MetadataFieldProvenance>? provenance)
    {
        if (incomingDocument.MediaKind != current.MediaKind)
        {
            return Decision(MetadataMergeDisposition.MediaKindMismatch, "Incoming metadata has a different media kind.");
        }

        if (!proposedValue.IsProvided)
        {
            return Decision(MetadataMergeDisposition.NotProvided, "The provider did not supply this field.");
        }

        if (!options.OverrideLockedFields && options.LockedFields?.Contains(field) == true)
        {
            return Decision(MetadataMergeDisposition.Locked, "The field is locked.");
        }

        if (MetadataValue.ValuesEqual(currentValue.Value, proposedValue.Value) &&
            currentValue.IsProvided == proposedValue.IsProvided)
        {
            return Decision(MetadataMergeDisposition.Unchanged, "The values are equal.");
        }

        if (options.Mode == MetadataApplyMode.FillMissing && !currentValue.IsEmpty && currentValue.IsProvided)
        {
            return Decision(MetadataMergeDisposition.ExistingValuePresent, "Fill-missing mode preserves existing values.");
        }

        if (options.Mode == MetadataApplyMode.UpdateIdentified &&
            incomingDocument.Source.Kind == MetadataSourceKind.RemoteProvider &&
            !HasMatchingIdentity(current, incomingDocument))
        {
            return Decision(MetadataMergeDisposition.IdentityMismatch, "Update mode requires a matching provider identifier.");
        }

        if (options.Mode == MetadataApplyMode.ReplaceWithConfirmation &&
            options.ConfirmedFields?.Contains(field) != true)
        {
            return Decision(MetadataMergeDisposition.ConfirmationRequired, "Replacement requires field confirmation.");
        }

        if (proposedValue.IsEmpty && !currentValue.IsEmpty &&
            !(options.Mode == MetadataApplyMode.ReplaceWithConfirmation && options.AllowExplicitClears))
        {
            return Decision(MetadataMergeDisposition.ExplicitClearBlocked, "An explicit clear is only allowed by confirmed replacement.");
        }

        if (options.PreserveHigherPrioritySources &&
            provenance?.TryGetValue(field, out var existingSource) == true &&
            existingSource.Source.Kind > incomingDocument.Source.Kind &&
            options.Mode != MetadataApplyMode.ReplaceWithConfirmation)
        {
            return Decision(MetadataMergeDisposition.ExistingSourceHasPriority, "The current field came from a higher-priority source.");
        }

        return Decision(MetadataMergeDisposition.Apply, "The proposed value is safe to apply.");

        MetadataFieldChange Decision(MetadataMergeDisposition disposition, string explanation) =>
            new(field, currentValue, proposedValue, incomingDocument.Source, disposition, explanation);
    }

    private static IReadOnlyList<MetadataExternalIdChange> EvaluateExternalIds(
        MetadataDocument current,
        IEnumerable<MetadataDocument> documents,
        MetadataMergeOptions options)
    {
        var proposed = new Dictionary<string, (string Value, MetadataSource Source)>(StringComparer.OrdinalIgnoreCase);
        foreach (var document in documents.OrderBy(document => document.Source.Kind))
        {
            foreach (var entry in document.ExternalIds)
            {
                if (!string.IsNullOrWhiteSpace(entry.Key) && !string.IsNullOrWhiteSpace(entry.Value))
                {
                    proposed[entry.Key] = (entry.Value, document.Source);
                }
            }

            if (!string.IsNullOrWhiteSpace(document.Source.ExternalId))
            {
                proposed[document.Source.Key] = (document.Source.ExternalId, document.Source);
            }
        }

        var changes = new List<MetadataExternalIdChange>();
        foreach (var entry in proposed.OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase))
        {
            current.ExternalIds.TryGetValue(entry.Key, out var currentId);
            MetadataMergeDisposition disposition;
            string explanation;
            if (string.Equals(currentId, entry.Value.Value, StringComparison.OrdinalIgnoreCase))
            {
                disposition = MetadataMergeDisposition.Unchanged;
                explanation = "The provider identifier is unchanged.";
            }
            else if (currentId is null)
            {
                disposition = MetadataMergeDisposition.Apply;
                explanation = "A missing provider identifier will be added.";
            }
            else if (options.Mode == MetadataApplyMode.ReplaceWithConfirmation &&
                     options.ConfirmedFields?.Contains(MetadataField.ProviderIds) == true)
            {
                disposition = MetadataMergeDisposition.Apply;
                explanation = "The provider identifier replacement was confirmed.";
            }
            else
            {
                disposition = MetadataMergeDisposition.IdentityMismatch;
                explanation = "An existing provider identifier cannot be silently replaced.";
            }

            changes.Add(new MetadataExternalIdChange(
                entry.Key,
                currentId,
                entry.Value.Value,
                entry.Value.Source,
                disposition,
                explanation));
        }

        return changes;
    }

    private static bool HasMatchingIdentity(MetadataDocument current, MetadataDocument incoming)
    {
        if (!string.IsNullOrWhiteSpace(incoming.Source.ExternalId) &&
            current.ExternalIds.TryGetValue(incoming.Source.Key, out var currentId) &&
            currentId.Equals(incoming.Source.ExternalId, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return incoming.ExternalIds.Any(entry =>
            current.ExternalIds.TryGetValue(entry.Key, out var currentValue) &&
            currentValue.Equals(entry.Value, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsPreferred(MetadataSource candidate, MetadataSource existing)
    {
        if (candidate.Kind != existing.Kind)
        {
            return candidate.Kind > existing.Kind;
        }

        return (candidate.RetrievedAt ?? DateTimeOffset.MinValue) >=
               (existing.RetrievedAt ?? DateTimeOffset.MinValue);
    }

    private sealed record ProposedField(MetadataDocument Document, MetadataValue Value);
}

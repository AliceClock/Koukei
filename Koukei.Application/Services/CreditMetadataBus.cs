using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Koukei.Application.Models;
using Koukei.Data.Dtos;
using Koukei.Data.Services;
using Koukei.Metadata.Infrastructure;
using Koukei.Metadata.Models;
using Koukei.Metadata.Providers;
using MetadataImageCandidate = Koukei.Metadata.Models.MetadataImageCandidate;
using MetadataImageType = Koukei.Metadata.Models.MetadataImageType;

namespace Koukei.Application.Services;

internal sealed class CreditMetadataBus(CreditMetadataStore store, IEnumerable<ICreditMetadataProvider> providers, MediaContentChangeNotifier changes,
    IMetadataImageStore? imageStore = null) : ICreditMetadataBus
{
    public async Task<CreditMetadataEditor?> GetEditorAsync(CreditTarget target, CancellationToken cancellationToken = default)
    {
        target.Validate();
        var value = await store.ReadAsync(IsPerson(target), target.EntityId, cancellationToken);
        return value is null ? null : new(target, value.Name, value.Revision, value.Overview, value.PortraitPath, value.BackgroundPath,
            value.Links.Select(x => new CreditExternalLink(x.Label, x.Url)).ToArray(),
            value.Identities.Select(x => new CreditMetadataIdentity(x.ProviderKey, x.ResourceType, x.ExternalId, x.CanonicalUrl)).ToArray(),
            value.Fields.Select(x => new CreditMetadataFieldState((CreditMetadataField)x.Field, x.IsLocked, x.IsManual, x.ProviderKey)).ToArray());
    }

    public async Task<IReadOnlyList<CreditMetadataCandidate>> SearchAsync(CreditTarget target, string providerKey, string query, string language, CancellationToken cancellationToken = default)
    {
        await RequireEditor(target, cancellationToken);
        var results = await Provider(providerKey).SearchCreditsAsync(IsPerson(target), query, language, cancellationToken);
        return results.Select(Map).ToArray();
    }

    public async Task<CreditMetadataPreview> PreviewAsync(CreditTarget target, CreditMetadataIdentity identity, string language, CancellationToken cancellationToken = default)
    {
        var editor = await RequireEditor(target, cancellationToken);
        ValidateIdentity(target, identity, editor);
        var document = await Provider(identity.ProviderKey).FetchCreditAsync(IsPerson(target), identity.ExternalId, language, cancellationToken);
        return Preview(editor, document, language);
    }

    public async Task ApplyAsync(CreditMetadataPreview preview, IReadOnlySet<CreditMetadataField> fields, bool overwriteProtected = false, CancellationToken cancellationToken = default)
    {
        using var prepared = await PrepareApplyAsync(preview, fields, overwriteProtected, cancellationToken);
        await SavePreparedAsync(prepared, cancellationToken);
    }

    public async Task<CreditMetadataPreparedWrite> PrepareApplyAsync(CreditMetadataPreview preview, IReadOnlySet<CreditMetadataField> fields,
        bool overwriteProtected = false, CancellationToken cancellationToken = default)
    {
        if (store.HasTransaction) throw new InvalidOperationException("Prepare remote credit metadata before opening the write transaction.");
        fields = fields.ToFrozenSet();
        var editor = await RequireEditor(preview.Target, cancellationToken);
        if (editor.Revision != preview.Revision) throw new InvalidOperationException("Credit metadata changed; preview again.");
        ValidateIdentity(preview.Target, preview.Candidate.Identity, editor);
        var document = await Provider(preview.Candidate.Identity.ProviderKey).FetchCreditAsync(IsPerson(preview.Target),
            preview.Candidate.Identity.ExternalId, preview.Language, cancellationToken);
        var fresh = Preview(editor, document, preview.Language);
        if (fresh.Fingerprint != preview.Fingerprint || Fingerprint(preview with { Fingerprint = "" }) != preview.Fingerprint)
            throw new InvalidOperationException("The preview changed; review the new preview before applying.");
        var selected = fields.Where(field => Enum.IsDefined(field) && (overwriteProtected ||
            !editor.Fields.Any(state => state.Field == field && (state.IsLocked || state.IsManual))))
            .Where(field => field switch
            {
                CreditMetadataField.Overview => !string.IsNullOrWhiteSpace(document.Overview),
                CreditMetadataField.Portrait => document.Portrait is not null,
                CreditMetadataField.Background => document.Background is not null,
                _ => true
            }).ToHashSet();
        // Resolve every selected image before the transaction. A failure leaves the entire profile unchanged.
        var portrait = selected.Contains(CreditMetadataField.Portrait) ? await Cache(document.Portrait!, cancellationToken) : null;
        var background = selected.Contains(CreditMetadataField.Background) ? await Cache(document.Background!, cancellationToken) : null;
        var identity = document.Identity;
        var prepared = await store.PrepareAsync(IsPerson(preview.Target), preview.Target.EntityId, new(editor.Revision,
            selected.Select(x => (int)x).ToHashSet(), document.Overview,
            document.Links.Select(x => new CreditLinkValue(x.Label, x.Url)).ToArray(), portrait, background, new Dictionary<int, bool>(),
            new(identity.ProviderKey, identity.ResourceType, identity.ExternalId, identity.CanonicalUrl), overwriteProtected), cancellationToken);
        return new(preview.Target, preview.Revision, prepared, prepared);
    }

    public async Task<CreditMetadataPreparedWrite> PrepareEditorAsync(CreditTarget target, CreditMetadataEdit edit, CancellationToken cancellationToken = default)
    {
        if (store.HasTransaction) throw new InvalidOperationException("Prepare credit metadata before opening the write transaction.");
        var write = await CreateEditorWriteAsync(target, edit, cancellationToken);
        var prepared = await store.PrepareAsync(IsPerson(target), target.EntityId, write, cancellationToken);
        return new(target, edit.ExpectedRevision, prepared, prepared);
    }

    public async Task SavePreparedAsync(CreditMetadataPreparedWrite prepared, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(prepared);
        prepared.Target.Validate();
        if (prepared.Payload is not PreparedCreditProfileWrite write ||
            write.Person != IsPerson(prepared.Target) || write.EntityId != prepared.Target.EntityId || write.Request.ExpectedRevision != prepared.ExpectedRevision)
            throw new ArgumentException("Invalid prepared credit metadata request.", nameof(prepared));
        var ownsCommit = !store.HasTransaction;
        await store.SavePreparedAsync(write, cancellationToken);
        if (ownsCommit) changes.Publish();
    }

    public async Task SaveEditorAsync(CreditTarget target, CreditMetadataEdit edit, CancellationToken cancellationToken = default)
    {
        var write = await CreateEditorWriteAsync(target, edit, cancellationToken);
        using var prepared = await store.PrepareAsync(IsPerson(target), target.EntityId, write, cancellationToken);
        var ownsCommit = !store.HasTransaction;
        await store.SavePreparedAsync(prepared, cancellationToken);
        if (ownsCommit) changes.Publish();
    }

    private async Task<CreditProfileWrite> CreateEditorWriteAsync(CreditTarget target, CreditMetadataEdit edit, CancellationToken cancellationToken)
    {
        edit = edit with { ChangedFields = edit.ChangedFields.ToFrozenSet(), Links = edit.Links.ToImmutableArray(), Locks = edit.Locks.ToFrozenDictionary() };
        if (store.HasTransaction && ((edit.ChangedFields.Contains(CreditMetadataField.Portrait) && !string.IsNullOrWhiteSpace(edit.PortraitPath)) ||
            (edit.ChangedFields.Contains(CreditMetadataField.Background) && !string.IsNullOrWhiteSpace(edit.BackgroundPath))))
            throw new InvalidOperationException("Prepare images before opening the write transaction.");
        var current = await RequireEditor(target, cancellationToken);
        if (current.Revision != edit.ExpectedRevision) throw new InvalidOperationException("Credit metadata changed; reload before saving.");
        async Task<CreditImageValue?> LocalImage(CreditMetadataField field, string? path)
        {
            if (!edit.ChangedFields.Contains(field) || string.IsNullOrWhiteSpace(path)) return null;
            if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) throw new FileNotFoundException("The selected image is unavailable.", path);
            return await Cache(new(field == CreditMetadataField.Background ? MetadataImageType.Backdrop : MetadataImageType.Primary,
                new Uri(Path.GetFullPath(path)), "user", IsLocal: true), cancellationToken);
        }
        var portrait = await LocalImage(CreditMetadataField.Portrait, edit.PortraitPath);
        var background = await LocalImage(CreditMetadataField.Background, edit.BackgroundPath);
        return new(edit.ExpectedRevision,
            edit.ChangedFields.Select(x => (int)x).ToHashSet(), edit.Overview,
            edit.Links.Select(x => new CreditLinkValue(x.Label, x.Url)).ToArray(), portrait, background,
            edit.Locks.ToDictionary(x => (int)x.Key, x => x.Value));
    }

    private async Task<CreditImageValue> Cache(MetadataImageCandidate image, CancellationToken token)
    {
        var stored = await (imageStore ?? throw new InvalidOperationException("Image store is unavailable.")).StoreAsync(image, token);
        return new(stored.Path, stored.ContentType, stored.Width, stored.Height);
    }
    private async Task<CreditMetadataEditor> RequireEditor(CreditTarget target, CancellationToken token) =>
        await GetEditorAsync(target, token) ?? throw new KeyNotFoundException("Credit entity was deleted.");
    private ICreditMetadataProvider Provider(string key) => providers.SingleOrDefault(x => x.Key == key)
        ?? throw new InvalidOperationException("Metadata provider is unavailable.");
    private static bool IsPerson(CreditTarget target) => target.Kind == CreditEntityKind.Person;
    private static CreditMetadataCandidate Map(CreditProviderCandidate value) => new(
        new(value.ProviderKey, value.ResourceType, value.ExternalId, value.CanonicalUrl), value.Name, value.Description);
    private static void ValidateIdentity(CreditTarget target, CreditMetadataIdentity identity, CreditMetadataEditor editor)
    {
        var resource = identity.ProviderKey switch { "tmdb" => IsPerson(target) ? "person" : "company",
            "musicbrainz" => IsPerson(target) ? "artist" : "label", _ => throw new ArgumentException("Unsupported credit provider.") };
        if (identity.ResourceType != resource) throw new ArgumentException("The source type does not match the local entity.");
        if (editor.Identities.Any(x => x.ProviderKey == identity.ProviderKey && x.ResourceType == resource && x.ExternalId != identity.ExternalId))
            throw new InvalidOperationException("This source is already bound to a different identity.");
    }
    private static CreditMetadataPreview Preview(CreditMetadataEditor editor, CreditProviderDocument document, string language)
    {
        var result = new CreditMetadataPreview(editor.Target, editor.Revision, language, Map(document.Identity), document.Overview,
            document.Links.Select(x => new CreditExternalLink(x.Label, x.Url)).ToArray(), document.Portrait?.Uri.AbsoluteUri,
            document.Background?.Uri.AbsoluteUri, editor.Fields, "");
        return result with { Fingerprint = Fingerprint(result) };
    }
    private static string Fingerprint(CreditMetadataPreview value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value))));
}

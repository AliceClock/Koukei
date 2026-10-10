using Koukei.Application.Models;

namespace Koukei.Application.Services;

public interface ICreditMetadataBus
{
    Task<CreditMetadataEditor?> GetEditorAsync(CreditTarget target, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CreditMetadataCandidate>> SearchAsync(CreditTarget target, string providerKey, string query, string language, CancellationToken cancellationToken = default);
    Task<CreditMetadataPreview> PreviewAsync(CreditTarget target, CreditMetadataIdentity identity, string language, CancellationToken cancellationToken = default);
    Task ApplyAsync(CreditMetadataPreview preview, IReadOnlySet<CreditMetadataField> fields, bool overwriteProtected = false, CancellationToken cancellationToken = default);
    /// <summary>Fetches and freezes the reviewed provider data and images before opening a write transaction.</summary>
    Task<CreditMetadataPreparedWrite> PrepareApplyAsync(CreditMetadataPreview preview, IReadOnlySet<CreditMetadataField> fields, bool overwriteProtected = false, CancellationToken cancellationToken = default);
    /// <summary>Freezes the editor draft and prepares local images before opening a write transaction.</summary>
    Task<CreditMetadataPreparedWrite> PrepareEditorAsync(CreditTarget target, CreditMetadataEdit edit, CancellationToken cancellationToken = default);
    /// <summary>Saves without network or image reads. Keep the request alive until the outer transaction finishes; dispose on cancellation.</summary>
    Task SavePreparedAsync(CreditMetadataPreparedWrite prepared, CancellationToken cancellationToken = default);
    Task SaveEditorAsync(CreditTarget target, CreditMetadataEdit edit, CancellationToken cancellationToken = default);
}

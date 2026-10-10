using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Koukei.Metadata.Providers;
using Windows.Security.Credentials;

namespace Koukei.UI.Services;

public interface IMetadataCredentialManager : IMetadataCredentialProvider
{
    ValueTask<bool> HasCredentialAsync(
        string providerKey,
        CancellationToken cancellationToken = default);

    ValueTask SetCredentialAsync(
        string providerKey,
        string credential,
        CancellationToken cancellationToken = default);

    ValueTask RemoveCredentialAsync(
        string providerKey,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Stores provider secrets in Windows Credential Locker. Environment variables
/// remain a deployment-friendly read-only fallback and are never copied into the
/// application database or metadata HTTP cache keys.
/// </summary>
public sealed class WindowsMetadataCredentialManager : IMetadataCredentialManager
{
    private const string ResourceName = "Koukei.Metadata";
    private readonly SemaphoreSlim _mutex = new(1, 1);

    public async ValueTask<string?> GetCredentialAsync(
        string providerKey,
        CancellationToken cancellationToken = default)
    {
        var key = NormalizeProviderKey(providerKey);
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            try
            {
                var credential = new PasswordVault().Retrieve(ResourceName, key);
                credential.RetrievePassword();
                if (!string.IsNullOrWhiteSpace(credential.Password))
                {
                    return credential.Password;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // Missing credentials and unavailable vault entries use the
                // deployment environment fallback below.
            }

            return Environment.GetEnvironmentVariable(GetEnvironmentVariable(key));
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async ValueTask<bool> HasCredentialAsync(
        string providerKey,
        CancellationToken cancellationToken = default) =>
        !string.IsNullOrWhiteSpace(await GetCredentialAsync(providerKey, cancellationToken));

    public async ValueTask SetCredentialAsync(
        string providerKey,
        string credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        var key = NormalizeProviderKey(providerKey);
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            var vault = new PasswordVault();
            RemoveExisting(vault, key);
            vault.Add(new PasswordCredential(ResourceName, key, credential.Trim()));
        }
        finally
        {
            _mutex.Release();
        }
    }

    public async ValueTask RemoveCredentialAsync(
        string providerKey,
        CancellationToken cancellationToken = default)
    {
        var key = NormalizeProviderKey(providerKey);
        await _mutex.WaitAsync(cancellationToken);
        try
        {
            RemoveExisting(new PasswordVault(), key);
        }
        finally
        {
            _mutex.Release();
        }
    }

    private static void RemoveExisting(PasswordVault vault, string key)
    {
        try
        {
            foreach (var credential in vault.FindAllByResource(ResourceName)
                         .Where(credential => string.Equals(
                             credential.UserName,
                             key,
                             StringComparison.OrdinalIgnoreCase)))
            {
                vault.Remove(credential);
            }
        }
        catch
        {
            // FindAll throws when the resource has no entries.
        }
    }

    private static string NormalizeProviderKey(string providerKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerKey);
        return providerKey.Trim().ToLowerInvariant();
    }

    private static string GetEnvironmentVariable(string providerKey) => providerKey switch
    {
        "tmdb" => "KOUKEI_TMDB_TOKEN",
        "googlebooks" => "KOUKEI_GOOGLEBOOKS_KEY",
        _ => $"KOUKEI_METADATA_{providerKey.ToUpperInvariant()}_KEY"
    };
}

using Azure.Identity;
using Azure.Security.KeyVault.Secrets;
using Microsoft.Extensions.Configuration;

namespace TokenBroker.Secrets;

/// <summary>
/// Reads and writes secrets in Azure Key Vault (via the Function App's
/// managed identity) when a Key Vault URI is configured; otherwise
/// falls back to plain configuration values for local development.
/// The vault URI comes from configuration (appsettings.Local.json, or
/// the KeyVaultUri app setting as an override), never from code.
/// </summary>
public sealed class KeyVaultSecretStore : ISecretStore
{
    private readonly IConfiguration _configuration;
    private readonly Lazy<SecretClient?> _vaultClient;

    public KeyVaultSecretStore(IConfiguration configuration)
    {
        _configuration = configuration;
        _vaultClient = new Lazy<SecretClient?>(() =>
        {
            var vaultUri = _configuration["KeyVaultUri"];
            return string.IsNullOrWhiteSpace(vaultUri)
                ? null
                : new SecretClient(new Uri(vaultUri), new DefaultAzureCredential());
        });
    }

    public async Task<string> GetSecretAsync(string vaultSecretName, string fallbackSettingName,
        CancellationToken cancellationToken = default)
    {
        if (_vaultClient.Value is { } client)
        {
            var secret = await client.GetSecretAsync(vaultSecretName, cancellationToken: cancellationToken);
            return secret.Value.Value;
        }

        return _configuration[fallbackSettingName]
               ?? Environment.GetEnvironmentVariable(fallbackSettingName)
               ?? throw new InvalidOperationException(
                   $"Neither Key Vault secret '{vaultSecretName}' nor setting '{fallbackSettingName}' is configured.");
    }

    public async Task SetSecretAsync(string vaultSecretName, string fallbackSettingName, string value,
        CancellationToken cancellationToken = default)
    {
        if (_vaultClient.Value is { } client)
        {
            await client.SetSecretAsync(vaultSecretName, value, cancellationToken);
            return;
        }

        // Local development only: process-level environment, never persisted.
        Environment.SetEnvironmentVariable(fallbackSettingName, value);
    }
}

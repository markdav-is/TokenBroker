namespace TokenBroker.Secrets;

/// <summary>
/// Where provider credentials live. Secrets are addressed by two names:
/// the Key Vault secret name (kebab-case, e.g. "zoho-client-id") used when
/// KeyVaultUri is configured, and a plain app-setting name (e.g.
/// "ZohoClientId") used as a local-development fallback when it is not.
/// Secret values are never logged by implementations of this interface.
/// </summary>
public interface ISecretStore
{
    Task<string> GetSecretAsync(string vaultSecretName, string fallbackSettingName,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes a secret back. Used when a provider rotates its refresh
    /// token during a refresh and the new token must be persisted.
    /// </summary>
    Task SetSecretAsync(string vaultSecretName, string fallbackSettingName, string value,
        CancellationToken cancellationToken = default);
}

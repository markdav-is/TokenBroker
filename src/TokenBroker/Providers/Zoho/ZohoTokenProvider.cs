using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TokenBroker.Secrets;

namespace TokenBroker.Providers.Zoho;

/// <summary>
/// Zoho as a token provider: nothing but configuration over the shared
/// OAuth2 refresh flow, plus Zoho's non-standard authorization scheme.
///
/// Zoho limits that shape the base-class behaviour:
/// - An access token is valid for one hour.
/// - At most 10 access tokens per refresh token per 10 minutes, so the
///   cache matters: never mint a token per call.
/// - Refresh tokens do not expire unless revoked, and are not rotated.
/// </summary>
public sealed class ZohoTokenProvider : OAuthTokenService
{
    public const string HttpClientName = "zoho";

    public ZohoTokenProvider(IHttpClientFactory httpClientFactory, ISecretStore secrets,
        IConfiguration configuration, ILogger<ZohoTokenProvider> logger)
        : base(new OAuthProviderOptions(
            Name: "zoho",
            TokenEndpoint: $"{AccountsBase(configuration)}/oauth/v2/token",
            SecretPrefix: "zoho",
            HttpClientName: HttpClientName),
          httpClientFactory, secrets, logger)
    {
    }

    // From the config file (appsettings.json: Providers:Zoho:AccountsBase);
    // the old ZohoAccountsBase app setting still works as an override.
    private static string AccountsBase(IConfiguration configuration) =>
        configuration["Providers:Zoho:AccountsBase"]
        ?? Environment.GetEnvironmentVariable("ZohoAccountsBase")
        ?? "https://accounts.zoho.com";

    // Zoho's documented scheme for its own APIs, not Bearer.
    public override string AuthorizationHeaderValue(string accessToken) => $"Zoho-oauthtoken {accessToken}";
}

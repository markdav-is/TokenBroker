using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TokenBroker.Secrets;

namespace TokenBroker.Providers;

/// <summary>How the provider expects the client secret to be presented.</summary>
public enum ClientAuthStyle
{
    /// <summary>client_secret travels in the token request form (Zoho, Google).</summary>
    FormSecret,

    /// <summary>HTTP Basic Authorization header, no secret in the form (Microsoft style).</summary>
    Basic,
}

/// <summary>
/// Everything the generic OAuth2 refresh flow needs to know about a
/// provider. Secret names derive from SecretPrefix: the vault holds
/// "&lt;prefix&gt;-client-id", "&lt;prefix&gt;-client-secret" and
/// "&lt;prefix&gt;-refresh-token"; the local fallback settings are
/// "&lt;Prefix&gt;ClientId", "&lt;Prefix&gt;ClientSecret" and
/// "&lt;Prefix&gt;RefreshToken".
/// </summary>
public sealed record OAuthProviderOptions(
    string Name,
    string TokenEndpoint,
    string SecretPrefix,
    string HttpClientName,
    ClientAuthStyle AuthStyle = ClientAuthStyle.FormSecret,
    bool RotatesRefreshToken = false,
    IReadOnlyDictionary<string, string>? ExtraFormFields = null);

/// <summary>
/// The standard OAuth2 refresh_token grant, shared by every provider:
/// read the client credentials and refresh token from the secret store,
/// POST the grant to the provider's token endpoint, cache the access
/// token, and refresh five minutes before it expires. Refreshes are
/// serialized behind a gate because providers rate-limit token minting
/// (Zoho: at most 10 access tokens per refresh token per 10 minutes),
/// so the cache is load-bearing, never mint a token per call.
///
/// A refused refresh is logged with the provider's exact response. That
/// log line is the whole point of owning the broker: the failure that
/// used to be an opaque 401 in a caller is debuggable here.
/// </summary>
public abstract class OAuthTokenService : ITokenProvider
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ISecretStore _secrets;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _accessToken;
    private DateTimeOffset _accessTokenExpires = DateTimeOffset.MinValue;

    protected OAuthTokenService(
        OAuthProviderOptions options,
        IHttpClientFactory httpClientFactory,
        ISecretStore secrets,
        ILogger logger)
    {
        Options = options;
        _httpClientFactory = httpClientFactory;
        _secrets = secrets;
        _logger = logger;
    }

    protected OAuthProviderOptions Options { get; }

    public string Name => Options.Name;

    public virtual string AuthorizationHeaderValue(string accessToken) => $"Bearer {accessToken}";

    private string Prefix => Options.SecretPrefix;
    private string CapitalizedPrefix => char.ToUpperInvariant(Prefix[0]) + Prefix[1..];
    private string VaultName(string kind) => $"{Prefix}-{kind}";
    private string SettingName(string kind) => $"{CapitalizedPrefix}{kind}";

    public async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default)
    {
        if (_accessToken is not null && DateTimeOffset.UtcNow < _accessTokenExpires)
        {
            return _accessToken;
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            // Re-check inside the gate: another caller may have refreshed.
            if (_accessToken is not null && DateTimeOffset.UtcNow < _accessTokenExpires)
            {
                return _accessToken;
            }

            var clientId = await _secrets.GetSecretAsync(VaultName("client-id"), SettingName("ClientId"), cancellationToken);
            var clientSecret = await _secrets.GetSecretAsync(VaultName("client-secret"), SettingName("ClientSecret"), cancellationToken);
            var refreshToken = await _secrets.GetSecretAsync(VaultName("refresh-token"), SettingName("RefreshToken"), cancellationToken);

            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = clientId,
                ["refresh_token"] = refreshToken,
            };
            if (Options.AuthStyle == ClientAuthStyle.FormSecret)
            {
                form["client_secret"] = clientSecret;
            }
            if (Options.ExtraFormFields is not null)
            {
                foreach (var (key, value) in Options.ExtraFormFields)
                {
                    form[key] = value;
                }
            }

            var http = _httpClientFactory.CreateClient(Options.HttpClientName);
            using var request = new HttpRequestMessage(HttpMethod.Post, Options.TokenEndpoint)
            {
                Content = new FormUrlEncodedContent(form),
            };
            if (Options.AuthStyle == ClientAuthStyle.Basic)
            {
                var basic = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            }

            using var response = await http.SendAsync(request, cancellationToken);
            var body = await response.Content.ReadAsStringAsync(cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("{Provider} token refresh failed: HTTP {Status} {Body}",
                    Name, (int)response.StatusCode, body);
                throw new InvalidOperationException(
                    $"{Name} token refresh failed with HTTP {(int)response.StatusCode}: {body}");
            }

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var token = root.GetProperty("access_token").GetString()
                        ?? throw new InvalidOperationException($"{Name} token response had no access_token.");
            var expiresIn = root.TryGetProperty("expires_in", out var exp) ? exp.GetInt32() : 3600;

            // Some providers rotate the refresh token on every refresh;
            // persist the new one or the next refresh would use a dead token.
            if (Options.RotatesRefreshToken
                && root.TryGetProperty("refresh_token", out var rotated)
                && rotated.GetString() is { Length: > 0 } newRefreshToken
                && newRefreshToken != refreshToken)
            {
                await _secrets.SetSecretAsync(VaultName("refresh-token"), SettingName("RefreshToken"),
                    newRefreshToken, cancellationToken);
                _logger.LogInformation("{Provider} refresh token rotated and stored.", Name);
            }

            _accessToken = token;
            // Refresh five minutes early so a token never dies mid-request.
            _accessTokenExpires = DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, expiresIn - 300));
            _logger.LogInformation("{Provider} access token refreshed; expires in {Seconds}s.", Name, expiresIn);
            return token;
        }
        finally
        {
            _gate.Release();
        }
    }
}

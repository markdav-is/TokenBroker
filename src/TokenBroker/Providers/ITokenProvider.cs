namespace TokenBroker.Providers;

/// <summary>
/// One external provider whose tokens TokenBroker owns. Implementations
/// supply a fresh-enough access token on demand; callers never see the
/// refresh token or client secret behind it.
/// </summary>
public interface ITokenProvider
{
    /// <summary>Short provider key, e.g. "zoho". Matches the vault secret prefix.</summary>
    string Name { get; }

    Task<string> GetAccessTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Builds the Authorization header value for an API call. Most
    /// providers use "Bearer &lt;token&gt;"; Zoho uses its own scheme and
    /// overrides this.
    /// </summary>
    string AuthorizationHeaderValue(string accessToken);
}

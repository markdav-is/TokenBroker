using System.Text;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Logging;
using TokenBroker.Providers;

namespace TokenBroker.Proxy;

/// <summary>
/// The shared forward-and-return plumbing behind every provider's API
/// functions: take a token from the provider, build the authorized
/// upstream request, forward it, and return the upstream response
/// untouched so callers see the provider's own JSON. What stays
/// per-provider is only the route shapes and parameters, which live in
/// that provider's function class.
/// </summary>
public sealed class ProviderProxy
{
    private readonly IHttpClientFactory _httpClientFactory;

    public ProviderProxy(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public async Task<HttpResponseData> ForwardAsync(
        HttpRequestData req,
        ITokenProvider provider,
        string httpClientName,
        string baseUrl,
        HttpMethod method,
        string path,
        string? jsonBody,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        var token = await provider.GetAccessTokenAsync(cancellationToken);
        var http = _httpClientFactory.CreateClient(httpClientName);

        using var message = new HttpRequestMessage(method, baseUrl + path);
        message.Headers.TryAddWithoutValidation("Authorization", provider.AuthorizationHeaderValue(token));
        if (jsonBody is not null)
        {
            message.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
        }

        using var upstream = await http.SendAsync(message, cancellationToken);
        var text = await upstream.Content.ReadAsStringAsync(cancellationToken);
        if (!upstream.IsSuccessStatusCode)
        {
            logger.LogWarning("{Provider} API {Method} {Path} -> HTTP {Status}: {Body}",
                provider.Name, method, path, (int)upstream.StatusCode, text);
        }

        var response = req.CreateResponse(upstream.StatusCode);
        response.Headers.Add("Content-Type", "application/json; charset=utf-8");
        await response.WriteStringAsync(text, cancellationToken);
        return response;
    }
}

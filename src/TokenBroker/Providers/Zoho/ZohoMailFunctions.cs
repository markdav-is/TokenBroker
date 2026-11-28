using Microsoft.Azure.Functions.Worker;
using Microsoft.Azure.Functions.Worker.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using TokenBroker.Proxy;

namespace TokenBroker.Providers.Zoho;

/// <summary>
/// Zoho Mail routes, namespaced under /api/zoho/mail so each provider
/// owns its slice of the URL space. Only the Zoho-specific route shapes
/// and parameters live here; token handling and forwarding are the
/// shared <see cref="OAuthTokenService"/> and <see cref="ProviderProxy"/>.
/// Responses are Zoho's own JSON, returned as-is.
/// </summary>
public sealed class ZohoMailFunctions
{
    private readonly ZohoTokenProvider _provider;
    private readonly ProviderProxy _proxy;
    private readonly ILogger<ZohoMailFunctions> _logger;
    private readonly string _mailBase;

    public ZohoMailFunctions(ZohoTokenProvider provider, ProviderProxy proxy,
        IConfiguration configuration, ILogger<ZohoMailFunctions> logger)
    {
        _provider = provider;
        _proxy = proxy;
        _logger = logger;
        // From the config file (appsettings.json: Providers:Zoho:MailBase);
        // the old ZohoMailBase app setting still works as an override.
        _mailBase = configuration["Providers:Zoho:MailBase"]
                    ?? Environment.GetEnvironmentVariable("ZohoMailBase")
                    ?? "https://mail.zoho.com";
    }

    private Task<HttpResponseData> ProxyAsync(HttpRequestData req, HttpMethod method, string path, string? jsonBody) =>
        _proxy.ForwardAsync(req, _provider, ZohoTokenProvider.HttpClientName, _mailBase, method, path, jsonBody, _logger);

    [Function("ZohoMailAccounts")]
    public Task<HttpResponseData> Accounts(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "zoho/mail/accounts")] HttpRequestData req) =>
        ProxyAsync(req, HttpMethod.Get, "/api/accounts", null);

    [Function("ZohoMailSearch")]
    public Task<HttpResponseData> Search(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "zoho/mail/search")] HttpRequestData req)
    {
        var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
        var accountId = query["accountId"] ?? throw new ArgumentException("accountId is required");
        var q = query["q"] ?? string.Empty;
        var limit = query["limit"] ?? "20";
        var path = $"/api/accounts/{accountId}/messages/search" +
                   $"?searchKey={Uri.EscapeDataString(q)}&limit={Uri.EscapeDataString(limit)}";
        return ProxyAsync(req, HttpMethod.Get, path, null);
    }

    [Function("ZohoMailRead")]
    public Task<HttpResponseData> Read(
        [HttpTrigger(AuthorizationLevel.Function, "get", Route = "zoho/mail/read")] HttpRequestData req)
    {
        var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
        var accountId = query["accountId"] ?? throw new ArgumentException("accountId is required");
        var folderId = query["folderId"] ?? throw new ArgumentException("folderId is required");
        var messageId = query["messageId"] ?? throw new ArgumentException("messageId is required");
        var path = $"/api/accounts/{accountId}/folders/{folderId}/messages/{messageId}/content";
        return ProxyAsync(req, HttpMethod.Get, path, null);
    }

    [Function("ZohoMailSend")]
    public async Task<HttpResponseData> Send(
        [HttpTrigger(AuthorizationLevel.Function, "post", Route = "zoho/mail/send")] HttpRequestData req)
    {
        var query = System.Web.HttpUtility.ParseQueryString(req.Url.Query);
        var accountId = query["accountId"] ?? throw new ArgumentException("accountId is required");
        var body = await new StreamReader(req.Body).ReadToEndAsync();
        var path = $"/api/accounts/{accountId}/messages";
        return await ProxyAsync(req, HttpMethod.Post, path, body);
    }
}

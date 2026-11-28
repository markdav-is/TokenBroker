using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using TokenBroker.Providers;
using TokenBroker.Providers.Zoho;
using TokenBroker.Proxy;
using TokenBroker.Secrets;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureAppConfiguration((context, config) =>
    {
        // Configuration lives in files, not in code: appsettings.json
        // holds committed, non-secret defaults (provider base URLs);
        // appsettings.Local.json (gitignored) holds the operator's real
        // values such as the Key Vault URI, and is carried in the
        // deployment package when present. Environment variables (which
        // is how Azure app settings arrive) are layered last and win,
        // so an app setting can still override a file value.
        // Secrets themselves are never in any of these files: they live
        // in Key Vault; locally they may sit in local.settings.json,
        // which is likewise gitignored and never published.
        config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
        config.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: false);
        config.AddEnvironmentVariables();
    })
    .ConfigureServices(services =>
    {
        services.AddSingleton<ISecretStore, KeyVaultSecretStore>();
        services.AddSingleton<ProviderProxy>();

        // One registration block per provider. To add a provider:
        // implement its token provider over OAuthTokenService, give it
        // an HttpClient name, and register both the concrete class and
        // the ITokenProvider view of it.
        services.AddHttpClient(ZohoTokenProvider.HttpClientName);
        services.AddSingleton<ZohoTokenProvider>();
        services.AddSingleton<ITokenProvider>(sp => sp.GetRequiredService<ZohoTokenProvider>());
    })
    .Build();

host.Run();

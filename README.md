# TokenBroker

A small Azure Function that keeps one healthy Zoho Mail connection alive, so
other tools (Muse, scheduled watches) never have to hold a Zoho token
themselves.

## Why this exists

Zoho Mail access tokens expire after one hour. The refresh token that mints
new ones has to live somewhere with proper custody and working renewal code.
The Muse custom-connector credential store does not renew the Zoho grant:
after the first access token expires, every call fails permanently with
Zoho's `401 INVALID_OAUTHTOKEN`, and reconnecting repeats the same failure
(diagnosed 2026-11-28; reported to the Muse team the same day).

TokenBroker moves that one job to code we control and can inspect:

- The Zoho **refresh token** and **client secret** live in **Azure Key Vault**
  under Mark's own Azure subscription. Nothing secret is in this repo, in
  Muse's credential store, or on the Muse VM.
- The function refreshes the access token itself and logs exactly what
  Zoho's token endpoint answers, so a failure is debuggable instead of a
  black box.
- Callers authenticate to the function with a static **function key**, the
  one kind of credential that does not expire hourly.

## How it works

```text
Muse (zoho_mail.py / watches)
        |  HTTPS + function key
        v
TokenBroker (Azure Function, Flex Consumption plan, .NET 11 isolated worker)
        |  reads refresh token + client secret from Key Vault
        |  POST accounts.zoho.com/oauth/v2/token (grant_type=refresh_token)
        |  Authorization: Zoho-oauthtoken <fresh access token>
        v
Zoho Mail API (mail.zoho.com)
```

Access tokens are cached in memory until shortly before their one-hour
expiry, then refreshed on the next call. Zoho allows at most 10 access
tokens per refresh token per 10 minutes; the cache keeps us far under that.

## Endpoints

All endpoints require the function key (`x-functions-key` header or `code`
query parameter).

| Method | Route | Purpose |
| --- | --- | --- |
| GET | `/api/zoho/mail/accounts` | List Zoho Mail accounts (proves the connection works) |
| GET | `/api/zoho/mail/search?accountId=..&q=..&limit=..` | Search messages (Zoho search syntax, e.g. `entire:OCCU`) |
| GET | `/api/zoho/mail/read?accountId=..&folderId=..&messageId=..` | Read one message's content |
| POST | `/api/zoho/mail/send` | Send a plain-text message (JSON body: fromAddress, toAddress, subject, content) |

Routes are namespaced per provider (`/api/<provider>/...`) so new
providers do not collide.

## Configuration

All configuration lives in config files, never in code:

- `src/TokenBroker/appsettings.json` (committed) holds non-secret
  defaults: each provider's base URLs under `Providers:<Name>:...`,
  and an empty `KeyVaultUri`.
- `src/TokenBroker/appsettings.Local.json` (**gitignored**, never
  committed) holds the operator's real values, today just
  `KeyVaultUri`. It is copied into the deployment package when
  present, so a deployment carries its config with it.
- Environment variables, which is how Azure app settings arrive, are
  layered last and override file values.
- Local secrets (only for runs without a vault) may sit in
  `local.settings.json`, likewise gitignored and never published.

No Azure app settings are required; the reference deployment's were
deleted on 2026-11-28 after the config-file migration was verified
end to end.

Key Vault secrets (set once, by hand, in the Azure portal or with `az`):

| Secret | Contents |
| --- | --- |
| `zoho-client-id` | Client ID of the Zoho API Console app |
| `zoho-client-secret` | That app's client secret |
| `zoho-refresh-token` | Refresh token from the one-time bootstrap below |

The Function App's managed identity needs **Key Vault Secrets User** on the
vault (or an access policy granting Get on secrets).

## One-time bootstrap: getting the refresh token

1. In the Zoho API Console, use the existing server-based client (or a
   Self Client). For a Self Client, generate a grant code for the scopes
   `ZohoMail.accounts.READ`, `ZohoMail.messages.READ`,
   `ZohoMail.messages.CREATE`, `ZohoMail.messages.DELETE`,
   `ZohoMail.messages.UPDATE`, `ZohoMail.folders.READ`.
   A Self Client grant code is valid for only a few minutes, so have the
   exchange command ready before generating it.
2. Exchange the code once for tokens:

   ```bash
   curl -X POST 'https://accounts.zoho.com/oauth/v2/token' \
     -d 'grant_type=authorization_code' \
     -d 'client_id=<client id>' \
     -d 'client_secret=<client secret>' \
     -d 'redirect_uri=<the URI registered on the client>' \
     -d 'code=<grant code>'
   ```

3. Put the returned `refresh_token` into Key Vault as `zoho-refresh-token`,
   along with the client id and secret. From then on the function renews
   access tokens on its own and the grant code is never needed again.

## Code layout

The broker is provider-modular; Zoho is the first provider, not the
shape of the code.

- `Secrets/` — `ISecretStore` and its Key Vault implementation
  (managed-identity reads and writes; plain app settings as a local
  fallback). Secret names follow `<provider>-client-id`,
  `<provider>-client-secret`, `<provider>-refresh-token`.
- `Providers/` — `ITokenProvider` and `OAuthTokenService`, the shared
  OAuth2 refresh flow (token cache, serialized refresh, five-minute
  early renewal, optional refresh-token rotation write-back, FormSecret
  or Basic client authentication). A provider is configuration over
  that base: name, token endpoint, secret prefix, auth style.
- `Providers/Zoho/` — `ZohoTokenProvider` (Zoho's configuration plus
  its `Zoho-oauthtoken` header scheme) and `ZohoMailFunctions` (only
  Zoho's route shapes and parameters).
- `Proxy/` — `ProviderProxy`, the shared forward-and-return plumbing
  behind every provider's functions.

Adding a provider: a token-provider class, a thin functions class, a
registration block in `Program.cs`, and vault secrets under the new
prefix. The wiki (docs/) carries the full checklist.

## Local development

- Copy `src/TokenBroker/local.settings.json.example` to
  `local.settings.json` and fill it in locally. `local.settings.json` is
  gitignored; never commit it.
- For local runs, the three Zoho values can be supplied directly as app
  settings (`ZohoClientId`, `ZohoClientSecret`, `ZohoRefreshToken`) instead
  of Key Vault; the secret store checks Key Vault first when
  `KeyVaultUri` is set.

## Runtime

- .NET 11 (STS, supported to Nov 2028), Azure Functions isolated worker
  model, project SDK `Azure.Functions.Sdk` 1.1.0, Worker 2.52.0.
  `global.json` pins SDK 11.0.100 (rollForward latestFeature).
- Hosting: Flex Consumption on Linux. The classic Linux Consumption plan
  does not support .NET 10 or later.
- The scaffold originally targeted .NET 8 on 2026-11-28 and was retargeted
  the same day, before first push: .NET 8 reached end of support on
  2026-11-10, the day .NET 11 shipped.

## Status

2026-11-28: scaffolded, retargeted to .NET 11, build verified clean
(0 warnings, 0 errors), provisioned in Azure (rg-tokenbroker, westus2;
Function App tokenbroker-example on Flex Consumption; Key Vault
kv-tokenbroker-example) and deployed. Bootstrap completed the same day:
a dedicated Zoho Self Client's id/secret and the refresh token live in
the vault, and end-to-end tests passed (accounts and search both
returned Zoho data with HTTP 200). Later the same day the code was
refactored to a provider interface (see Code layout), redeployed, and
re-tested on the namespaced routes `/api/zoho/mail/accounts` and
`/api/zoho/mail/search` with identical results; the original
`/api/mail/*` routes no longer exist. Next step: point the Muse
`custom.zoho-mail` connector at the function.

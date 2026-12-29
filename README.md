# D365Sync

![CI](https://github.com/mlopezcruz/D365Sync/actions/workflows/ci.yml/badge.svg)

A .NET 10 integration service that syncs records from an outside system into **Microsoft Dynamics 365** (Dataverse) through the **Dataverse Web API**. It signs in server-to-server with OAuth client credentials, reads with OData paging, writes with idempotent upserts on an alternate key, and handles Dataverse throttling with automatic retries.

## What it shows

- **Server-to-server auth** with an Entra ID app registration, a Dataverse application user, and MSAL (OAuth 2.0 client credentials, token caching)
- **Dataverse Web API / OData v4**: `$select`, `$orderby`, server-driven paging with `Prefer: odata.maxpagesize` and `@odata.nextLink`
- **Idempotent upserts**: `PATCH accounts(accountnumber='…')` on an alternate key, so reruns update instead of duplicating; 201 vs 200 tells created from updated
- **Resilience**: `IHttpClientFactory` typed client plus `AddStandardResilienceHandler()` (Polly), which retries 429 and 5xx with backoff and honors `Retry-After`
- **Per-record error handling**: one bad row is logged and counted; the run keeps going
- **Testable design**: logic in a class library, a thin worker host, and xUnit tests that use a fake `HttpMessageHandler`, so no tests need a live Dynamics 365 environment
- **CI** with GitHub Actions on every push and pull request

## Architecture

```mermaid
flowchart LR
    CSV["Source system<br/>(accounts.csv)"] --> Sync["AccountSyncService"]
    Sync --> Client["DataverseClient<br/>(typed HttpClient)"]
    Client --> Retry["Resilience handler<br/>(retry 429/5xx, Retry-After)"]
    Retry --> Auth["DataverseAuthHandler<br/>(adds bearer token)"]
    Auth --> API["Dataverse Web API<br/>/api/data/v9.2"]
    Auth -. token .-> MSAL["MsalTokenProvider"]
    MSAL -. client credentials .-> Entra["Microsoft Entra ID"]
```

| Project | Purpose |
| --- | --- |
| `src/D365Sync.Core` | Options, MSAL token provider, auth handler, `DataverseClient` (query, upsert), CSV source and `AccountSyncService` |
| `src/D365Sync.Worker` | .NET Worker Service host: configuration, DI, logging; runs the sync |
| `tests/D365Sync.Tests` | xUnit tests: paging, upsert mapping, key escaping, error messages, per-record failures, 429 retry |

## Setup

You need a Dynamics 365 or Power Platform environment with Dataverse (a Dynamics 365 Sales trial works).

1. **App registration**: in the Microsoft Entra admin center, register a single-tenant app and create a client secret. Note the tenant ID and client ID.
2. **Application user**: in the Power Platform admin center, open the environment, go to *Settings > Users + permissions > Application users*, add the app, and assign a security role. Use a least-privilege custom role outside of demos.
3. **Alternate key**: in Power Apps, open the *Account* table, go to *Keys*, and add a key on **Account Number**. Wait until its status is *Active*.
4. **Configuration**: secrets stay out of the repo. Run `dotnet user-secrets init --project src/D365Sync.Worker`, then add these values with Visual Studio's *Manage User Secrets* (or `dotnet user-secrets set`):

```json
{
  "Dataverse": {
    "Url": "https://<your-org>.crm.dynamics.com",
    "TenantId": "<tenant id>",
    "ClientId": "<client id>",
    "ClientSecret": "<client secret>"
  }
}
```

In Azure, the same settings would come from Key Vault, ideally with a certificate or managed identity instead of a secret.

## Run

```bash
dotnet run --project src/D365Sync.Worker
```

The worker reads `src/D365Sync.Worker/data/accounts.csv` and upserts each row into the `accounts` table:

```text
Created SBA-1001 Lopez Tower Services
Created SBA-1002 Palm Beach Wireless
Created SBA-1003 Everglades Site Co
Sync done: 3 created, 0 updated, 0 failed
```

Running it again updates the same rows instead of creating duplicates:

```text
Sync done: 0 created, 3 updated, 0 failed
```

## Test

```bash
dotnet test
```

The tests replace only the network (a fake `HttpMessageHandler`) and the token provider, so they exercise the real URLs, headers, JSON and status handling. The retry test builds the production DI pipeline (`AddDataverse`), returns `429` then `200`, and checks that the call succeeds on the retry with the bearer token attached.

## Design decisions

- **Raw Web API instead of the Dataverse SDK (`ServiceClient`)**: keeps the protocol visible (OData, headers, paging, status codes) and avoids a heavy dependency. `ServiceClient` would be a reasonable choice in a larger codebase.
- **Upsert on an alternate key instead of query-then-write**: half the calls (important under throttling limits) and no race between two runs creating the same record.
- **Resilience outside the business logic**: retries, backoff and `Retry-After` live in the HTTP pipeline, so the sync code stays simple and every call gets the same policy. Upserts are idempotent, so retrying them is safe.
- **Dataverse error details**: `EnsureSuccessStatusCode()` discards the response body, so the client reads it and includes Dataverse's error message in the exception.

## Next steps

- Event-driven direction: send Dataverse change events to Azure Service Bus and process them in the worker
- `$batch` requests for bulk loads
- Run on a schedule in Azure (Container Apps job or Functions) with Key Vault and managed identity

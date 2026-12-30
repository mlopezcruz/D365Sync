# D365Sync

![CI](https://github.com/mlopezcruz/D365Sync/actions/workflows/ci.yml/badge.svg)

A .NET 10 integration service for **Microsoft Dynamics 365** (Dataverse) that works in both directions:

- **Into Dynamics 365:** syncs records from an outside system through the **Dataverse Web API**, signing in server-to-server with OAuth client credentials, reading with OData paging, writing with idempotent upserts on an alternate key, and handling throttling with automatic retries.
- **Out of Dynamics 365:** Dataverse publishes account changes to an **Azure Service Bus** queue, and the worker processes them with loop prevention, retries with backoff and dead-lettering.

## What it shows

- **Server-to-server auth** with an Entra ID app registration, a Dataverse application user, and MSAL (OAuth 2.0 client credentials, token caching)
- **Dataverse Web API / OData v4**: `$select`, `$orderby`, server-driven paging with `Prefer: odata.maxpagesize` and `@odata.nextLink`
- **Idempotent upserts**: `PATCH accounts(accountnumber='…')` on an alternate key, so reruns update instead of duplicating; 201 vs 200 tells created from updated
- **Resilience**: `IHttpClientFactory` typed client plus `AddStandardResilienceHandler()` (Polly), which retries 429 and 5xx with backoff and honors `Retry-After`
- **Per-record error handling**: one bad row is logged and counted; the run keeps going
- **Testable design**: logic in a class library, a thin worker host, and xUnit tests that use a fake `HttpMessageHandler`, so no tests need a live Dynamics 365 environment
- **Event-driven outbound flow**: a Dataverse service endpoint and async Create/Update steps (with filtering attributes) send changes to Azure Service Bus; the worker reads them with `ServiceBusProcessor`
- **Keyless Azure access**: the worker uses `DefaultAzureCredential` and the *Azure Service Bus Data Receiver* role; Dataverse holds only a send-only key for one queue
- **Thin event, then fetch**: the worker takes the row ID from the event and reads the current row, so late, duplicate or out-of-order events are harmless
- **Loop prevention**: events caused by the integration's own writes are skipped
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
    API -- "account Create/Update<br/>(async step)" --> SB["Azure Service Bus<br/>queue"]
    SB --> Listener["QueueListener<br/>(ServiceBusProcessor)"]
    Listener --> Handler["AccountEventHandler<br/>(skip own changes, fetch latest)"]
    Handler --> Client
```

| Project | Purpose |
| --- | --- |
| `src/D365Sync.Core` | Options, MSAL token provider, auth handler, `DataverseClient` (query, get, upsert), CSV source, `AccountSyncService`, event parser and `AccountEventHandler` |
| `src/D365Sync.Worker` | .NET Worker Service host: configuration, DI, logging; runs the sync (`Worker`) or the queue consumer (`QueueListener`) |
| `tests/D365Sync.Tests` | xUnit tests: paging, upsert mapping, key escaping, error messages, per-record failures, 429 retry, event parsing, loop prevention |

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

5. **Service Bus (for the outbound flow)**: create a namespace (Basic tier is enough) and a queue. Add a queue-level shared access policy with **Send** only, for Dataverse. Give your own Azure account the **Azure Service Bus Data Receiver** role on the queue, and sign in with `az login`.
6. **Service endpoint**: run `pac tool prt` (Power Platform CLI) to open the Plugin Registration Tool, register a new service endpoint with the send-only connection string (designation *Queue*, format *JSON*), then register two steps on it: *Create* and *Update* of `account`, *PostOperation*, *Asynchronous*, with filtering attributes on the Update step.
7. Add the queue settings to user secrets:

```json
"ServiceBus": {
  "Namespace": "<your-namespace>.servicebus.windows.net",
  "Queue": "<your-queue>"
}
```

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

### Listen for changes from Dynamics 365

```bash
dotnet run --project src/D365Sync.Worker -- --Mode listen
```

Change an account in Dynamics 365 and the listener logs the latest values. Run the sync in a second terminal and the listener skips those events, because the integration made them:

```text
Update on SBA-1001 Lopez Tower Services: phone 561-555-1234, city Boca Raton
Processed: Update account 7615f43a-... (delivery 1)
SkippedOwnChange: Update account 7517f43a-... (delivery 1)
```

A message that can't be parsed is dead-lettered immediately. A transient failure is retried with backoff, and after the queue's max delivery count Service Bus moves the message to the dead-letter queue.

## Test

```bash
dotnet test
```

The tests replace only the network (a fake `HttpMessageHandler`) and the token provider, so they exercise the real URLs, headers, JSON and status handling. The retry test builds the production DI pipeline (`AddDataverse`), returns `429` then `200`, and checks that the call succeeds on the retry with the bearer token attached.

## Design decisions

- **Raw Web API instead of the Dataverse SDK (`ServiceClient`)**: keeps the protocol visible (OData, headers, paging, status codes) and avoids a heavy dependency. `ServiceClient` would be a reasonable choice in a larger codebase.
- **Upsert on an alternate key instead of query-then-write**: half the calls (important under throttling limits) and no race between two runs creating the same record.
- **Resilience outside the business logic**: retries, backoff and `Retry-After` live in the HTTP pipeline, so the sync code stays simple and every call gets the same policy. Upserts are idempotent, so retrying them is safe.
- **Thin events**: the worker trusts the event only for *which* row changed, then reads the row, so it always acts on current data and doesn't depend on the message's format beyond a few fields.
- **Completing messages manually**: a message is completed only after it's processed, so a crash mid-way means redelivery, not loss (at-least-once delivery; handling is idempotent).
- **Dataverse error details**: `EnsureSuccessStatusCode()` discards the response body, so the client reads it and includes Dataverse's error message in the exception.

## Next steps

- `$batch` requests for bulk loads
- Run on a schedule in Azure (Container Apps job or Functions) with Key Vault and managed identity

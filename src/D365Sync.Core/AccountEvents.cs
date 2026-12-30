using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace D365Sync.Core;

// Only the fields we need from Dataverse's execution context ("thin event").
public sealed record DataverseEvent(
    string MessageName, string EntityName, Guid EntityId, Guid InitiatingUserId, Guid CorrelationId)
{
    public static DataverseEvent Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        return new DataverseEvent(
            r.GetProperty("MessageName").GetString()!,
            r.GetProperty("PrimaryEntityName").GetString()!,
            r.GetProperty("PrimaryEntityId").GetGuid(),
            r.TryGetProperty("InitiatingUserId", out var u) ? u.GetGuid() : Guid.Empty,
            r.TryGetProperty("CorrelationId", out var c) ? c.GetGuid() : Guid.Empty);
    }
}

public enum EventOutcome { Processed, SkippedOwnChange, SkippedOtherTable, RecordGone }

public sealed class AccountEventHandler(DataverseClient dataverse, ILogger<AccountEventHandler> logger)
{
    public async Task<EventOutcome> HandleAsync(DataverseEvent e, Guid integrationUserId, CancellationToken ct = default)
    {
        if (e.EntityName != "account")
            return EventOutcome.SkippedOtherTable;

        // Loop prevention: our own sync writes fire events too. Don't echo them back.
        if (e.InitiatingUserId == integrationUserId)
            return EventOutcome.SkippedOwnChange;

        // Thin event, then fetch: always act on the latest state, not the message's snapshot.
        var account = await dataverse.GetByIdAsync<Account>(
            "accounts", e.EntityId, "name,accountnumber,telephone1,address1_city", ct);
        if (account is null)
            return EventOutcome.RecordGone;

        // In a real integration, this is where you'd write to the outside system.
        logger.LogInformation("{Message} on {AccountNumber} {Name}: phone {Phone}, city {City}",
            e.MessageName, account.AccountNumber, account.Name, account.Telephone1, account.Address1_City);
        return EventOutcome.Processed;
    }
}
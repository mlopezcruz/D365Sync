using System.Net;
using D365Sync.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace D365Sync.Tests;

public class AccountSyncServiceTests
{
    [Fact]
    public async Task SyncAsync_counts_results_and_keeps_going_after_a_failure()
    {
        var fake = new FakeHandler()
            .Respond(HttpStatusCode.Created, "{}")
            .Respond(HttpStatusCode.BadRequest, """{"error":{"message":"bad row"}}""")
            .Respond(HttpStatusCode.OK, "{}");
        var client = new DataverseClient(new HttpClient(fake)
        { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") });
        var sync = new AccountSyncService(client, NullLogger<AccountSyncService>.Instance);

        var summary = await sync.SyncAsync(Rows(
            new("A-1", "One", null, null),
            new("A-2", "Two", null, null),
            new("A-3", "Three", null, null)));

        Assert.Equal(new SyncSummary(Created: 1, Updated: 1, Failed: 1), summary);
        Assert.Equal(3, fake.Requests.Count);   // the failure didn't stop the run
    }

    private static async IAsyncEnumerable<SourceAccount> Rows(params SourceAccount[] rows)
    {
        foreach (var row in rows)
        {
            yield return row;
            await Task.Yield();
        }
    }
}
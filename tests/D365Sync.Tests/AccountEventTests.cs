using System.Net;
using D365Sync.Core;
using Microsoft.Extensions.Logging.Abstractions;

namespace D365Sync.Tests;

public class AccountEventTests
{
    private static readonly Guid AccountId = Guid.Parse("7615f43a-ac03-f211-b017-002248069910");
    private static readonly Guid Person = Guid.NewGuid();
    private static readonly Guid Integration = Guid.NewGuid();

    // Trimmed copy of the execution context Dataverse sends; extra fields are ignored.
    private static string Context(string message = "Update", string entity = "account", Guid? user = null) => $$"""
        {"BusinessUnitId":"bd26eaf6-dff9-f111-a2cd-000d3a3b9abb",
         "CorrelationId":"c7d90b71-2b0d-4ecb-862f-166901ea2f45",
         "Depth":1,
         "InitiatingUserId":"{{user ?? Person}}",
         "InputParameters":[],
         "MessageName":"{{message}}",
         "Mode":1,
         "PrimaryEntityId":"{{AccountId}}",
         "PrimaryEntityName":"{{entity}}"}
        """;

    private static (AccountEventHandler Handler, FakeHandler Fake) Create()
    {
        var fake = new FakeHandler();
        var client = new DataverseClient(new HttpClient(fake)
        { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") });
        return (new AccountEventHandler(client, NullLogger<AccountEventHandler>.Instance), fake);
    }

    [Fact]
    public void Parse_reads_the_fields_we_need_from_the_execution_context()
    {
        var e = DataverseEvent.Parse(Context());

        Assert.Equal("Update", e.MessageName);
        Assert.Equal("account", e.EntityName);
        Assert.Equal(AccountId, e.EntityId);
        Assert.Equal(Person, e.InitiatingUserId);
    }

    [Fact]
    public void Parse_throws_when_a_required_field_is_missing()
    {
        Assert.Throws<KeyNotFoundException>(() => DataverseEvent.Parse("""{"MessageName":"Update"}"""));
    }

    [Fact]
    public async Task Our_own_changes_are_skipped_without_calling_Dataverse()
    {
        var (handler, fake) = Create();

        var outcome = await handler.HandleAsync(DataverseEvent.Parse(Context(user: Integration)), Integration);

        Assert.Equal(EventOutcome.SkippedOwnChange, outcome);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task Other_tables_are_skipped()
    {
        var (handler, fake) = Create();

        var outcome = await handler.HandleAsync(DataverseEvent.Parse(Context(entity: "contact")), Integration);

        Assert.Equal(EventOutcome.SkippedOtherTable, outcome);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task A_change_by_a_person_fetches_the_latest_row()
    {
        var (handler, fake) = Create();
        fake.Respond(HttpStatusCode.OK,
            """{"name":"Lopez Tower Services","accountnumber":"SBA-1001","telephone1":"561-555-1234"}""");

        var outcome = await handler.HandleAsync(DataverseEvent.Parse(Context()), Integration);

        Assert.Equal(EventOutcome.Processed, outcome);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Contains($"accounts({AccountId})", request.Url);
    }

    [Fact]
    public async Task A_row_deleted_after_the_event_is_reported_as_gone()
    {
        var (handler, fake) = Create();
        fake.Respond(HttpStatusCode.NotFound, """{"error":{"message":"Does Not Exist"}}""");

        var outcome = await handler.HandleAsync(DataverseEvent.Parse(Context()), Integration);

        Assert.Equal(EventOutcome.RecordGone, outcome);
    }
}
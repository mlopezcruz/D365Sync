using System.Net;
using D365Sync.Core;

namespace D365Sync.Tests;

public class DataverseClientTests
{
    private static (DataverseClient Client, FakeHandler Fake) Create()
    {
        var fake = new FakeHandler();
        var http = new HttpClient(fake) { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") };
        return (new DataverseClient(http), fake);
    }

    [Fact]
    public async Task QueryAsync_follows_nextLink_until_the_last_page()
    {
        var (client, fake) = Create();
        fake.Respond(HttpStatusCode.OK, """
                {"value":[{"name":"A"},{"name":"B"}],
                 "@odata.nextLink":"https://test.crm.dynamics.com/api/data/v9.2/accounts?$skiptoken=page2"}
                """)
            .Respond(HttpStatusCode.OK, """{"value":[{"name":"C"}]}""");

        var names = new List<string?>();
        await foreach (var a in client.QueryAsync<Account>("accounts?$select=name"))
            names.Add(a.Name);

        Assert.Equal(new string?[] { "A", "B", "C" }, names);
        Assert.Equal(2, fake.Requests.Count);
        Assert.Contains("skiptoken=page2", fake.Requests[1].Url);
    }

    [Theory]
    [InlineData(HttpStatusCode.Created, UpsertResult.Created)]
    [InlineData(HttpStatusCode.OK, UpsertResult.Updated)]
    public async Task UpsertAsync_patches_by_alternate_key_and_maps_the_status(HttpStatusCode status, UpsertResult expected)
    {
        var (client, fake) = Create();
        fake.Respond(status, """{"accountnumber":"SBA-1001"}""");

        var result = await client.UpsertAsync("accounts", "accountnumber", "SBA-1001", new { name = "Test" });

        Assert.Equal(expected, result);
        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Contains("accounts(accountnumber='SBA-1001')", request.Url);
        Assert.Contains("\"name\":\"Test\"", request.Body);
    }

    [Fact]
    public async Task UpsertAsync_escapes_single_quotes_in_the_key()
    {
        var (client, fake) = Create();
        fake.Respond(HttpStatusCode.Created, "{}");

        await client.UpsertAsync("accounts", "accountnumber", "O'Brien-1", new { name = "Test" });

        Assert.Contains("accountnumber='O''Brien-1'", fake.Requests[0].Url);
    }

    [Fact]
    public async Task UpsertAsync_surfaces_the_dataverse_error_message()
    {
        var (client, fake) = Create();
        fake.Respond(HttpStatusCode.BadRequest,
            """{"error":{"code":"0x80040203","message":"Invalid value for telephone1"}}""");

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.UpsertAsync("accounts", "accountnumber", "SBA-1001", new { name = "Test" }));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Contains("Invalid value for telephone1", ex.Message);
    }
}
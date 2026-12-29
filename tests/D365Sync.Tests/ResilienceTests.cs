using System.Net;
using D365Sync.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace D365Sync.Tests;

public class ResilienceTests
{
    private sealed class FakeTokenProvider : ITokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken ct) => Task.FromResult("fake-token");
    }

    [Fact]
    public async Task A_throttled_request_is_retried_after_429()
    {
        var fake = new FakeHandler()
            .Respond(HttpStatusCode.TooManyRequests, retryAfter: TimeSpan.FromSeconds(1))
            .Respond(HttpStatusCode.OK, "{}");

        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:Url"] = "https://test.crm.dynamics.com",
            ["Dataverse:TenantId"] = "tenant",
            ["Dataverse:ClientId"] = "client",
            ["Dataverse:ClientSecret"] = "secret",
        }).Build();

        var services = new ServiceCollection();
        services.AddDataverse(config);                                  // same pipeline as production
        services.AddSingleton<ITokenProvider, FakeTokenProvider>();     // replaces MSAL
        services.AddHttpClient<DataverseClient>().ConfigurePrimaryHttpMessageHandler(() => fake);

        using var provider = services.BuildServiceProvider();
        var client = provider.GetRequiredService<DataverseClient>();

        var result = await client.UpsertAsync("accounts", "accountnumber", "SBA-1001", new { name = "Test" });

        Assert.Equal(UpsertResult.Updated, result);
        Assert.Equal(2, fake.Requests.Count);                           // 429, then the retry
        Assert.All(fake.Requests, r => Assert.Equal("Bearer fake-token", r.Auth));
    }
}
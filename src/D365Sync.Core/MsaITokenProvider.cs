using Microsoft.Extensions.Options;
using Microsoft.Identity.Client;

namespace D365Sync.Core;

public interface ITokenProvider
{
    Task<string> GetTokenAsync(CancellationToken ct);
}

// Singleton: MSAL caches the token in memory and renews it before it expires.
public sealed class MsalTokenProvider : ITokenProvider
{
    private readonly IConfidentialClientApplication _app;
    private readonly string[] _scopes;

    public MsalTokenProvider(IOptions<DataverseOptions> options)
    {
        var o = options.Value;
        _app = ConfidentialClientApplicationBuilder.Create(o.ClientId)
            .WithClientSecret(o.ClientSecret)
            .WithAuthority($"https://login.microsoftonline.com/{o.TenantId}")
            .Build();
        _scopes = [$"{o.Url.TrimEnd('/')}/.default"];
    }

    public async Task<string> GetTokenAsync(CancellationToken ct)
    {
        var result = await _app.AcquireTokenForClient(_scopes).ExecuteAsync(ct);
        return result.AccessToken;
    }
}
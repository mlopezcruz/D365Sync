using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace D365Sync.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDataverse(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<DataverseOptions>(config.GetSection("Dataverse"));
        services.AddSingleton<ITokenProvider, MsalTokenProvider>();
        services.AddTransient<DataverseAuthHandler>();

        services.AddHttpClient<DataverseClient>((sp, http) =>
        {
            var o = sp.GetRequiredService<IOptions<DataverseOptions>>().Value;
            http.BaseAddress = new Uri($"{o.Url.TrimEnd('/')}/api/data/v9.2/");
            http.DefaultRequestHeaders.Add("OData-MaxVersion", "4.0");
            http.DefaultRequestHeaders.Add("OData-Version", "4.0");
            http.DefaultRequestHeaders.Add("Accept", "application/json");
        })
            .AddHttpMessageHandler<DataverseAuthHandler>()
            .AddStandardResilienceHandler();   // retries 429/5xx with backoff, honors Retry-After

        return services;
    }
}
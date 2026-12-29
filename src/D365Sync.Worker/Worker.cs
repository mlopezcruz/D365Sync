using D365Sync.Core;

namespace D365Sync.Worker;

public class Worker(
    IServiceScopeFactory scopes, IHostEnvironment env, IConfiguration config,
    ILogger<Worker> logger, IHostApplicationLifetime lifetime) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sync = scope.ServiceProvider.GetRequiredService<AccountSyncService>();

        var path = Path.Combine(env.ContentRootPath, config["Sync:SourceFile"] ?? "data/accounts.csv");
        var summary = await sync.SyncAsync(new CsvAccountSource(path).ReadAsync(ct), ct);

        logger.LogInformation("Sync done: {Created} created, {Updated} updated, {Failed} failed",
            summary.Created, summary.Updated, summary.Failed);
        lifetime.StopApplication();
    }
}
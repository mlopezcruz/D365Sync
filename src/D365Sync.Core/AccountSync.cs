using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;

namespace D365Sync.Core;

public sealed record SourceAccount(string AccountNumber, string Name, string? Phone, string? City);

public sealed record SyncSummary(int Created, int Updated, int Failed);

public sealed class CsvAccountSource(string path)
{
    public async IAsyncEnumerable<SourceAccount> ReadAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var header = true;
        await foreach (var line in File.ReadLinesAsync(path, ct))
        {
            if (header) { header = false; continue; }
            if (string.IsNullOrWhiteSpace(line)) continue;

            var f = line.Split(',');
            yield return new SourceAccount(f[0].Trim(), f[1].Trim(), Blank(f[2]), Blank(f[3]));
        }
    }

    private static string? Blank(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

public sealed class AccountSyncService(DataverseClient dataverse, ILogger<AccountSyncService> logger)
{
    public async Task<SyncSummary> SyncAsync(IAsyncEnumerable<SourceAccount> source, CancellationToken ct = default)
    {
        int created = 0, updated = 0, failed = 0;

        await foreach (var a in source.WithCancellation(ct))
        {
            try
            {
                // Property names must match Dataverse logical names exactly.
                var body = new { name = a.Name, telephone1 = a.Phone, address1_city = a.City };
                var result = await dataverse.UpsertAsync("accounts", "accountnumber", a.AccountNumber, body, ct);

                if (result == UpsertResult.Created) created++; else updated++;
                logger.LogInformation("{Result} {AccountNumber} {Name}", result, a.AccountNumber, a.Name);
            }
            catch (HttpRequestException ex)
            {
                // One bad record shouldn't stop the run.
                failed++;
                logger.LogError(ex, "Failed to sync {AccountNumber}", a.AccountNumber);
            }
        }

        return new SyncSummary(created, updated, failed);
    }
}
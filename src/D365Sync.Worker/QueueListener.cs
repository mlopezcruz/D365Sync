using System.Text.Json;
using Azure.Identity;
using Azure.Messaging.ServiceBus;
using D365Sync.Core;

namespace D365Sync.Worker;

public sealed class QueueListener(IServiceScopeFactory scopes, IConfiguration config, ILogger<QueueListener> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        // Who are we? Used to skip events caused by our own writes.
        Guid selfId;
        using (var scope = scopes.CreateScope())
            selfId = (await scope.ServiceProvider.GetRequiredService<DataverseClient>().WhoAmIAsync(ct)).UserId;

        var queue = config["ServiceBus:Queue"] ?? "dataverse-accounts";

        // No connection string: your Azure sign-in plus the Data Receiver role.
        await using var client = new ServiceBusClient(config["ServiceBus:Namespace"], new DefaultAzureCredential());
        await using var processor = client.CreateProcessor(queue, new ServiceBusProcessorOptions
        {
            AutoCompleteMessages = false,   // complete only after we succeed
            MaxConcurrentCalls = 1
        });

        processor.ProcessMessageAsync += async args =>
        {
            DataverseEvent e;
            try
            {
                e = DataverseEvent.Parse(args.Message.Body.ToString());
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or FormatException or InvalidOperationException)
            {
                // Retrying won't fix a message we can't read: dead-letter it now.
                logger.LogError(ex, "Unreadable message {MessageId}; dead-lettering", args.Message.MessageId);
                await args.DeadLetterMessageAsync(args.Message, "Unparseable", ex.Message, args.CancellationToken);
                return;
            }

            try
            {
                using var scope = scopes.CreateScope();
                var handler = scope.ServiceProvider.GetRequiredService<AccountEventHandler>();
                var outcome = await handler.HandleAsync(e, selfId, args.CancellationToken);

                logger.LogInformation("{Outcome}: {Message} {Entity} {Id} (delivery {Count})",
                    outcome, e.MessageName, e.EntityName, e.EntityId, args.Message.DeliveryCount);
                await args.CompleteMessageAsync(args.Message, args.CancellationToken);
            }
            catch (Exception ex)
            {
                // Transient failure: wait 2, 4, 8, 16… seconds (max 30) before putting it back,
                // so 10 deliveries don't burn out in seconds. After 10, Service Bus dead-letters it.
                var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, args.Message.DeliveryCount)));
                logger.LogWarning(ex, "Failed {Id} (delivery {Count}); retrying in {Delay}s",
                    e.EntityId, args.Message.DeliveryCount, delay.TotalSeconds);
                await Task.Delay(delay, args.CancellationToken);
                await args.AbandonMessageAsync(args.Message, cancellationToken: args.CancellationToken);
            }
        };

        processor.ProcessErrorAsync += args =>
        {
            logger.LogError(args.Exception, "Service Bus error ({Source})", args.ErrorSource);
            return Task.CompletedTask;
        };

        await processor.StartProcessingAsync(ct);
        logger.LogInformation("Listening on {Queue}. Press Ctrl+C to stop.", queue);

        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) { }

        await processor.StopProcessingAsync();
    }
}
using D365Sync.Core;
using D365Sync.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDataverse(builder.Configuration);
builder.Services.AddTransient<AccountSyncService>();
builder.Services.AddTransient<AccountEventHandler>();

// "sync" (default): push the CSV into Dynamics 365. "listen": process events from the queue.
if (string.Equals(builder.Configuration["Mode"], "listen", StringComparison.OrdinalIgnoreCase))
    builder.Services.AddHostedService<QueueListener>();
else
    builder.Services.AddHostedService<Worker>();

builder.Build().Run();
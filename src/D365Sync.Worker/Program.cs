using D365Sync.Core;
using D365Sync.Worker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddDataverse(builder.Configuration);
builder.Services.AddTransient<AccountSyncService>();
builder.Services.AddHostedService<Worker>();
builder.Build().Run();
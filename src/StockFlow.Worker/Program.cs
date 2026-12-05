using StockFlow.Application.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

var builder = Host.CreateApplicationBuilder(args);

var redisSettings = builder.Configuration.GetSection("Redis").Get<RedisSettings>() ?? new RedisSettings();
if (redisSettings.Enabled && !string.IsNullOrWhiteSpace(redisSettings.ConnectionString))
{
    // Forward processed worker events to Redis so StockFlow.Api relays them across SignalR backplane
    builder.Services.AddSingleton<IRealtimeNotifier, RedisRealtimeNotifier>();
}

builder.Services.AddInfrastructure(builder.Configuration, registerBackgroundWorkers: false);
builder.Services.AddBackgroundWorkers(redisSettings);

var host = builder.Build();
await host.RunAsync();

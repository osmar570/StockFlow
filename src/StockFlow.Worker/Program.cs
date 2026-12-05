using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSerilog((_, loggerConfig) =>
{
    loggerConfig
        .MinimumLevel.Information()
        .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("Service", "StockFlow.Worker")
        .WriteTo.Console(new RenderedCompactJsonFormatter());
});

var otlpEndpoint = builder.Configuration["OpenTelemetry:OtlpEndpoint"];
builder.Services.AddOpenTelemetry()
    .ConfigureResource(r => r.AddService("StockFlow.Worker", serviceVersion: "1.0.0"))
    .WithTracing(tracing =>
    {
        tracing
            .AddSource(StockFlowTelemetry.ActivitySourceName)
            .AddHttpClientInstrumentation();

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            tracing.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
    });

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

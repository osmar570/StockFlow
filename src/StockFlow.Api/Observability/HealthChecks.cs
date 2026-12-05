using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using StockFlow.Application.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Api.Observability;

/// <summary>Readiness probe verifying PostgreSQL connectivity.</summary>
public sealed class PostgresReadinessHealthCheck : IHealthCheck
{
    private readonly AppDbContext _db;

    public PostgresReadinessHealthCheck(AppDbContext db) => _db = db;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _db.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("PostgreSQL connection ready.")
                : HealthCheckResult.Unhealthy("PostgreSQL cannot be reached.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL readiness probe failed.", ex);
        }
    }
}

/// <summary>Readiness probe verifying RabbitMQ broker connectivity (or healthy when disabled).</summary>
public sealed class RabbitMqReadinessHealthCheck : IHealthCheck
{
    private readonly IBrokerHealthChecker _broker;

    public RabbitMqReadinessHealthCheck(IBrokerHealthChecker broker) => _broker = broker;

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var status = _broker.GetStatus();
        return Task.FromResult(_broker.IsHealthy()
            ? HealthCheckResult.Healthy($"RabbitMQ status: {status}")
            : HealthCheckResult.Unhealthy($"RabbitMQ status: {status}"));
    }
}

/// <summary>Readiness probe verifying Redis backplane connectivity when Redis is enabled.</summary>
public sealed class RedisReadinessHealthCheck : IHealthCheck
{
    private readonly RedisSettings _settings;
    private readonly IServiceProvider _services;

    public RedisReadinessHealthCheck(IOptions<RedisSettings> settings, IServiceProvider services)
    {
        _settings = settings.Value;
        _services = services;
    }

    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.ConnectionString))
            return Task.FromResult(HealthCheckResult.Healthy("Redis disabled."));

        var mux = _services.GetService<IConnectionMultiplexer>();
        if (mux is null || !mux.IsConnected)
            return Task.FromResult(HealthCheckResult.Unhealthy("Redis connection is not ready."));

        return Task.FromResult(HealthCheckResult.Healthy("Redis connection ready."));
    }
}

/// <summary>Writes structured JSON responses for Kubernetes /health/live and /health/ready probes.</summary>
public static class HealthCheckResponseWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static Task WriteJsonAsync(HttpContext context, HealthReport report, string probeType)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = new
        {
            probe = probeType,
            status = report.Status.ToString(),
            timestamp = DateTime.UtcNow,
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
            checks = report.Entries.ToDictionary(
                kv => kv.Key,
                kv => new
                {
                    status = kv.Value.Status.ToString(),
                    description = kv.Value.Description,
                    durationMs = Math.Round(kv.Value.Duration.TotalMilliseconds, 2)
                })
        };

        return context.Response.WriteAsync(JsonSerializer.Serialize(payload, JsonOptions));
    }
}

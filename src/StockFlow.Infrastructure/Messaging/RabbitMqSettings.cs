using System.Globalization;
using System.Text;

namespace StockFlow.Infrastructure.Messaging;

public class RabbitMqSettings
{
    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5672;
    public string Username { get; set; } = "stockflow";
    public string Password { get; set; } = "stockflow";
    public string VirtualHost { get; set; } = "/";
    public string Exchange { get; set; } = "stockflow.events";
    public string RetryExchange { get; set; } = "stockflow.retry.exchange";
    public string DeadLetterExchange { get; set; } = "stockflow.dlx";
    public string DeadLetterQueue { get; set; } = "stockflow.dlq";
    public int OutboxPollingIntervalMs { get; set; } = 1000;
    public int QueueFullThreshold { get; set; } = 100;
    public int MaxConsumerRetries { get; set; } = 3;
    public int RetryBaseDelayMs { get; set; } = 2000;
    public int MaxPublisherChannels { get; set; } = 8;
    public string ClientProvidedName { get; set; } = "stockflow-app";
}

public static class RabbitMqQueues
{
    public const string Audit = "stockflow.audit.queue";
    public const string Alerts = "stockflow.alerts.queue";
    public const string Orders = "stockflow.orders.queue";
    public const string Dashboard = "stockflow.dashboard.queue";

    public static string RetryQueueFor(string queueName) => $"{queueName}.retry";
}

/// <summary>Bounded exponential-backoff retry policy helpers for RabbitMQ consumer deliveries.</summary>
public static class RabbitMqRetryPolicy
{
    public const string RetryCountHeader = "x-retry-count";
    public const string OriginalRoutingKeyHeader = "x-original-routing-key";
    public const string LastErrorHeader = "x-last-error";

    public static int GetRetryCount(IDictionary<string, object>? headers)
    {
        if (headers is null || !headers.TryGetValue(RetryCountHeader, out var raw) || raw is null)
            return 0;

        return raw switch
        {
            int i => Math.Max(0, i),
            long l => (int)Math.Clamp(l, 0, int.MaxValue),
            short s => Math.Max(0, (int)s),
            byte b => b,
            byte[] bytes when int.TryParse(Encoding.UTF8.GetString(bytes), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => Math.Max(0, parsed),
            string str when int.TryParse(str, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => Math.Max(0, parsed),
            _ => 0
        };
    }

    public static bool ShouldRetry(int currentRetryCount, int maxRetries) =>
        currentRetryCount < Math.Max(0, maxRetries);

    public static int ComputeBackoffDelayMs(int attempt, int baseDelayMs, int maxDelayMs = 60_000)
    {
        var safeAttempt = Math.Clamp(attempt, 1, 10);
        var safeBase = Math.Max(100, baseDelayMs);
        var delay = (long)safeBase * (1L << (safeAttempt - 1));
        return (int)Math.Min(Math.Max(safeBase, maxDelayMs), delay);
    }

    public static string ResolveOriginalRoutingKey(string deliveryRoutingKey, IDictionary<string, object>? headers)
    {
        if (headers is not null)
        {
            if (TryReadHeaderString(headers, OriginalRoutingKeyHeader, out var original) && !string.IsNullOrWhiteSpace(original))
                return original;

            if (TryReadHeaderString(headers, "routing-key", out var rk) && !string.IsNullOrWhiteSpace(rk))
                return rk;
        }

        return deliveryRoutingKey;
    }

    private static bool TryReadHeaderString(IDictionary<string, object> headers, string key, out string value)
    {
        value = string.Empty;
        if (!headers.TryGetValue(key, out var raw) || raw is null)
            return false;

        value = raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => raw.ToString() ?? string.Empty
        };
        return true;
    }
}

/// <summary>Transactional Outbox record guaranteeing reliable at-least-once publishing with distributed trace propagation.</summary>
public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string? CorrelationId { get; set; }
    public string? TraceParent { get; set; }
    public DateTime OccurredAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? Error { get; set; }
    public int RetryCount { get; set; }
}

/// <summary>Signal to wake up the Outbox publisher immediately after a database commit (in-process and optionally cross-process via Redis).</summary>
public sealed class OutboxSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);
    private readonly Action? _onExternalNotify;

    public OutboxSignal(Action? onExternalNotify = null)
    {
        _onExternalNotify = onExternalNotify;
    }

    public void Notify()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
        }

        try { _onExternalNotify?.Invoke(); }
        catch { /* best-effort cross-process wakeup; polling remains as fallback */ }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) =>
        _signal.WaitAsync(timeout, ct);

    public void Dispose() => _signal.Dispose();
}

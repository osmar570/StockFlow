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
    public string DeadLetterExchange { get; set; } = "stockflow.dlx";
    public string DeadLetterQueue { get; set; } = "stockflow.dlq";
    public int OutboxPollingIntervalMs { get; set; } = 1000;
    public int QueueFullThreshold { get; set; } = 100;
}

public static class RabbitMqQueues
{
    public const string Audit = "stockflow.audit.queue";
    public const string Alerts = "stockflow.alerts.queue";
    public const string Orders = "stockflow.orders.queue";
    public const string Dashboard = "stockflow.dashboard.queue";
}

/// <summary>Transactional Outbox record guaranteeing reliable at-least-once publishing to RabbitMQ.</summary>
public class OutboxMessage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EventId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string RoutingKey { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public DateTime OccurredAt { get; set; }
    public DateTime? ProcessedAt { get; set; }
    public string? Error { get; set; }
    public int RetryCount { get; set; }
}

/// <summary>In-process signal to wake up the Outbox publisher immediately after a database commit.</summary>
public sealed class OutboxSignal : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0, 1);

    public void Notify()
    {
        if (_signal.CurrentCount == 0)
        {
            try { _signal.Release(); }
            catch (SemaphoreFullException) { }
        }
    }

    public Task<bool> WaitAsync(TimeSpan timeout, CancellationToken ct) =>
        _signal.WaitAsync(timeout, ct);

    public void Dispose() => _signal.Dispose();
}

using System.Diagnostics;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using StockFlow.Application;
using StockFlow.Application.Events;

namespace StockFlow.Infrastructure.Messaging;

/// <summary>Reads unpublished OutboxMessages from PostgreSQL and publishes them reliably to RabbitMQ.</summary>
public sealed class OutboxPublisherWorker : BackgroundService
{
    private const int MaxRetries = 10;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly OutboxSignal _signal;
    private readonly RabbitMqSettings _settings;
    private readonly ILogger<OutboxPublisherWorker> _logger;

    public OutboxPublisherWorker(
        IServiceScopeFactory scopeFactory,
        OutboxSignal signal,
        IOptions<RabbitMqSettings> settings,
        ILogger<OutboxPublisherWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _signal = signal;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(250, _settings.OutboxPollingIntervalMs));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Outbox publisher cycle failed; will retry.");
            }

            try
            {
                await _signal.WaitAsync(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task ProcessBatchAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        if (db.Database.IsRelational())
        {
            // Multi-replica safe: lock only unlocked rows so parallel instances never double-publish
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var pending = await db.OutboxMessages
                .FromSqlInterpolated($"""
                    SELECT * FROM "OutboxMessages"
                    WHERE "ProcessedAt" IS NULL AND "RetryCount" < {MaxRetries}
                    ORDER BY "OccurredAt"
                    LIMIT 50
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(ct);

            if (pending.Count == 0)
            {
                await tx.CommitAsync(ct);
                return;
            }

            await PublishPendingBatchAsync(scope.ServiceProvider, db, pending, ct);
            await tx.CommitAsync(ct);
            return;
        }

        var inMemoryPending = await db.OutboxMessages
            .Where(m => m.ProcessedAt == null && m.RetryCount < MaxRetries)
            .OrderBy(m => m.OccurredAt)
            .Take(50)
            .ToListAsync(ct);

        if (inMemoryPending.Count == 0) return;

        await PublishPendingBatchAsync(scope.ServiceProvider, db, inMemoryPending, ct);
    }

    private async Task PublishPendingBatchAsync(
        IServiceProvider services,
        AppDbContext db,
        List<OutboxMessage> pending,
        CancellationToken ct)
    {
        var bus = services.GetRequiredService<IEventBus>();
        var processor = services.GetRequiredService<EventProcessingService>();

        foreach (var msg in pending)
        {
            var envelope = new EventEnvelope(
                msg.EventId,
                msg.EventType,
                msg.RoutingKey,
                msg.Payload,
                msg.OccurredAt,
                msg.CorrelationId,
                msg.TraceParent);
            using var correlationScope = CorrelationContext.BeginScope(msg.CorrelationId);
            try
            {
                if (_settings.Enabled)
                {
                    await bus.PublishAsync(envelope, ct);
                }
                else
                {
                    // In-process fallback when RabbitMQ is disabled (e.g., local dev without broker)
                    await processor.HandleAuditAsync(envelope, "in-process", ct);
                    await processor.HandleStockAlertAsync(envelope, ct);
                    await processor.HandleDashboardProjectionAsync(envelope, ct);
                }

                msg.ProcessedAt = DateTime.UtcNow;
                msg.Error = null;
            }
            catch (Exception ex)
            {
                msg.RetryCount++;
                msg.Error = ex.Message.Length > 500 ? ex.Message[..500] : ex.Message;
                _logger.LogWarning(ex, "Failed to publish OutboxMessage {Id} ({EventType}), attempt {Attempt}/{Max}",
                    msg.Id, msg.EventType, msg.RetryCount, MaxRetries);
            }
        }

        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Subscribes to RabbitMQ consumer queues and dispatches domain events to application handlers.</summary>
public sealed class RabbitMqConsumerWorker : BackgroundService
{
    private readonly RabbitMqConnectionProvider _provider;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<RabbitMqConsumerWorker> _logger;
    private readonly List<IModel> _channels = new();

    public RabbitMqConsumerWorker(
        RabbitMqConnectionProvider provider,
        IServiceScopeFactory scopeFactory,
        ILogger<RabbitMqConsumerWorker> logger)
    {
        _provider = provider;
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_provider.Settings.Enabled)
        {
            _logger.LogInformation("RabbitMQ consumers disabled (RabbitMq:Enabled = false). Using in-process dispatch.");
            return;
        }

        IConnection? connection = null;
        while (!stoppingToken.IsCancellationRequested && connection is null)
        {
            try
            {
                connection = _provider.GetConnection();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Waiting for RabbitMQ at {Host}:{Port}...",
                    _provider.Settings.Host, _provider.Settings.Port);
                await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
        }

        if (connection is null) return;

        StartConsumer(connection, RabbitMqQueues.Audit, async (processor, envelope, ct) =>
            await processor.HandleAuditAsync(envelope, RabbitMqQueues.Audit, ct), stoppingToken);

        StartConsumer(connection, RabbitMqQueues.Alerts, async (processor, envelope, ct) =>
            await processor.HandleStockAlertAsync(envelope, ct), stoppingToken);

        StartConsumer(connection, RabbitMqQueues.Orders, async (processor, envelope, ct) =>
            await processor.HandleOrderLifecycleAsync(envelope, RabbitMqQueues.Orders, ct), stoppingToken);

        StartConsumer(connection, RabbitMqQueues.Dashboard, async (processor, envelope, ct) =>
            await processor.HandleDashboardProjectionAsync(envelope, ct), stoppingToken);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("RabbitMQ consumers active on queues: {Queues}",
                string.Join(", ", RabbitMqQueues.Audit, RabbitMqQueues.Alerts, RabbitMqQueues.Orders, RabbitMqQueues.Dashboard));
        }

        try
        {
            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
    }

    private void StartConsumer(
        IConnection connection,
        string queueName,
        Func<EventProcessingService, EventEnvelope, CancellationToken, Task> handler,
        CancellationToken stoppingToken)
    {
        var channel = connection.CreateModel();
        channel.BasicQos(prefetchSize: 0, prefetchCount: 1, global: false);
        _channels.Add(channel);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.Received += async (_, ea) =>
        {
            var routingKey = RabbitMqRetryPolicy.ResolveOriginalRoutingKey(ea.RoutingKey, ea.BasicProperties?.Headers);
            var correlationId = ExtractHeaderString(ea.BasicProperties?.Headers, StockFlowTelemetry.CorrelationIdHeader)
                ?? ea.BasicProperties?.CorrelationId;
            var traceParent = ExtractHeaderString(ea.BasicProperties?.Headers, StockFlowTelemetry.TraceParentHeader);

            ActivityContext.TryParse(traceParent, null, out var parentContext);
            using var activity = parentContext != default
                ? StockFlowTelemetry.Source.StartActivity($"rabbitmq.consume {queueName}", ActivityKind.Consumer, parentContext)
                : StockFlowTelemetry.Source.StartActivity($"rabbitmq.consume {queueName}", ActivityKind.Consumer);

            activity?.SetTag("messaging.system", "rabbitmq");
            activity?.SetTag("messaging.destination.name", queueName);
            activity?.SetTag("messaging.rabbitmq.destination.routing_key", routingKey);
            if (!string.IsNullOrWhiteSpace(correlationId))
                activity?.SetTag("stockflow.correlation_id", correlationId);

            using var correlationScope = CorrelationContext.BeginScope(correlationId);
            using var logScope = _logger.BeginScope(new Dictionary<string, object?>
            {
                ["CorrelationId"] = correlationId ?? activity?.TraceId.ToString(),
                ["TraceId"] = activity?.TraceId.ToString(),
                ["Queue"] = queueName
            });

            try
            {
                var payload = Encoding.UTF8.GetString(ea.Body.ToArray());
                var eventId = Guid.TryParse(ea.BasicProperties?.MessageId, out var parsed)
                    ? parsed
                    : Guid.NewGuid();
                var eventType = ea.BasicProperties?.Type ?? routingKey;
                var occurredAt = ExtractOccurredAt(ea);

                var envelope = new EventEnvelope(eventId, eventType, routingKey, payload, occurredAt, correlationId, activity?.Id ?? traceParent);

                using var scope = _scopeFactory.CreateScope();
                var processor = scope.ServiceProvider.GetRequiredService<EventProcessingService>();
                await handler(processor, envelope, stoppingToken);

                channel.BasicAck(ea.DeliveryTag, multiple: false);
            }
            catch (Exception ex)
            {
                var retryCount = RabbitMqRetryPolicy.GetRetryCount(ea.BasicProperties?.Headers);
                if (RabbitMqRetryPolicy.ShouldRetry(retryCount, _provider.Settings.MaxConsumerRetries))
                {
                    var nextAttempt = retryCount + 1;
                    var delayMs = RabbitMqRetryPolicy.ComputeBackoffDelayMs(nextAttempt, _provider.Settings.RetryBaseDelayMs);

                    PublishToRetryQueue(channel, queueName, routingKey, ea, nextAttempt, delayMs, ex.Message);
                    channel.BasicAck(ea.DeliveryTag, multiple: false);

                    if (_logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.LogWarning(
                            ex,
                            "Consumer failure on queue {Queue} (routing key {RoutingKey}). Scheduled retry {Attempt}/{Max} after {DelayMs}ms.",
                            queueName,
                            routingKey,
                            nextAttempt,
                            _provider.Settings.MaxConsumerRetries,
                            delayMs);
                    }
                }
                else
                {
                    _logger.LogError(
                        ex,
                        "Consumer failure on queue {Queue} (routing key {RoutingKey}) exhausted {Max} retries. Routing to DLQ.",
                        queueName,
                        routingKey,
                        _provider.Settings.MaxConsumerRetries);
                    channel.BasicNack(ea.DeliveryTag, multiple: false, requeue: false);
                }
            }
        };

        channel.BasicConsume(queue: queueName, autoAck: false, consumer: consumer);
    }

    private void PublishToRetryQueue(
        IModel channel,
        string queueName,
        string originalRoutingKey,
        BasicDeliverEventArgs ea,
        int nextAttempt,
        int delayMs,
        string errorMessage)
    {
        var props = channel.CreateBasicProperties();
        props.Persistent = true;
        props.DeliveryMode = 2;
        props.ContentType = ea.BasicProperties?.ContentType ?? "application/json";
        props.MessageId = ea.BasicProperties?.MessageId ?? Guid.NewGuid().ToString();
        props.Type = ea.BasicProperties?.Type ?? originalRoutingKey;
        if (!string.IsNullOrWhiteSpace(ea.BasicProperties?.CorrelationId))
            props.CorrelationId = ea.BasicProperties.CorrelationId;
        if (ea.BasicProperties is not null)
            props.Timestamp = ea.BasicProperties.Timestamp;
        props.Expiration = delayMs.ToString(CultureInfo.InvariantCulture);

        var headers = ea.BasicProperties?.Headers is not null
            ? new Dictionary<string, object>(ea.BasicProperties.Headers)
            : new Dictionary<string, object>();

        headers[RabbitMqRetryPolicy.RetryCountHeader] = nextAttempt;
        headers[RabbitMqRetryPolicy.OriginalRoutingKeyHeader] = originalRoutingKey;
        headers["routing-key"] = originalRoutingKey;
        headers[RabbitMqRetryPolicy.LastErrorHeader] = errorMessage.Length > 300 ? errorMessage[..300] : errorMessage;
        props.Headers = headers;

        channel.BasicPublish(
            exchange: _provider.Settings.RetryExchange,
            routingKey: queueName,
            mandatory: false,
            basicProperties: props,
            body: ea.Body);
    }

    private static string? ExtractHeaderString(IDictionary<string, object>? headers, string key)
    {
        if (headers is null || !headers.TryGetValue(key, out var raw) || raw is null)
            return null;

        var value = raw switch
        {
            byte[] bytes => Encoding.UTF8.GetString(bytes),
            string s => s,
            _ => raw.ToString()
        };
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static DateTime ExtractOccurredAt(BasicDeliverEventArgs ea)
    {
        if (ea.BasicProperties?.Headers is not null &&
            ea.BasicProperties.Headers.TryGetValue("occurred-at", out var raw))
        {
            var str = raw is byte[] bytes ? Encoding.UTF8.GetString(bytes) : raw?.ToString();
            if (DateTime.TryParse(str, null, System.Globalization.DateTimeStyles.RoundtripKind, out var dt))
                return dt.ToUniversalTime();
        }
        if (ea.BasicProperties is not null && ea.BasicProperties.Timestamp.UnixTime > 0)
            return DateTimeOffset.FromUnixTimeSeconds(ea.BasicProperties.Timestamp.UnixTime).UtcDateTime;

        return DateTime.UtcNow;
    }

    public override void Dispose()
    {
        foreach (var ch in _channels)
        {
            try { ch.Close(); } catch { }
            ch.Dispose();
        }
        _channels.Clear();
        base.Dispose();
    }
}

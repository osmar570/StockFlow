using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using StockFlow.Application;
using StockFlow.Application.Events;

namespace StockFlow.Infrastructure.Messaging;

/// <summary>Manages the resilient RabbitMQ connection, topology declaration and health status.</summary>
public sealed class RabbitMqConnectionProvider : IBrokerHealthChecker, IDisposable
{
    private readonly RabbitMqSettings _settings;
    private readonly ILogger<RabbitMqConnectionProvider> _logger;
    private readonly object _lock = new();
    private IConnection? _connection;
    private bool _topologyDeclared;

    public RabbitMqConnectionProvider(
        IOptions<RabbitMqSettings> settings,
        ILogger<RabbitMqConnectionProvider> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    public RabbitMqSettings Settings => _settings;

    public IConnection GetConnection()
    {
        if (!_settings.Enabled)
            throw new InvalidOperationException("RabbitMQ is disabled in configuration.");

        lock (_lock)
        {
            if (_connection is { IsOpen: true })
                return _connection;

            _connection?.Dispose();

            var factory = new ConnectionFactory
            {
                HostName = _settings.Host,
                Port = _settings.Port,
                UserName = _settings.Username,
                Password = _settings.Password,
                VirtualHost = _settings.VirtualHost,
                DispatchConsumersAsync = true,
                AutomaticRecoveryEnabled = true,
                TopologyRecoveryEnabled = true,
                NetworkRecoveryInterval = TimeSpan.FromSeconds(5),
                RequestedConnectionTimeout = TimeSpan.FromSeconds(10)
            };

            _connection = factory.CreateConnection(
                string.IsNullOrWhiteSpace(_settings.ClientProvidedName) ? "stockflow-app" : _settings.ClientProvidedName);
            _topologyDeclared = false;
            EnsureTopology(_connection);
            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Connected to RabbitMQ at {Host}:{Port} (exchange: {Exchange})",
                    _settings.Host, _settings.Port, _settings.Exchange);
            }
            return _connection;
        }
    }

    public void EnsureTopology(IConnection connection)
    {
        if (_topologyDeclared) return;

        using var channel = connection.CreateModel();

        // Main topic exchange for all StockFlow domain events
        channel.ExchangeDeclare(
            exchange: _settings.Exchange,
            type: ExchangeType.Topic,
            durable: true,
            autoDelete: false);

        // Direct exchange routing failed deliveries into per-queue delayed retry queues
        channel.ExchangeDeclare(
            exchange: _settings.RetryExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false);

        // Dead-letter exchange & queue for failed messages after retries are exhausted
        channel.ExchangeDeclare(
            exchange: _settings.DeadLetterExchange,
            type: ExchangeType.Fanout,
            durable: true,
            autoDelete: false);

        channel.QueueDeclare(
            queue: _settings.DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false);

        channel.QueueBind(_settings.DeadLetterQueue, _settings.DeadLetterExchange, string.Empty);

        var dlxArgs = new Dictionary<string, object>
        {
            ["x-dead-letter-exchange"] = _settings.DeadLetterExchange
        };

        DeclareAndBind(channel, RabbitMqQueues.Audit, dlxArgs, "#");
        DeclareAndBind(channel, RabbitMqQueues.Alerts, dlxArgs, "stock.low", "stock.restored", "stock.reservation_released", "product.updated", "product.deleted");
        DeclareAndBind(channel, RabbitMqQueues.Orders, dlxArgs, "order.#", "checkout.#", "payment.#");
        DeclareAndBind(channel, RabbitMqQueues.Dashboard, dlxArgs, "product.#", "stock.#", "order.#", "checkout.#", "payment.#");

        _topologyDeclared = true;
    }

    private void DeclareAndBind(IModel channel, string queueName, IDictionary<string, object> args, params string[] routingKeys)
    {
        channel.QueueDeclare(
            queue: queueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: args);

        foreach (var key in routingKeys)
        {
            channel.QueueBind(queueName, _settings.Exchange, key);
        }

        // Companion delayed retry queue: expired messages dead-letter back exclusively to the originating queue
        var retryQueue = RabbitMqQueues.RetryQueueFor(queueName);
        var retryArgs = new Dictionary<string, object>
        {
            ["x-dead-letter-exchange"] = string.Empty,
            ["x-dead-letter-routing-key"] = queueName
        };

        channel.QueueDeclare(
            queue: retryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: retryArgs);

        channel.QueueBind(retryQueue, _settings.RetryExchange, queueName);
    }

    public string GetStatus()
    {
        if (!_settings.Enabled)
            return "Disabled (In-Process)";

        try
        {
            return _connection is { IsOpen: true }
                ? "Connected"
                : GetConnection().IsOpen ? "Connected" : "Disconnected";
        }
        catch
        {
            return "Disconnected";
        }
    }

    public bool IsHealthy()
    {
        if (!_settings.Enabled)
            return true;
        return GetStatus() == "Connected";
    }

    public List<(string QueueName, string Purpose, bool IsDeadLetter, uint MessageCount, uint ConsumerCount)> InspectQueues()
    {
        var specs = new (string Name, string Purpose, bool IsDlq)[]
        {
            (RabbitMqQueues.Audit, "Event audit trail & SignalR push (#)", false),
            (RabbitMqQueues.Alerts, "Low-stock alert automation (stock.low, stock.restored, product.*)", false),
            (RabbitMqQueues.Orders, "Order lifecycle tracking (order.#)", false),
            (RabbitMqQueues.Dashboard, "Dashboard read-model projection (product.#, stock.#, order.#)", false),
            (_settings.DeadLetterQueue, "Dead-letter queue for failed messages (stockflow.dlx)", true)
        };

        var connection = GetConnection();
        var results = new List<(string, string, bool, uint, uint)>(specs.Length);

        foreach (var (name, purpose, isDlq) in specs)
        {
            using var channel = connection.CreateModel();
            var ok = channel.QueueDeclarePassive(name);
            results.Add((name, purpose, isDlq, ok.MessageCount, ok.ConsumerCount));
        }

        return results;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _connection?.Dispose();
            _connection = null;
        }
    }
}

/// <summary>Publishes event envelopes to the RabbitMQ topic exchange using a bounded pool of confirm-enabled channels.</summary>
public sealed class RabbitMqEventBus : IEventBus, IDisposable
{
    private readonly RabbitMqConnectionProvider _provider;
    private readonly ILogger<RabbitMqEventBus> _logger;
    private readonly ConcurrentBag<IModel> _channelPool = new();
    private readonly SemaphoreSlim _poolGate;
    private volatile bool _disposed;

    public RabbitMqEventBus(RabbitMqConnectionProvider provider, ILogger<RabbitMqEventBus> logger)
    {
        _provider = provider;
        _logger = logger;
        var maxChannels = Math.Clamp(provider.Settings.MaxPublisherChannels, 1, 64);
        _poolGate = new SemaphoreSlim(maxChannels, maxChannels);
    }

    public int PooledChannelCount => _channelPool.Count;

    public async Task PublishAsync(EventEnvelope envelope, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        ActivityContext.TryParse(envelope.TraceParent, null, out var parentContext);
        using var activity = parentContext != default
            ? StockFlowTelemetry.Source.StartActivity($"rabbitmq.publish {envelope.RoutingKey}", ActivityKind.Producer, parentContext)
            : StockFlowTelemetry.Source.StartActivity($"rabbitmq.publish {envelope.RoutingKey}", ActivityKind.Producer);

        var correlationId = envelope.CorrelationId ?? CorrelationContext.Current ?? activity?.TraceId.ToString();
        var activeTraceParent = activity?.Id ?? envelope.TraceParent;

        activity?.SetTag("messaging.system", "rabbitmq");
        activity?.SetTag("messaging.destination.name", _provider.Settings.Exchange);
        activity?.SetTag("messaging.rabbitmq.destination.routing_key", envelope.RoutingKey);
        activity?.SetTag("messaging.message.id", envelope.EventId.ToString());
        if (!string.IsNullOrWhiteSpace(correlationId))
            activity?.SetTag("stockflow.correlation_id", correlationId);

        await _poolGate.WaitAsync(ct);
        IModel? channel = null;
        var healthy = false;
        try
        {
            channel = RentOrCreateChannel();

            var props = channel.CreateBasicProperties();
            props.Persistent = true;
            props.DeliveryMode = 2;
            props.ContentType = "application/json";
            props.MessageId = envelope.EventId.ToString();
            props.Type = envelope.EventType;
            if (!string.IsNullOrWhiteSpace(correlationId))
                props.CorrelationId = correlationId;
            props.Timestamp = new AmqpTimestamp(new DateTimeOffset(envelope.OccurredAt).ToUnixTimeSeconds());
            props.Headers = new Dictionary<string, object>
            {
                ["routing-key"] = envelope.RoutingKey,
                [RabbitMqRetryPolicy.OriginalRoutingKeyHeader] = envelope.RoutingKey,
                ["occurred-at"] = envelope.OccurredAt.ToString("O")
            };
            if (!string.IsNullOrWhiteSpace(correlationId))
                props.Headers[StockFlowTelemetry.CorrelationIdHeader] = correlationId;
            if (!string.IsNullOrWhiteSpace(activeTraceParent))
                props.Headers[StockFlowTelemetry.TraceParentHeader] = activeTraceParent;

            var body = Encoding.UTF8.GetBytes(envelope.Payload);

            channel.BasicPublish(
                exchange: _provider.Settings.Exchange,
                routingKey: envelope.RoutingKey,
                mandatory: false,
                basicProperties: props,
                body: body);

            channel.WaitForConfirmsOrDie(TimeSpan.FromSeconds(5));
            healthy = true;

            if (_logger.IsEnabled(LogLevel.Information))
            {
                _logger.LogInformation("Published event {EventType} ({EventId}) to exchange {Exchange} with routing key {RoutingKey}",
                    envelope.EventType, envelope.EventId, _provider.Settings.Exchange, envelope.RoutingKey);
            }
        }
        finally
        {
            if (channel is not null)
            {
                if (healthy && channel.IsOpen && !_disposed)
                {
                    _channelPool.Add(channel);
                }
                else
                {
                    try { channel.Dispose(); } catch { }
                }
            }

            _poolGate.Release();
        }
    }

    private IModel RentOrCreateChannel()
    {
        while (_channelPool.TryTake(out var existing))
        {
            if (existing.IsOpen)
                return existing;

            try { existing.Dispose(); } catch { }
        }

        var connection = _provider.GetConnection();
        var created = connection.CreateModel();
        created.ConfirmSelect();
        return created;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        while (_channelPool.TryTake(out var channel))
        {
            try { channel.Close(); } catch { }
            try { channel.Dispose(); } catch { }
        }

        _poolGate.Dispose();
    }
}

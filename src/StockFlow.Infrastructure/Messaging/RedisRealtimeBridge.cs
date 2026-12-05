using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using StockFlow.Application;
using StockFlow.Application.Events;

namespace StockFlow.Infrastructure.Messaging;

/// <summary>Redis configuration for SignalR horizontal backplane and cross-process worker realtime relay.</summary>
public class RedisSettings
{
    public bool Enabled { get; set; }
    public string ConnectionString { get; set; } = string.Empty;
    public string ChannelPrefix { get; set; } = "StockFlow";
    public string RealtimeQueueKey { get; set; } = "stockflow:realtime:queue";
    public string OutboxNotifyChannel { get; set; } = "stockflow:outbox:notify";
}

/// <summary>Serialized realtime push message queued by StockFlow.Worker into Redis for StockFlow.Api SignalR fan-out.</summary>
public sealed record RealtimeBroadcastMessage(string Kind, string? PayloadJson, Guid? UserId);

/// <summary>Canonical realtime notification kinds pushed over Redis between Worker and API hosts.</summary>
public static class RealtimeBroadcastKinds
{
    public const string EventReceived = "EventReceived";
    public const string AlertUpdated = "AlertUpdated";
    public const string DashboardUpdated = "DashboardUpdated";
    public const string OrderUpdated = "OrderUpdated";
}

/// <summary>Pushes realtime notifications from a decoupled StockFlow.Worker process into Redis for SignalR relay.</summary>
public sealed class RedisRealtimeNotifier : IRealtimeNotifier
{
    private readonly IConnectionMultiplexer _redis;
    private readonly RedisSettings _settings;
    private readonly ILogger<RedisRealtimeNotifier> _logger;

    public RedisRealtimeNotifier(
        IConnectionMultiplexer redis,
        IOptions<RedisSettings> settings,
        ILogger<RedisRealtimeNotifier> logger)
    {
        _redis = redis;
        _settings = settings.Value;
        _logger = logger;
    }

    public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default) =>
        EnqueueAsync(new RealtimeBroadcastMessage(RealtimeBroadcastKinds.EventReceived, JsonSerializer.Serialize(eventLog), null));

    public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default) =>
        EnqueueAsync(new RealtimeBroadcastMessage(RealtimeBroadcastKinds.AlertUpdated, JsonSerializer.Serialize(alert), null));

    public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default) =>
        EnqueueAsync(new RealtimeBroadcastMessage(RealtimeBroadcastKinds.DashboardUpdated, null, null));

    public Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default) =>
        EnqueueAsync(new RealtimeBroadcastMessage(RealtimeBroadcastKinds.OrderUpdated, JsonSerializer.Serialize(notification), userId));

    private async Task EnqueueAsync(RealtimeBroadcastMessage message)
    {
        try
        {
            var db = _redis.GetDatabase();
            var payload = JsonSerializer.Serialize(message);
            await db.ListLeftPushAsync(_settings.RealtimeQueueKey, payload, flags: CommandFlags.FireAndForget);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enqueue realtime notification {Kind} to Redis.", message.Kind);
        }
    }
}

/// <summary>Subscribes to Redis outbox wakeup pings so decoupled StockFlow.Worker instances flush outbox rows immediately.</summary>
public sealed class RedisOutboxSignalListener : BackgroundService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly OutboxSignal _signal;
    private readonly RedisSettings _settings;
    private readonly ILogger<RedisOutboxSignalListener> _logger;

    public RedisOutboxSignalListener(
        IConnectionMultiplexer redis,
        OutboxSignal signal,
        IOptions<RedisSettings> settings,
        ILogger<RedisOutboxSignalListener> logger)
    {
        _redis = redis;
        _signal = signal;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.ConnectionString))
            return;

        try
        {
            var subscriber = _redis.GetSubscriber();
            var channel = RedisChannel.Literal(_settings.OutboxNotifyChannel);
            await subscriber.SubscribeAsync(channel, (_, _) => _signal.Notify());

            if (_logger.IsEnabled(LogLevel.Information))
                _logger.LogInformation("Subscribed to Redis outbox wakeup channel {Channel}.", _settings.OutboxNotifyChannel);

            await Task.Delay(Timeout.Infinite, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            // Graceful shutdown
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Redis outbox wakeup listener stopped; OutboxPublisherWorker will continue via polling.");
        }
    }
}

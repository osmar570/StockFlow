using System.Text.Json;
using Microsoft.Extensions.Options;
using StackExchange.Redis;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Api.Hubs;

/// <summary>
/// Drains realtime notifications enqueued by decoupled StockFlow.Worker instances in Redis
/// and dispatches them into SignalR (which fans out across all API replicas via the Redis backplane).
/// Atomic RPOP ensures only one API replica processes each notification.
/// </summary>
public sealed class RedisRealtimeRelayService : BackgroundService
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IRealtimeNotifier _notifier;
    private readonly RedisSettings _settings;
    private readonly ILogger<RedisRealtimeRelayService> _logger;

    public RedisRealtimeRelayService(
        IConnectionMultiplexer redis,
        IRealtimeNotifier notifier,
        IOptions<RedisSettings> settings,
        ILogger<RedisRealtimeRelayService> logger)
    {
        _redis = redis;
        _notifier = notifier;
        _settings = settings.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.ConnectionString))
            return;

        if (_logger.IsEnabled(LogLevel.Information))
            _logger.LogInformation("Redis SignalR relay active on queue {QueueKey}.", _settings.RealtimeQueueKey);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var db = _redis.GetDatabase();
                var value = await db.ListRightPopAsync(_settings.RealtimeQueueKey);
                if (value.IsNullOrEmpty)
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(150), stoppingToken);
                    continue;
                }

                await DispatchMessageAsync(value.ToString(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Redis SignalR relay cycle failed; retrying shortly.");
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
        }
    }

    private async Task DispatchMessageAsync(string rawJson, CancellationToken ct)
    {
        var msg = JsonSerializer.Deserialize<RealtimeBroadcastMessage>(rawJson);
        if (msg is null)
            return;

        switch (msg.Kind)
        {
            case RealtimeBroadcastKinds.EventReceived when !string.IsNullOrEmpty(msg.PayloadJson):
                var evt = JsonSerializer.Deserialize<EventLogDto>(msg.PayloadJson);
                if (evt is not null)
                    await _notifier.BroadcastEventAsync(evt, ct);
                break;

            case RealtimeBroadcastKinds.AlertUpdated when !string.IsNullOrEmpty(msg.PayloadJson):
                var alert = JsonSerializer.Deserialize<StockAlertDto>(msg.PayloadJson);
                if (alert is not null)
                    await _notifier.BroadcastAlertAsync(alert, ct);
                break;

            case RealtimeBroadcastKinds.DashboardUpdated:
                await _notifier.BroadcastDashboardUpdatedAsync(ct);
                break;

            case RealtimeBroadcastKinds.OrderUpdated when msg.UserId is { } uid && !string.IsNullOrEmpty(msg.PayloadJson):
                var orderNote = JsonSerializer.Deserialize<UserOrderNotificationDto>(msg.PayloadJson);
                if (orderNote is not null)
                    await _notifier.NotifyUserOrderUpdatedAsync(uid, orderNote, ct);
                break;
        }
    }
}

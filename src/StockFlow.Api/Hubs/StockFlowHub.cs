using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StockFlow.Application;
using StockFlow.Application.Events;

namespace StockFlow.Api.Hubs;

/// <summary>Authenticated SignalR hub pushing real-time RabbitMQ event updates to connected frontends.</summary>
[Authorize]
public class StockFlowHub : Hub
{
}

/// <summary>Broadcasts processed RabbitMQ domain events, stock alerts and dashboard updates over SignalR WebSockets.</summary>
public sealed class SignalRRealtimeNotifier : IRealtimeNotifier
{
    private readonly IHubContext<StockFlowHub> _hub;

    public SignalRRealtimeNotifier(IHubContext<StockFlowHub> hub) => _hub = hub;

    public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("EventReceived", eventLog, ct);

    public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("AlertUpdated", alert, ct);

    public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default) =>
        _hub.Clients.All.SendAsync("DashboardUpdated", DateTime.UtcNow, ct);
}

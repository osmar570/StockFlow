using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using StockFlow.Application;
using StockFlow.Application.Events;

namespace StockFlow.Api.Hubs;

/// <summary>Canonical SignalR group names enforcing role/user broadcast segmentation.</summary>
public static class StockFlowHubGroups
{
    public const string Admins = "Admins";

    public static string UserGroup(Guid userId) => $"User:{userId}";
}

/// <summary>Authenticated SignalR hub segmenting connected clients into Admins and User:{userId} groups.</summary>
[Authorize]
public class StockFlowHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var sub = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? Context.User?.FindFirstValue("sub");

        if (Guid.TryParse(sub, out var userId))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, StockFlowHubGroups.UserGroup(userId));
        }

        if (Context.User?.IsInRole("Admin") == true)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, StockFlowHubGroups.Admins);
        }

        await base.OnConnectedAsync();
    }
}

/// <summary>Broadcasts processed RabbitMQ domain events, stock alerts, dashboard updates and user order updates to scoped SignalR groups.</summary>
public sealed class SignalRRealtimeNotifier : IRealtimeNotifier
{
    private readonly IHubContext<StockFlowHub> _hub;

    public SignalRRealtimeNotifier(IHubContext<StockFlowHub> hub) => _hub = hub;

    public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default) =>
        _hub.Clients.Group(StockFlowHubGroups.Admins).SendAsync("EventReceived", eventLog, ct);

    public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default) =>
        _hub.Clients.Group(StockFlowHubGroups.Admins).SendAsync("AlertUpdated", alert, ct);

    public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default) =>
        _hub.Clients.Group(StockFlowHubGroups.Admins).SendAsync("DashboardUpdated", DateTime.UtcNow, ct);

    public Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default) =>
        _hub.Clients.Group(StockFlowHubGroups.UserGroup(userId)).SendAsync("OrderUpdated", notification, ct);
}

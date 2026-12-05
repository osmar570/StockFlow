using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using StockFlow.Application;

namespace StockFlow.Infrastructure.Messaging;

/// <summary>Periodically releases stock reservations whose checkout payment window has expired.</summary>
public sealed class ReservationExpirationWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ReservationExpirationWorker> _logger;

    public ReservationExpirationWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<ReservationExpirationWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var checkout = scope.ServiceProvider.GetRequiredService<CheckoutService>();
                var expiredCount = await checkout.ExpireOverdueReservationsAsync(DateTime.UtcNow, stoppingToken);
                if (expiredCount > 0 && _logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("Released stock reservations for {Count} expired checkout order(s).", expiredCount);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Reservation expiration sweep failed; will retry.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}

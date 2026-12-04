using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockFlow.Application;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Tests;

public class HealthDiagnosticsTests : IDisposable
{
    private readonly AppDbContext _db;

    public HealthDiagnosticsTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);
    }

    public void Dispose() => _db.Dispose();

    [Theory]
    [InlineData(false, 0, "Disconnected")]
    [InlineData(true, 10.0, "Healthy")]
    [InlineData(true, 74.9, "Healthy")]
    [InlineData(true, 75.0, "Warning")]
    [InlineData(true, 89.9, "Warning")]
    [InlineData(true, 90.0, "Critical")]
    public void EvaluateDatabaseStatus_ClassifiesConnectionThresholds(bool connected, double usagePct, string expected)
    {
        Assert.Equal(expected, HealthDiagnosticsService.EvaluateDatabaseStatus(connected, usagePct));
    }

    [Fact]
    public void EvaluateQueueHealth_ClassifiesEmptyNormalHighFullAndDeadLetter()
    {
        var empty = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.audit.queue", "Audit", false, 0, 1, 100);
        Assert.False(empty.IsFull);
        Assert.Equal("Empty (OK)", empty.Status);
        Assert.Equal(0.0, empty.FillPercent);

        var normal = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.audit.queue", "Audit", false, 20, 1, 100);
        Assert.False(normal.IsFull);
        Assert.Equal("Normal", normal.Status);
        Assert.Equal(20.0, normal.FillPercent);

        var high = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.audit.queue", "Audit", false, 60, 1, 100);
        Assert.False(high.IsFull);
        Assert.Equal("High", high.Status);

        var full = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.audit.queue", "Audit", false, 100, 1, 100);
        Assert.True(full.IsFull);
        Assert.Equal("Full", full.Status);
        Assert.Equal(100.0, full.FillPercent);

        var dlqEmpty = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.dlq", "DLQ", true, 0, 0, 100);
        Assert.False(dlqEmpty.IsFull);
        Assert.Equal("Empty (OK)", dlqEmpty.Status);

        var dlqWithErrors = HealthDiagnosticsService.EvaluateQueueHealth("stockflow.dlq", "DLQ", true, 3, 0, 100);
        Assert.True(dlqWithErrors.IsFull);
        Assert.Equal("Has Failed Messages", dlqWithErrors.Status);
    }

    [Fact]
    public void EvaluateOverallStatus_ReflectsUnhealthyDegradedAndHealthy()
    {
        var healthyDb = new DatabaseHealthDto(true, "Healthy", "PostgreSQL", "16", 2, 5, 1, 4, 100, 5.0, 0, 1, "Initial");
        var warningDb = healthyDb with { Status = "Warning", ActiveConnections = 80, ConnectionUsagePercent = 80.0 };
        var downDb = healthyDb with { Connected = false, Status = "Disconnected" };

        var healthyMsg = new MessagingHealthDto(true, true, "Healthy", "rabbitmq:5672", "stockflow.events", "stockflow.dlq", 2, 0, 0, false, []);
        var fullMsg = healthyMsg with { Status = "Critical", HasFullQueue = true };
        var downMsg = healthyMsg with { Connected = false, Status = "Disconnected" };

        Assert.Equal("Healthy", HealthDiagnosticsService.EvaluateOverallStatus(healthyDb, healthyMsg));
        Assert.Equal("Degraded", HealthDiagnosticsService.EvaluateOverallStatus(warningDb, healthyMsg));
        Assert.Equal("Degraded", HealthDiagnosticsService.EvaluateOverallStatus(healthyDb, fullMsg));
        Assert.Equal("Unhealthy", HealthDiagnosticsService.EvaluateOverallStatus(downDb, healthyMsg));
        Assert.Equal("Unhealthy", HealthDiagnosticsService.EvaluateOverallStatus(healthyDb, downMsg));
    }

    [Fact]
    public async Task GetDetailedHealthAsync_WithInMemoryDbAndDisabledBroker_ReportsPendingOutboxAndRuntime()
    {
        await _db.OutboxMessages.AddAsync(new OutboxMessage
        {
            EventId = Guid.NewGuid(),
            EventType = "ProductCreatedEvent",
            RoutingKey = "product.created",
            Payload = "{}",
            OccurredAt = DateTime.UtcNow
        });
        await _db.SaveChangesAsync();

        var provider = new RabbitMqConnectionProvider(
            Options.Create(new RabbitMqSettings { Enabled = false }),
            NullLogger<RabbitMqConnectionProvider>.Instance);
        var service = new HealthDiagnosticsService(_db, provider);

        var result = await service.GetDetailedHealthAsync("Development");

        Assert.Equal("Healthy", result.OverallStatus);
        Assert.Equal("Development", result.Api.Environment);
        Assert.True(result.Database.Connected);
        Assert.Equal(1, result.Database.PendingOutboxMessages);
        Assert.False(result.Messaging.Enabled);
        Assert.Equal("Disabled (In-Process)", result.Messaging.Status);
    }
}

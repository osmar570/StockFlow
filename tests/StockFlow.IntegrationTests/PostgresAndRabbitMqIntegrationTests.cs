using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using RabbitMQ.Client;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Entities;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.IntegrationTests;

[Collection(IntegrationCollection.Name)]
public class PostgresAndRabbitMqIntegrationTests
{
    private readonly IntegrationTestFixture _fixture;

    public PostgresAndRabbitMqIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task EfCoreMigrations_ApplyAllVersions_AndEnforceUniqueFkAndSequenceConstraints()
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        // 1. Verify all 5 versioned migrations applied on PostgreSQL 16
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Contains(applied, m => m.Contains("InitialCreate", StringComparison.Ordinal));
        Assert.Contains(applied, m => m.Contains("AddEcommerceCheckoutImagesAndSettings", StringComparison.Ordinal));
        Assert.Contains(applied, m => m.Contains("AddConcurrencySequenceAndIdempotency", StringComparison.Ordinal));
        Assert.Contains(applied, m => m.Contains("AddRefreshTokenFamily", StringComparison.Ordinal));
        Assert.Contains(applied, m => m.Contains("AddOutboxTracingColumns", StringComparison.Ordinal));

        // 2. Verify PostgreSQL UNIQUE constraint on Products.Sku (SQLSTATE 23505)
        var duplicateSku = $"UNIQ-{Guid.NewGuid():N}"[..16];
        var p1 = Product.Create("Unique Item 1", duplicateSku, "Accessories", 25m, 10, 2);
        var p2 = Product.Create("Unique Item 2", duplicateSku, "Accessories", 30m, 5, 1);

        await db.Products.AddAsync(p1);
        await db.SaveChangesAsync();

        await db.Products.AddAsync(p2);
        var uniqueEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var pgUnique = Assert.IsType<PostgresException>(uniqueEx.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pgUnique.SqlState);
        db.ChangeTracker.Clear();

        // 3. Verify PostgreSQL FK DeleteBehavior.Restrict prevents deleting Category referenced by a Product (SQLSTATE 23503)
        var category = new Category { Name = $"LockedCat-{Guid.NewGuid():N}"[..24], Description = "FK test" };
        await db.Categories.AddAsync(category);
        await db.SaveChangesAsync();

        var linkedProduct = Product.Create("FK Product", $"FK-{Guid.NewGuid():N}"[..16], category.Name, 40m, 8, 2, category.Id);
        await db.Products.AddAsync(linkedProduct);
        await db.SaveChangesAsync();

        // Clear tracker so EF Core issues raw DELETE against PostgreSQL instead of client-side optional FK nulling
        db.ChangeTracker.Clear();
        db.Categories.Remove(new Category { Id = category.Id, Name = category.Name });
        var fkEx = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var pgFk = Assert.IsType<PostgresException>(fkEx.InnerException);
        Assert.Equal(PostgresErrorCodes.ForeignKeyViolation, pgFk.SqlState);
        db.ChangeTracker.Clear();

        // 4. Verify PostgreSQL order_number_seq generates strictly monotonically increasing numbers
        var orderRepo = scope.ServiceProvider.GetRequiredService<IOrderRepository>();
        var n1 = await orderRepo.NextOrderNumberAsync();
        var n2 = await orderRepo.NextOrderNumberAsync();
        var n3 = await orderRepo.NextOrderNumberAsync();
        Assert.True(n2 == n1 + 1 && n3 == n2 + 1, $"Expected sequential order numbers, got {n1}, {n2}, {n3}");
    }

    [Fact]
    public async Task HealthDiagnostics_QueriesRealPgStatActivityAndRabbitMqQueues()
    {
        using var scope = _fixture.Factory.Services.CreateScope();
        var diagnostics = scope.ServiceProvider.GetRequiredService<IHealthDiagnosticsService>();

        var report = await diagnostics.GetDetailedHealthAsync("Development");

        Assert.True(report.Database.Connected);
        Assert.Equal("PostgreSQL", report.Database.Provider);
        Assert.True(report.Database.MaxConnections > 0);
        Assert.True(report.Database.ActiveConnections >= 1);
        Assert.True(report.Database.AppliedMigrationsCount >= 5);
        Assert.Contains("AddOutboxTracingColumns", report.Database.LatestMigration ?? string.Empty, StringComparison.Ordinal);

        Assert.True(report.Messaging.Connected);
        Assert.Contains(report.Messaging.Queues, q => q.Name == RabbitMqQueues.Audit && q.ConsumerCount >= 1);
        Assert.Contains(report.Messaging.Queues, q => q.Name == RabbitMqQueues.Alerts && q.ConsumerCount >= 1);
        Assert.Contains(report.Messaging.Queues, q => q.Name == RabbitMqQueues.Orders && q.ConsumerCount >= 1);
        Assert.Contains(report.Messaging.Queues, q => q.Name == RabbitMqQueues.Dashboard && q.ConsumerCount >= 1);
        Assert.Contains(report.Messaging.Queues, q => q.Name == "stockflow.dlq" && q.IsDeadLetter);
    }

    [Fact]
    public async Task RabbitMq_RealAmqpPublishConsume_AndDlqRouting_WorkEndToEnd()
    {
        var eventBus = _fixture.Factory.Services.GetRequiredService<IEventBus>();
        var provider = _fixture.Factory.Services.GetRequiredService<RabbitMqConnectionProvider>();

        // 1. Publish a real domain event via pooled RabbitMqEventBus -> consumed asynchronously into PostgreSQL EventLogs
        var evt = new ProductCreatedEvent(Guid.NewGuid(), "AMQP Probe", "AMQP-1", "Accessories", 49.90m, 10, 2);
        var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt), evt.OccurredAt);
        await eventBus.PublishAsync(envelope);

        var consumed = false;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !consumed)
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            consumed = await db.EventLogs.AnyAsync(l => l.EventId == evt.EventId && l.QueueName == RabbitMqQueues.Audit);
            if (!consumed)
                await Task.Delay(150);
        }

        Assert.True(consumed, "Published AMQP message was not consumed into PostgreSQL EventLogs within timeout.");

        // 2. Verify real AMQP dead-letter routing (BasicNack requeue:false -> stockflow.dlx -> stockflow.dlq)
        var connection = provider.GetConnection();
        using var channel = connection.CreateModel();

        var probeQueue = $"stockflow.dlq.probe.{Guid.NewGuid():N}";
        channel.QueueDeclare(
            queue: probeQueue,
            durable: false,
            exclusive: false,
            autoDelete: true,
            arguments: new Dictionary<string, object>
            {
                ["x-dead-letter-exchange"] = provider.Settings.DeadLetterExchange
            });

        var dlqMarker = $"dlq-probe-{Guid.NewGuid():N}";
        channel.BasicPublish(string.Empty, probeQueue, null, Encoding.UTF8.GetBytes(dlqMarker));

        BasicGetResult? delivered = null;
        for (var i = 0; i < 20 && delivered is null; i++)
        {
            delivered = channel.BasicGet(probeQueue, autoAck: false);
            if (delivered is null) await Task.Delay(50);
        }
        Assert.NotNull(delivered);

        // Reject without requeue -> RabbitMQ routes through stockflow.dlx into stockflow.dlq
        channel.BasicNack(delivered!.DeliveryTag, multiple: false, requeue: false);

        var foundInDlq = false;
        for (var i = 0; i < 30 && !foundInDlq; i++)
        {
            var dlqMsg = channel.BasicGet(provider.Settings.DeadLetterQueue, autoAck: true);
            if (dlqMsg is not null)
            {
                var text = Encoding.UTF8.GetString(dlqMsg.Body.ToArray());
                if (text == dlqMarker)
                    foundInDlq = true;
            }
            else
            {
                await Task.Delay(100);
            }
        }

        Assert.True(foundInDlq, "Rejected AMQP message was not routed to stockflow.dlq.");
    }
}

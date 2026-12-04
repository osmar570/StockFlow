using System.Data;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.EntityFrameworkCore;
using StockFlow.Application;
using StockFlow.Infrastructure.Messaging;

namespace StockFlow.Infrastructure;

/// <summary>Collects real-time health diagnostics for API runtime, PostgreSQL connections, and RabbitMQ queues.</summary>
public sealed class HealthDiagnosticsService : IHealthDiagnosticsService
{
    private static readonly DateTime ProcessStartedAtUtc = DateTime.UtcNow;

    private readonly AppDbContext _db;
    private readonly RabbitMqConnectionProvider _rabbitMq;

    public HealthDiagnosticsService(AppDbContext db, RabbitMqConnectionProvider rabbitMq)
    {
        _db = db;
        _rabbitMq = rabbitMq;
    }

    public async Task<DetailedHealthDto> GetDetailedHealthAsync(string environmentName, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var apiHealth = new ApiRuntimeHealthDto(
            Status: "Healthy",
            Environment: environmentName,
            Framework: RuntimeInformation.FrameworkDescription,
            StartedAtUtc: ProcessStartedAtUtc,
            UptimeSeconds: Math.Max(0, (long)(now - ProcessStartedAtUtc).TotalSeconds));

        var dbHealth = await CheckDatabaseAsync(ct);
        var messagingHealth = CheckMessaging();
        var overall = EvaluateOverallStatus(dbHealth, messagingHealth);

        return new DetailedHealthDto(
            OverallStatus: overall,
            CheckedAtUtc: now,
            Api: apiHealth,
            Database: dbHealth,
            Messaging: messagingHealth);
    }

    private async Task<DatabaseHealthDto> CheckDatabaseAsync(CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var isRelational = _db.Database.IsRelational();
            if (!isRelational)
            {
                var pending = await _db.OutboxMessages.CountAsync(m => m.ProcessedAt == null, ct);
                sw.Stop();
                return new DatabaseHealthDto(
                    Connected: true,
                    Status: "Healthy",
                    Provider: "EF Core InMemory",
                    ServerVersion: "InMemory",
                    LatencyMs: sw.ElapsedMilliseconds,
                    ActiveConnections: 1,
                    RunningConnections: 1,
                    IdleConnections: 0,
                    MaxConnections: 100,
                    ConnectionUsagePercent: 1.0,
                    PendingOutboxMessages: pending,
                    AppliedMigrationsCount: 0,
                    LatestMigration: null);
            }

            var conn = _db.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose)
                await conn.OpenAsync(ct);

            string serverVersion;
            int maxConnections;
            int activeConnections;
            int runningConnections;
            int idleConnections;

            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    SELECT
                        current_setting('server_version'),
                        current_setting('max_connections')::int,
                        (SELECT COUNT(*)::int FROM pg_stat_activity WHERE backend_type = 'client backend'),
                        (SELECT COUNT(*)::int FROM pg_stat_activity WHERE backend_type = 'client backend' AND state = 'active'),
                        (SELECT COUNT(*)::int FROM pg_stat_activity WHERE backend_type = 'client backend' AND state = 'idle');
                    """;

                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (await reader.ReadAsync(ct))
                {
                    serverVersion = reader.IsDBNull(0) ? "PostgreSQL" : $"PostgreSQL {reader.GetString(0)}";
                    maxConnections = reader.IsDBNull(1) ? 100 : reader.GetInt32(1);
                    activeConnections = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);
                    runningConnections = reader.IsDBNull(3) ? 0 : reader.GetInt32(3);
                    idleConnections = reader.IsDBNull(4) ? 0 : reader.GetInt32(4);
                }
                else
                {
                    serverVersion = "PostgreSQL";
                    maxConnections = 100;
                    activeConnections = 1;
                    runningConnections = 1;
                    idleConnections = 0;
                }
            }
            finally
            {
                if (shouldClose && conn.State == ConnectionState.Open)
                    await conn.CloseAsync();
            }

            var pendingOutbox = await _db.OutboxMessages.CountAsync(m => m.ProcessedAt == null, ct);
            var appliedMigrations = (await _db.Database.GetAppliedMigrationsAsync(ct)).ToList();
            sw.Stop();

            var usagePct = maxConnections > 0
                ? Math.Round(activeConnections * 100.0 / maxConnections, 1)
                : 0.0;
            var status = EvaluateDatabaseStatus(true, usagePct);

            return new DatabaseHealthDto(
                Connected: true,
                Status: status,
                Provider: "PostgreSQL",
                ServerVersion: serverVersion,
                LatencyMs: sw.ElapsedMilliseconds,
                ActiveConnections: activeConnections,
                RunningConnections: runningConnections,
                IdleConnections: idleConnections,
                MaxConnections: maxConnections,
                ConnectionUsagePercent: usagePct,
                PendingOutboxMessages: pendingOutbox,
                AppliedMigrationsCount: appliedMigrations.Count,
                LatestMigration: appliedMigrations.LastOrDefault());
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new DatabaseHealthDto(
                Connected: false,
                Status: "Disconnected",
                Provider: "PostgreSQL",
                ServerVersion: "Unavailable",
                LatencyMs: sw.ElapsedMilliseconds,
                ActiveConnections: 0,
                RunningConnections: 0,
                IdleConnections: 0,
                MaxConnections: 0,
                ConnectionUsagePercent: 0,
                PendingOutboxMessages: 0,
                AppliedMigrationsCount: 0,
                LatestMigration: null,
                Error: ex.Message);
        }
    }

    private MessagingHealthDto CheckMessaging()
    {
        var settings = _rabbitMq.Settings;
        var hostLabel = $"{settings.Host}:{settings.Port}";
        var threshold = Math.Max(1, settings.QueueFullThreshold);

        if (!settings.Enabled)
        {
            return new MessagingHealthDto(
                Enabled: false,
                Connected: true,
                Status: "Disabled (In-Process)",
                Host: hostLabel,
                Exchange: settings.Exchange,
                DeadLetterQueue: settings.DeadLetterQueue,
                LatencyMs: 0,
                TotalQueuedMessages: 0,
                DeadLetterMessages: 0,
                HasFullQueue: false,
                Queues: new List<QueueHealthDto>());
        }

        var sw = Stopwatch.StartNew();
        try
        {
            var rawQueues = _rabbitMq.InspectQueues();
            sw.Stop();

            var queues = rawQueues
                .Select(q => EvaluateQueueHealth(q.QueueName, q.Purpose, q.IsDeadLetter, q.MessageCount, q.ConsumerCount, threshold))
                .ToList();

            var totalMessages = (uint)queues.Where(q => !q.IsDeadLetter).Sum(q => (long)q.MessageCount);
            var dlqMessages = (uint)queues.Where(q => q.IsDeadLetter).Sum(q => (long)q.MessageCount);
            var hasFullQueue = queues.Any(q => q.IsFull);
            var hasHighOrNoConsumer = queues.Any(q => (!q.IsDeadLetter && q.ConsumerCount == 0) || q.Status == "High");

            var status = hasFullQueue
                ? "Critical"
                : hasHighOrNoConsumer
                    ? "Warning"
                    : "Healthy";

            return new MessagingHealthDto(
                Enabled: true,
                Connected: true,
                Status: status,
                Host: hostLabel,
                Exchange: settings.Exchange,
                DeadLetterQueue: settings.DeadLetterQueue,
                LatencyMs: sw.ElapsedMilliseconds,
                TotalQueuedMessages: totalMessages,
                DeadLetterMessages: dlqMessages,
                HasFullQueue: hasFullQueue,
                Queues: queues);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new MessagingHealthDto(
                Enabled: true,
                Connected: false,
                Status: "Disconnected",
                Host: hostLabel,
                Exchange: settings.Exchange,
                DeadLetterQueue: settings.DeadLetterQueue,
                LatencyMs: sw.ElapsedMilliseconds,
                TotalQueuedMessages: 0,
                DeadLetterMessages: 0,
                HasFullQueue: false,
                Queues: new List<QueueHealthDto>(),
                Error: ex.Message);
        }
    }

    public static string EvaluateDatabaseStatus(bool connected, double usagePercent)
    {
        if (!connected) return "Disconnected";
        if (usagePercent >= 90.0) return "Critical";
        if (usagePercent >= 75.0) return "Warning";
        return "Healthy";
    }

    public static QueueHealthDto EvaluateQueueHealth(
        string name,
        string purpose,
        bool isDeadLetter,
        uint messageCount,
        uint consumerCount,
        int fullThreshold)
    {
        var safeThreshold = Math.Max(1, fullThreshold);
        var fillPercent = Math.Min(100.0, Math.Round(messageCount * 100.0 / safeThreshold, 1));

        bool isFull;
        string status;

        if (isDeadLetter)
        {
            isFull = messageCount > 0;
            status = messageCount == 0 ? "Empty (OK)" : "Has Failed Messages";
        }
        else if (messageCount >= safeThreshold)
        {
            isFull = true;
            status = "Full";
        }
        else if (messageCount >= safeThreshold / 2.0)
        {
            isFull = false;
            status = "High";
        }
        else if (messageCount > 0)
        {
            isFull = false;
            status = "Normal";
        }
        else
        {
            isFull = false;
            status = "Empty (OK)";
        }

        return new QueueHealthDto(
            Name: name,
            Purpose: purpose,
            IsDeadLetter: isDeadLetter,
            MessageCount: messageCount,
            ConsumerCount: consumerCount,
            FullThreshold: safeThreshold,
            FillPercent: fillPercent,
            IsFull: isFull,
            Status: status);
    }

    public static string EvaluateOverallStatus(DatabaseHealthDto db, MessagingHealthDto messaging)
    {
        if (!db.Connected || (messaging.Enabled && !messaging.Connected))
            return "Unhealthy";

        if (db.Status is "Warning" or "Critical" || messaging.Status is "Warning" or "Critical" || messaging.HasFullQueue)
            return "Degraded";

        return "Healthy";
    }
}

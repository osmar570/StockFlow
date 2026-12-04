namespace StockFlow.Application;

public record DatabaseHealthDto(
    bool Connected,
    string Status,
    string Provider,
    string ServerVersion,
    long LatencyMs,
    int ActiveConnections,
    int RunningConnections,
    int IdleConnections,
    int MaxConnections,
    double ConnectionUsagePercent,
    int PendingOutboxMessages,
    int AppliedMigrationsCount,
    string? LatestMigration,
    string? Error = null);

public record QueueHealthDto(
    string Name,
    string Purpose,
    bool IsDeadLetter,
    uint MessageCount,
    uint ConsumerCount,
    int FullThreshold,
    double FillPercent,
    bool IsFull,
    string Status);

public record MessagingHealthDto(
    bool Enabled,
    bool Connected,
    string Status,
    string Host,
    string Exchange,
    string DeadLetterQueue,
    long LatencyMs,
    uint TotalQueuedMessages,
    uint DeadLetterMessages,
    bool HasFullQueue,
    List<QueueHealthDto> Queues,
    string? Error = null);

public record ApiRuntimeHealthDto(
    string Status,
    string Environment,
    string Framework,
    DateTime StartedAtUtc,
    long UptimeSeconds);

public record DetailedHealthDto(
    string OverallStatus,
    DateTime CheckedAtUtc,
    ApiRuntimeHealthDto Api,
    DatabaseHealthDto Database,
    MessagingHealthDto Messaging);

public interface IHealthDiagnosticsService
{
    Task<DetailedHealthDto> GetDetailedHealthAsync(string environmentName, CancellationToken ct = default);
}

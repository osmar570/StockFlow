using System.Diagnostics;

namespace StockFlow.Application;

/// <summary>Shared distributed tracing ActivitySource and HTTP/AMQP correlation header names.</summary>
public static class StockFlowTelemetry
{
    public const string ActivitySourceName = "StockFlow";
    public const string CorrelationIdHeader = "X-Correlation-Id";
    public const string TraceIdHeader = "X-Trace-Id";
    public const string TraceParentHeader = "traceparent";

    public static readonly ActivitySource Source = new(ActivitySourceName, "1.0.0");
}

/// <summary>Async-flow CorrelationId ambient context propagated from HTTP -> Outbox -> RabbitMQ -> Consumers.</summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> CurrentId = new();

    public static string? Current => CurrentId.Value;

    public static IDisposable BeginScope(string? correlationId)
    {
        var previous = CurrentId.Value;
        if (!string.IsNullOrWhiteSpace(correlationId))
            CurrentId.Value = correlationId.Trim();
        return new Scope(previous);
    }

    private sealed class Scope : IDisposable
    {
        private readonly string? _previous;
        public Scope(string? previous) => _previous = previous;
        public void Dispose() => CurrentId.Value = _previous;
    }
}

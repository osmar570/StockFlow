using System.Diagnostics;
using Serilog.Context;
using StockFlow.Application;

namespace StockFlow.Api.Observability;

/// <summary>
/// Reads or generates an X-Correlation-Id for every HTTP request, propagates it to CorrelationContext,
/// enriches OpenTelemetry Activity tags and Serilog LogContext, and echoes X-Correlation-Id + X-Trace-Id on responses.
/// </summary>
public sealed class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[StockFlowTelemetry.CorrelationIdHeader].FirstOrDefault();
        var correlationId = string.IsNullOrWhiteSpace(incoming)
            ? Guid.NewGuid().ToString("N")
            : incoming.Trim();

        if (correlationId.Length > 100)
            correlationId = correlationId[..100];

        context.TraceIdentifier = correlationId;

        var activity = Activity.Current;
        activity?.SetTag("stockflow.correlation_id", correlationId);
        var traceId = activity?.TraceId.ToString();

        context.Response.OnStarting(() =>
        {
            context.Response.Headers[StockFlowTelemetry.CorrelationIdHeader] = correlationId;
            if (!string.IsNullOrWhiteSpace(traceId))
                context.Response.Headers[StockFlowTelemetry.TraceIdHeader] = traceId;
            return Task.CompletedTask;
        });

        using (CorrelationContext.BeginScope(correlationId))
        using (LogContext.PushProperty("CorrelationId", correlationId))
        using (LogContext.PushProperty("TraceId", traceId ?? string.Empty))
        {
            await _next(context);
        }
    }
}

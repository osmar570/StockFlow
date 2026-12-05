using System.Diagnostics;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application;
using StockFlow.Domain.Entities;

namespace StockFlow.Api.Observability;

/// <summary>
/// Centralized RFC 7807 ProblemDetails exception handler replacing repetitive controller try/catch blocks.
/// </summary>
public sealed class GlobalExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlobalExceptionHandler> _logger;
    private readonly IHostEnvironment _env;

    public GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger, IHostEnvironment env)
    {
        _logger = logger;
        _env = env;
    }

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var traceId = Activity.Current?.TraceId.ToString() ?? httpContext.TraceIdentifier;
        var correlationId = CorrelationContext.Current ?? httpContext.TraceIdentifier;

        if (exception is ValidationException validationEx)
        {
            var errors = validationEx.Errors
                .GroupBy(e => e.PropertyName)
                .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());

            var firstMessage = validationEx.Errors.FirstOrDefault()?.ErrorMessage ?? "Validation failed.";

            var validationProblem = new ValidationProblemDetails(errors)
            {
                Type = "https://httpstatuses.com/400",
                Title = "One or more validation errors occurred.",
                Status = StatusCodes.Status400BadRequest,
                Detail = firstMessage,
                Instance = httpContext.Request.Path
            };
            validationProblem.Extensions["message"] = firstMessage;
            validationProblem.Extensions["traceId"] = traceId;
            validationProblem.Extensions["correlationId"] = correlationId;

            httpContext.Response.StatusCode = StatusCodes.Status400BadRequest;
            await httpContext.Response.WriteAsJsonAsync(
                validationProblem,
                options: null,
                contentType: "application/problem+json; charset=utf-8",
                cancellationToken: cancellationToken);
            return true;
        }

        var (status, title, detail) = exception switch
        {
            ArgumentException argEx => (StatusCodes.Status400BadRequest, "Bad Request", argEx.Message),
            UnauthorizedAccessException unauthEx when httpContext.User.Identity?.IsAuthenticated == true =>
                (StatusCodes.Status403Forbidden, "Forbidden", unauthEx.Message),
            UnauthorizedAccessException unauthEx =>
                (StatusCodes.Status401Unauthorized, "Unauthorized", unauthEx.Message),
            KeyNotFoundException notFoundEx => (StatusCodes.Status404NotFound, "Not Found", notFoundEx.Message),
            ConcurrencyConflictException conflictEx => (StatusCodes.Status409Conflict, "Concurrency Conflict", conflictEx.Message),
            InvalidOperationException invalidOpEx => (StatusCodes.Status409Conflict, "Conflict", invalidOpEx.Message),
            _ => (
                StatusCodes.Status500InternalServerError,
                "Internal Server Error",
                _env.IsDevelopment() ? exception.Message : "An unexpected error occurred. Contact support with the correlationId.")
        };

        if (status >= StatusCodes.Status500InternalServerError)
        {
            _logger.LogError(exception, "Unhandled exception while processing {Method} {Path} (CorrelationId: {CorrelationId})",
                httpContext.Request.Method, httpContext.Request.Path, correlationId);
        }
        else if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation("Request {Method} {Path} rejected with HTTP {Status}: {Detail}",
                httpContext.Request.Method, httpContext.Request.Path, status, detail);
        }

        var problem = new ProblemDetails
        {
            Type = $"https://httpstatuses.com/{status}",
            Title = title,
            Status = status,
            Detail = detail,
            Instance = httpContext.Request.Path
        };
        problem.Extensions["message"] = detail;
        problem.Extensions["traceId"] = traceId;
        problem.Extensions["correlationId"] = correlationId;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(
            problem,
            options: null,
            contentType: "application/problem+json; charset=utf-8",
            cancellationToken: cancellationToken);
        return true;
    }
}

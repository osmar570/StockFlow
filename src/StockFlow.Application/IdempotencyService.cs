using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StockFlow.Domain.Entities;

namespace StockFlow.Application;

public sealed record IdempotencyExecutionResult<T>(T Data, int StatusCode, bool Replayed);

/// <summary>Executes write operations idempotently when an Idempotency-Key header is supplied.</summary>
public class IdempotencyService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IIdempotencyRepository _repository;
    private readonly IUnitOfWork _uow;

    public IdempotencyService(IIdempotencyRepository repository, IUnitOfWork uow)
    {
        _repository = repository;
        _uow = uow;
    }

    public async Task<IdempotencyExecutionResult<T>> ExecuteAsync<T>(
        string? rawKey,
        Guid userId,
        string endpoint,
        object? requestPayload,
        Func<CancellationToken, Task<(int StatusCode, T Result)>> action,
        CancellationToken ct = default)
    {
        var key = rawKey?.Trim();
        if (string.IsNullOrWhiteSpace(key))
        {
            var (statusCode, directResult) = await action(ct);
            return new IdempotencyExecutionResult<T>(directResult, statusCode, Replayed: false);
        }

        if (key.Length > 120)
            throw new ArgumentException("Idempotency-Key header cannot exceed 120 characters.");

        var requestHash = ComputeRequestHash(requestPayload);

        var existing = await _repository.GetAsync(key, userId, endpoint, ct);
        if (existing is not null && existing.ExpiresAt > DateTime.UtcNow)
        {
            if (!string.Equals(existing.RequestHash, requestHash, StringComparison.Ordinal))
                throw new InvalidOperationException("Idempotency-Key was already used with a different request payload.");

            var replayed = JsonSerializer.Deserialize<T>(existing.ResponseBody, JsonOptions)!;
            return new IdempotencyExecutionResult<T>(replayed, existing.StatusCode, Replayed: true);
        }

        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            // Re-check inside transaction in case another concurrent request won the race
            var insideTx = await _repository.GetAsync(key, userId, endpoint, token);
            if (insideTx is not null && insideTx.ExpiresAt > DateTime.UtcNow)
            {
                if (!string.Equals(insideTx.RequestHash, requestHash, StringComparison.Ordinal))
                    throw new InvalidOperationException("Idempotency-Key was already used with a different request payload.");

                var replayed = JsonSerializer.Deserialize<T>(insideTx.ResponseBody, JsonOptions)!;
                return new IdempotencyExecutionResult<T>(replayed, insideTx.StatusCode, Replayed: true);
            }

            var (statusCode, result) = await action(token);

            await _repository.AddAsync(new IdempotencyRecord
            {
                Key = key,
                UserId = userId,
                Endpoint = endpoint,
                RequestHash = requestHash,
                StatusCode = statusCode,
                ResponseBody = JsonSerializer.Serialize(result, JsonOptions),
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(24)
            }, token);

            await _uow.SaveChangesAsync(token);
            return new IdempotencyExecutionResult<T>(result, statusCode, Replayed: false);
        }, ct);
    }

    public static string ComputeRequestHash(object? payload)
    {
        var json = payload is null ? "{}" : JsonSerializer.Serialize(payload, JsonOptions);
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(json));
        return Convert.ToHexString(bytes);
    }
}

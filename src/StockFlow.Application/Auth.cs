using System.Text;
using StockFlow.Domain.Entities;

namespace StockFlow.Application;

/// <summary>JWT and Refresh Token settings, bound from configuration ("Jwt").</summary>
public class JwtSettings
{
    public string Secret { get; set; } = string.Empty;
    public string Issuer { get; set; } = "StockFlow";
    public string Audience { get; set; } = "StockFlow";
    public int ExpiresMinutes { get; set; } = 60;
    public int RefreshTokenExpirationDays { get; set; } = 7;
}

/// <summary>Fail-fast validation ensuring JWT signing keys meet minimum entropy/length requirements.</summary>
public static class JwtSecretValidator
{
    public const int MinimumSecretByteLength = 32;

    private static readonly string[] ForbiddenProductionMarkers =
    [
        "dev-only",
        "change-me",
        "changeme",
        "example-secret",
        "placeholder"
    ];

    public static string Validate(JwtSettings? settings, bool isDevelopment)
    {
        var secret = settings?.Secret?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(secret))
        {
            throw new InvalidOperationException(
                "Jwt:Secret is required. Configure a signing secret of at least 32 bytes via environment variable Jwt__Secret.");
        }

        if (Encoding.UTF8.GetByteCount(secret) < MinimumSecretByteLength)
        {
            throw new InvalidOperationException(
                $"Jwt:Secret must be at least {MinimumSecretByteLength} UTF-8 bytes long for HS256.");
        }

        if (!isDevelopment && ForbiddenProductionMarkers.Any(m => secret.Contains(m, StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException(
                "Jwt:Secret cannot use a development placeholder outside the Development environment.");
        }

        return secret;
    }
}

/// <summary>Named ASP.NET Core rate-limiting policy constants.</summary>
public static class RateLimitPolicies
{
    public const string Auth = "auth";
}

/// <summary>Configurable API rate limiting parameters bound from configuration ("RateLimiting").</summary>
public class RateLimitingSettings
{
    public bool Enabled { get; set; } = true;
    public int AuthPermitLimit { get; set; } = 10;
    public int AuthWindowSeconds { get; set; } = 60;
    public int ApiPermitLimit { get; set; } = 200;
    public int ApiWindowSeconds { get; set; } = 60;
}

/// <summary>Initial admin credentials seeded on first run only when the Users table is empty.</summary>
public class DemoUserSettings
{
    public string Username { get; set; } = "admin";
    public string Email { get; set; } = "admin@stockflow.local";
    public string Password { get; set; } = "admin123";
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string password, string passwordHash);
}

public interface ITokenService
{
    (string Token, DateTime ExpiresAt) CreateAccessToken(User user);
    string GenerateRefreshToken();
}

public interface IAuthService
{
    Task<AuthResponse?> LoginAsync(LoginRequest request, CancellationToken ct = default);
    Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default);
    Task<AuthResponse?> RefreshAsync(RefreshTokenRequest request, CancellationToken ct = default);
    Task<bool> RevokeAsync(RefreshTokenRequest request, CancellationToken ct = default);
    Task<UserProfileDto?> GetProfileAsync(Guid userId, CancellationToken ct = default);
}

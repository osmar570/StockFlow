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

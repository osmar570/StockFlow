namespace StockFlow.Application;

/// <summary>JWT settings, bound from configuration ("Jwt").</summary>
public class JwtSettings
{
    public string Secret { get; set; } = string.Empty;
    public string Issuer { get; set; } = "StockFlow";
    public string Audience { get; set; } = "StockFlow";
    public int ExpiresMinutes { get; set; } = 480;
}

/// <summary>Demo credentials, bound from configuration ("DemoUser"). Showcase-only: replace with a real user store in production.</summary>
public class DemoUserSettings
{
    public string Username { get; set; } = "admin";
    public string Password { get; set; } = "admin123";
}

public interface ITokenService
{
    AuthResponse CreateToken(string username);
}

public interface IAuthService
{
    AuthResponse? Authenticate(LoginRequest request);
}

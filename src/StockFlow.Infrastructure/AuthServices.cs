using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using StockFlow.Application;

namespace StockFlow.Infrastructure;

public class JwtTokenService : ITokenService
{
    private readonly JwtSettings _settings;
    public JwtTokenService(IOptions<JwtSettings> options) => _settings = options.Value;

    public AuthResponse CreateToken(string username)
    {
        var expiresAt = DateTime.UtcNow.AddMinutes(_settings.ExpiresMinutes);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, username),
            new Claim(JwtRegisteredClaimNames.UniqueName, username),
            new Claim(ClaimTypes.Role, "Admin")
        };
        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);
        return new AuthResponse(new JwtSecurityTokenHandler().WriteToken(token), expiresAt, username);
    }
}

/// <summary>Showcase-only authentication against a demo user from configuration. Replace with a real user store in production.</summary>
public class AuthService : IAuthService
{
    private readonly DemoUserSettings _demoUser;
    private readonly ITokenService _tokens;

    public AuthService(IOptions<DemoUserSettings> demoUser, ITokenService tokens)
    {
        _demoUser = demoUser.Value;
        _tokens = tokens;
    }

    public AuthResponse? Authenticate(LoginRequest request)
    {
        if (request.Username != _demoUser.Username || request.Password != _demoUser.Password)
            return null;
        return _tokens.CreateToken(request.Username);
    }
}

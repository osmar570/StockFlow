using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using StockFlow.Application;
using StockFlow.Domain.Entities;

namespace StockFlow.Infrastructure;

/// <summary>PBKDF2-SHA256 password hasher with per-user random salt and constant-time verification.</summary>
public class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16;
    private const int KeySize = 32;
    private const int Iterations = 100_000;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var key = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(key)}";
    }

    public bool Verify(string password, string passwordHash)
    {
        var parts = passwordHash.Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations))
            return false;

        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expectedKey = Convert.FromBase64String(parts[2]);
            var actualKey = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expectedKey.Length);
            return CryptographicOperations.FixedTimeEquals(actualKey, expectedKey);
        }
        catch
        {
            return false;
        }
    }
}

public class JwtTokenService : ITokenService
{
    private readonly JwtSettings _settings;
    public JwtTokenService(IOptions<JwtSettings> options) => _settings = options.Value;

    public (string Token, DateTime ExpiresAt) CreateAccessToken(User user)
    {
        var expiresAt = DateTime.UtcNow.AddMinutes(Math.Max(5, _settings.ExpiresMinutes));
        var secret = JwtSecretValidator.Validate(_settings, isDevelopment: true);
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.UniqueName, user.Username),
            new Claim(JwtRegisteredClaimNames.Email, user.Email),
            new Claim(ClaimTypes.Role, user.Role)
        };

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: credentials);

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    public string GenerateRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(64);
        return Convert.ToBase64String(bytes)
            .Replace('+', '-')
            .Replace('/', '_')
            .TrimEnd('=');
    }
}

/// <summary>Database-backed authentication service with PBKDF2 password hashing and refresh token rotation.</summary>
public class AuthService : IAuthService
{
    private readonly IUserRepository _users;
    private readonly IPasswordHasher _hasher;
    private readonly ITokenService _tokens;
    private readonly IUnitOfWork _uow;
    private readonly JwtSettings _jwtSettings;
    private readonly ILogger<AuthService>? _logger;

    public AuthService(
        IUserRepository users,
        IPasswordHasher hasher,
        ITokenService tokens,
        IUnitOfWork uow,
        IOptions<JwtSettings> jwtSettings,
        ILogger<AuthService>? logger = null)
    {
        _users = users;
        _hasher = hasher;
        _tokens = tokens;
        _uow = uow;
        _jwtSettings = jwtSettings.Value;
        _logger = logger;
    }

    public async Task<AuthResponse?> LoginAsync(LoginRequest request, CancellationToken ct = default)
    {
        var identifier = request.Username?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(identifier) || string.IsNullOrEmpty(request.Password))
            return null;

        var user = await _users.GetByUsernameAsync(identifier, ct)
            ?? await _users.GetByEmailAsync(identifier, ct);

        if (user is null || !user.IsActive || !_hasher.Verify(request.Password, user.PasswordHash))
            return null;

        return await IssueTokenPairAsync(user, ct);
    }

    public async Task<AuthResponse> RegisterAsync(RegisterRequest request, CancellationToken ct = default)
    {
        var username = request.Username?.Trim() ?? string.Empty;
        var email = request.Email?.Trim().ToLowerInvariant() ?? string.Empty;
        var password = request.Password ?? string.Empty;

        if (username.Length < 3)
            throw new ArgumentException("Username must be at least 3 characters long.");
        if (string.IsNullOrWhiteSpace(email) || !email.Contains('@'))
            throw new ArgumentException("A valid email address is required.");
        if (password.Length < 6)
            throw new ArgumentException("Password must be at least 6 characters long.");

        if (await _users.GetByUsernameAsync(username, ct) is not null)
            throw new InvalidOperationException($"Username '{username}' is already taken.");
        if (await _users.GetByEmailAsync(email, ct) is not null)
            throw new InvalidOperationException($"Email '{email}' is already registered.");

        var user = new User
        {
            Username = username,
            Email = email,
            PasswordHash = _hasher.Hash(password),
            Role = "Customer",
            IsActive = true
        };
        user.MarkRegistered();

        await _users.AddAsync(user, ct);
        return await IssueTokenPairAsync(user, ct);
    }

    public async Task<AuthResponse?> RefreshAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return null;

        var existing = await _users.GetRefreshTokenAsync(request.RefreshToken.Trim(), ct);
        if (existing is null)
            return null;

        // Reuse detection: presenting an already-revoked refresh token indicates possible token theft.
        // Revoke the entire active token family so neither the attacker nor the compromised session can continue.
        if (existing.IsRevoked)
        {
            var activeFamilyTokens = await _users.ListActiveRefreshTokensByFamilyAsync(existing.FamilyId, ct);
            if (activeFamilyTokens.Count > 0)
            {
                foreach (var activeToken in activeFamilyTokens)
                {
                    activeToken.Revoke(reason: "Refresh token reuse detected");
                    await _users.UpdateRefreshTokenAsync(activeToken, ct);
                }

                await _uow.SaveChangesAsync(ct);

                if (_logger is not null && _logger.IsEnabled(LogLevel.Warning))
                {
                    _logger.LogWarning(
                        "Refresh token reuse detected for user {UserId} (family {FamilyId}). Revoked {Count} active token(s).",
                        existing.UserId,
                        existing.FamilyId,
                        activeFamilyTokens.Count);
                }
            }

            return null;
        }

        if (existing.IsExpired || existing.User is null || !existing.User.IsActive)
            return null;

        var newRefreshValue = _tokens.GenerateRefreshToken();
        existing.Revoke(replacedByToken: newRefreshValue, reason: "Rotated");
        await _users.UpdateRefreshTokenAsync(existing, ct);

        var (accessToken, accessExpiresAt) = _tokens.CreateAccessToken(existing.User);
        var refreshExpiresAt = DateTime.UtcNow.AddDays(Math.Max(1, _jwtSettings.RefreshTokenExpirationDays));

        await _users.AddRefreshTokenAsync(new RefreshToken
        {
            UserId = existing.User.Id,
            FamilyId = existing.FamilyId,
            Token = newRefreshValue,
            ExpiresAt = refreshExpiresAt
        }, ct);

        await _uow.SaveChangesAsync(ct);

        return new AuthResponse(
            accessToken,
            accessExpiresAt,
            existing.User.Username,
            existing.User.Email,
            existing.User.Role,
            newRefreshValue,
            refreshExpiresAt);
    }

    public async Task<bool> RevokeAsync(RefreshTokenRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(request.RefreshToken))
            return false;

        var existing = await _users.GetRefreshTokenAsync(request.RefreshToken.Trim(), ct);
        if (existing is null || existing.IsRevoked)
            return false;

        existing.Revoke(reason: "Revoked by user");
        await _users.UpdateRefreshTokenAsync(existing, ct);
        await _uow.SaveChangesAsync(ct);
        return true;
    }

    public async Task<UserProfileDto?> GetProfileAsync(Guid userId, CancellationToken ct = default)
    {
        var user = await _users.GetByIdAsync(userId, ct);
        return user is null ? null : UserProfileDto.From(user);
    }

    private async Task<AuthResponse> IssueTokenPairAsync(User user, CancellationToken ct)
    {
        var (accessToken, accessExpiresAt) = _tokens.CreateAccessToken(user);
        var refreshValue = _tokens.GenerateRefreshToken();
        var refreshExpiresAt = DateTime.UtcNow.AddDays(Math.Max(1, _jwtSettings.RefreshTokenExpirationDays));

        await _users.AddRefreshTokenAsync(new RefreshToken
        {
            UserId = user.Id,
            FamilyId = Guid.NewGuid(),
            Token = refreshValue,
            ExpiresAt = refreshExpiresAt
        }, ct);

        await _uow.SaveChangesAsync(ct);

        return new AuthResponse(
            accessToken,
            accessExpiresAt,
            user.Username,
            user.Email,
            user.Role,
            refreshValue,
            refreshExpiresAt);
    }
}

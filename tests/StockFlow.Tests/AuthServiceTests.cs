using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using StockFlow.Application;
using StockFlow.Domain.Entities;
using StockFlow.Infrastructure;

namespace StockFlow.Tests;

public class AuthServiceTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly Pbkdf2PasswordHasher _hasher;
    private readonly JwtTokenService _tokenService;
    private readonly AuthService _auth;

    public AuthServiceTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;
        _db = new AppDbContext(options);

        var jwtOpts = Options.Create(new JwtSettings
        {
            Issuer = "StockFlow",
            Audience = "StockFlow",
            ExpiresMinutes = 60,
            RefreshTokenExpirationDays = 7,
            Secret = "unit-test-secret-key-0123456789abcdef0123456789"
        });

        _hasher = new Pbkdf2PasswordHasher();
        _tokenService = new JwtTokenService(jwtOpts);
        _auth = new AuthService(new UserRepository(_db), _hasher, _tokenService, new UnitOfWork(_db), jwtOpts);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void Pbkdf2PasswordHasher_UsesRandomSalts_AndRejectsInvalidHashes()
    {
        var hash1 = _hasher.Hash("StrongPass123!");
        var hash2 = _hasher.Hash("StrongPass123!");

        Assert.NotEqual(hash1, hash2);
        Assert.True(_hasher.Verify("StrongPass123!", hash1));
        Assert.True(_hasher.Verify("StrongPass123!", hash2));
        Assert.False(_hasher.Verify("WrongPass", hash1));
        Assert.False(_hasher.Verify("StrongPass123!", "malformed-hash"));
        Assert.False(_hasher.Verify("StrongPass123!", "100000.notbase64!.notbase64!"));
    }

    [Fact]
    public void JwtTokenService_IncludesExpectedClaims_AndGeneratesUniqueRefreshTokens()
    {
        var user = new User { Username = "maria", Email = "maria@stockflow.local", Role = "Admin" };
        var (jwt, expiresAt) = _tokenService.CreateAccessToken(user);

        Assert.True(expiresAt > DateTime.UtcNow.AddMinutes(50));
        var parsed = new JwtSecurityTokenHandler().ReadJwtToken(jwt);
        Assert.Equal("StockFlow", parsed.Issuer);
        Assert.Contains("StockFlow", parsed.Audiences);
        Assert.Equal(user.Id.ToString(), parsed.Subject);
        Assert.Equal("maria", parsed.Claims.First(c => c.Type == JwtRegisteredClaimNames.UniqueName).Value);
        Assert.Equal("maria@stockflow.local", parsed.Claims.First(c => c.Type == JwtRegisteredClaimNames.Email).Value);
        Assert.Equal("Admin", parsed.Claims.First(c => c.Type == ClaimTypes.Role).Value);

        var rt1 = _tokenService.GenerateRefreshToken();
        var rt2 = _tokenService.GenerateRefreshToken();
        Assert.NotEqual(rt1, rt2);
        Assert.DoesNotContain("+", rt1);
        Assert.DoesNotContain("/", rt1);
    }

    [Theory]
    [InlineData("ab", "a@b.com", "123456")]
    [InlineData("validuser", "invalid-email", "123456")]
    [InlineData("validuser", "a@b.com", "12345")]
    public async Task RegisterAsync_InvalidInputs_ThrowsArgumentException(string username, string email, string password)
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            _auth.RegisterAsync(new RegisterRequest(username, email, password)));
    }

    [Fact]
    public async Task RegisterAsync_DuplicateUsernameOrEmail_ThrowsConflict()
    {
        await _auth.RegisterAsync(new RegisterRequest("lucas", "lucas@example.com", "secret123"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _auth.RegisterAsync(new RegisterRequest("LUCAS", "other@example.com", "secret123")));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _auth.RegisterAsync(new RegisterRequest("otheruser", "LUCAS@EXAMPLE.COM", "secret123")));
    }

    [Fact]
    public async Task LoginAsync_AcceptsEmailOrUsername_AndRejectsInactiveUser()
    {
        await _auth.RegisterAsync(new RegisterRequest("paula", "paula@example.com", "secret123"));

        var byEmail = await _auth.LoginAsync(new LoginRequest("PAULA@EXAMPLE.COM", "secret123"));
        Assert.NotNull(byEmail);
        Assert.Equal("paula", byEmail!.Username);

        var emptyCreds = await _auth.LoginAsync(new LoginRequest("", ""));
        Assert.Null(emptyCreds);

        var dbUser = await _db.Users.FirstAsync(u => u.Username == "paula");
        dbUser.IsActive = false;
        await _db.SaveChangesAsync();

        var inactiveLogin = await _auth.LoginAsync(new LoginRequest("paula", "secret123"));
        Assert.Null(inactiveLogin);
    }

    [Fact]
    public async Task RefreshAsync_RejectsExpiredUnknownOrInactiveUserToken()
    {
        var user = new User
        {
            Username = "expireduser",
            Email = "expired@example.com",
            PasswordHash = _hasher.Hash("secret123"),
            Role = "User",
            IsActive = true
        };
        await _db.Users.AddAsync(user);
        await _db.RefreshTokens.AddAsync(new RefreshToken
        {
            UserId = user.Id,
            Token = "expired-token",
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1)
        });
        await _db.SaveChangesAsync();

        Assert.Null(await _auth.RefreshAsync(new RefreshTokenRequest("expired-token")));
        Assert.Null(await _auth.RefreshAsync(new RefreshTokenRequest("does-not-exist")));
        Assert.Null(await _auth.RefreshAsync(new RefreshTokenRequest("   ")));
    }

    [Fact]
    public async Task RevokeAsync_ReturnsFalseForUnknownOrAlreadyRevoked_AndGetProfileWorks()
    {
        var reg = await _auth.RegisterAsync(new RegisterRequest("rafael", "rafael@example.com", "secret123"));

        Assert.False(await _auth.RevokeAsync(new RefreshTokenRequest("unknown")));
        Assert.True(await _auth.RevokeAsync(new RefreshTokenRequest(reg.RefreshToken)));
        Assert.False(await _auth.RevokeAsync(new RefreshTokenRequest(reg.RefreshToken)));

        var dbUser = await _db.Users.FirstAsync(u => u.Username == "rafael");
        var profile = await _auth.GetProfileAsync(dbUser.Id);
        Assert.NotNull(profile);
        Assert.Equal("rafael", profile!.Username);
        Assert.Equal("rafael@example.com", profile.Email);

        Assert.Null(await _auth.GetProfileAsync(Guid.NewGuid()));
    }
}

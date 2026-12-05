using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Domain.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;
using StockFlow.Infrastructure.Storage;

namespace StockFlow.Tests;

public class SecurityHardeningTests : IDisposable
{
    private readonly AppDbContext _db;
    private readonly AuthService _auth;

    public SecurityHardeningTests()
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
            Secret = "super-strong-production-secret-key-9876543210abcdef"
        });

        _auth = new AuthService(
            new UserRepository(_db),
            new Pbkdf2PasswordHasher(),
            new JwtTokenService(jwtOpts),
            new UnitOfWork(_db),
            jwtOpts,
            NullLogger<AuthService>.Instance);
    }

    public void Dispose() => _db.Dispose();

    [Fact]
    public void JwtSecretValidator_EnforcesLengthAndRejectsPlaceholdersOutsideDevelopment()
    {
        Assert.Throws<InvalidOperationException>(() =>
            JwtSecretValidator.Validate(new JwtSettings { Secret = "" }, isDevelopment: true));

        Assert.Throws<InvalidOperationException>(() =>
            JwtSecretValidator.Validate(new JwtSettings { Secret = "too-short-secret" }, isDevelopment: true));

        var devPlaceholder = new JwtSettings
        {
            Secret = "dev-only-secret-change-me-in-production-0123456789abcdef"
        };

        // Allowed in Development, rejected in Production
        Assert.Equal(devPlaceholder.Secret, JwtSecretValidator.Validate(devPlaceholder, isDevelopment: true));
        Assert.Throws<InvalidOperationException>(() =>
            JwtSecretValidator.Validate(devPlaceholder, isDevelopment: false));

        var prodSecret = new JwtSettings
        {
            Secret = "K8v#2pL9!qR4mX7zN1bC6fH3jW5tY0uD8eA2sG9vP4nQ7rT1"
        };
        Assert.Equal(prodSecret.Secret, JwtSecretValidator.Validate(prodSecret, isDevelopment: false));
    }

    [Fact]
    public void JwtTokenService_DoesNotFallbackWhenSecretIsMissingOrTooShort()
    {
        var user = new StockFlow.Domain.Entities.User
        {
            Username = "alice",
            Email = "alice@stockflow.local",
            Role = "Customer"
        };

        var emptyTokenSvc = new JwtTokenService(Options.Create(new JwtSettings { Secret = "" }));
        Assert.Throws<InvalidOperationException>(() => emptyTokenSvc.CreateAccessToken(user));

        var shortTokenSvc = new JwtTokenService(Options.Create(new JwtSettings { Secret = "short-key" }));
        Assert.Throws<InvalidOperationException>(() => shortTokenSvc.CreateAccessToken(user));
    }

    [Fact]
    public async Task RefreshTokenReuse_RevokesEntireTokenFamily_WithoutAffectingOtherSessions()
    {
        await _auth.RegisterAsync(new RegisterRequest("diana", "diana@example.com", "secret123"));

        // Session A (e.g., laptop) and Session B (e.g., mobile) get independent token families
        var sessionA1 = await _auth.LoginAsync(new LoginRequest("diana", "secret123"));
        var sessionB1 = await _auth.LoginAsync(new LoginRequest("diana", "secret123"));
        Assert.NotNull(sessionA1);
        Assert.NotNull(sessionB1);

        // Session A rotates A1 -> A2
        var sessionA2 = await _auth.RefreshAsync(new RefreshTokenRequest(sessionA1!.RefreshToken));
        Assert.NotNull(sessionA2);

        // Attacker attempts to reuse already-rotated A1 -> triggers reuse detection and revokes A2
        var reuseAttempt = await _auth.RefreshAsync(new RefreshTokenRequest(sessionA1.RefreshToken));
        Assert.Null(reuseAttempt);

        var persistedA2 = await _db.RefreshTokens.FirstAsync(t => t.Token == sessionA2!.RefreshToken);
        Assert.True(persistedA2.IsRevoked);
        Assert.Equal("Refresh token reuse detected", persistedA2.RevocationReason);

        // Legitimate client holding A2 can no longer refresh either
        Assert.Null(await _auth.RefreshAsync(new RefreshTokenRequest(sessionA2.RefreshToken)));

        // Independent Session B in another token family remains unaffected
        var sessionB2 = await _auth.RefreshAsync(new RefreshTokenRequest(sessionB1!.RefreshToken));
        Assert.NotNull(sessionB2);
        Assert.NotEqual(sessionB1.RefreshToken, sessionB2!.RefreshToken);
    }

    [Fact]
    public void ImageUploadValidator_AcceptsValidMagicBytesForAllSupportedFormats()
    {
        byte[] jpegHeader = [0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01];
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];
        byte[] gifHeader = [0x47, 0x49, 0x46, 0x38, 0x39, 0x61, 0x01, 0x00, 0x01, 0x00, 0x80, 0x00];
        byte[] webpHeader = [0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00, 0x57, 0x45, 0x42, 0x50];

        var jpg = ImageUploadValidator.Validate("photo.JPEG", 1024, jpegHeader);
        Assert.Equal(".jpg", jpg.NormalizedExtension);
        Assert.Equal("image/jpeg", jpg.ContentType);

        var png = ImageUploadValidator.Validate("icon.png", 1024, pngHeader);
        Assert.Equal(".png", png.NormalizedExtension);
        Assert.Equal("image/png", png.ContentType);

        var gif = ImageUploadValidator.Validate("anim.gif", 1024, gifHeader);
        Assert.Equal(".gif", gif.NormalizedExtension);
        Assert.Equal("image/gif", gif.ContentType);

        var webp = ImageUploadValidator.Validate("banner.webp", 1024, webpHeader);
        Assert.Equal(".webp", webp.NormalizedExtension);
        Assert.Equal("image/webp", webp.ContentType);
    }

    [Fact]
    public void ImageUploadValidator_RejectsSpoofedExtensionsFakePayloadsAndOversizedFiles()
    {
        byte[] htmlPayload = "<script>alert(1)</script>"u8.ToArray();
        byte[] pngHeader = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D];

        // Malicious text disguised as .jpg
        Assert.Throws<ArgumentException>(() =>
            ImageUploadValidator.Validate("evil.jpg", htmlPayload.Length, htmlPayload));

        // PNG binary bytes disguised with .jpg extension
        Assert.Throws<ArgumentException>(() =>
            ImageUploadValidator.Validate("mismatch.jpg", 2048, pngHeader));

        // Unsupported SVG extension
        Assert.Throws<ArgumentException>(() =>
            ImageUploadValidator.Validate("vector.svg", htmlPayload.Length, htmlPayload));

        // Oversized (> 5 MB)
        Assert.Throws<ArgumentException>(() =>
            ImageUploadValidator.Validate("huge.png", ImageUploadValidator.MaxImageSizeBytes + 1, pngHeader));

        // Empty file
        Assert.Throws<ArgumentException>(() =>
            ImageUploadValidator.Validate("empty.png", 0, ReadOnlySpan<byte>.Empty));
    }

    [Fact]
    public void S3ImageStorageService_BuildsExpectedPublicUrls()
    {
        using var minioStorage = new S3ImageStorageService(
            Options.Create(new StorageSettings
            {
                Provider = "S3",
                Endpoint = "http://minio:9000",
                PublicBaseUrl = "http://localhost:9000/stockflow-images",
                BucketName = "stockflow-images",
                AccessKey = "stockflow",
                SecretKey = "stockflow123",
                ForcePathStyle = true
            }),
            NullLogger<S3ImageStorageService>.Instance);

        Assert.Equal("http://localhost:9000/stockflow-images/abc.png", minioStorage.BuildPublicUrl("abc.png"));
    }

    [Fact]
    public async Task EventProcessing_OrderLifecycleNotifiesOwningUserIdempotently()
    {
        var notifier = new RecordingRealtimeNotifier();
        var processor = new EventProcessingService(
            new EventLogRepository(_db),
            new StockAlertRepository(_db),
            new ProductRepository(_db),
            new OrderRepository(_db),
            new DashboardSnapshotRepository(_db),
            new UnitOfWork(_db),
            notifier);

        var userId = Guid.NewGuid();
        var orderId = Guid.NewGuid();
        var evt = new PaymentConfirmedEvent(orderId, "SF-0101", userId, "Pix", 199.90m, "PIX-REF-101");
        var envelope = new EventEnvelope(evt.EventId, evt.EventType, evt.RoutingKey, JsonSerializer.Serialize(evt), evt.OccurredAt);

        await processor.HandleOrderLifecycleAsync(envelope, RabbitMqQueues.Orders);
        // Redelivery on same queue must be ignored (no duplicate user notification)
        await processor.HandleOrderLifecycleAsync(envelope, RabbitMqQueues.Orders);

        Assert.Single(notifier.AdminEvents);
        var (targetUserId, notification) = Assert.Single(notifier.UserOrderNotifications);
        Assert.Equal(userId, targetUserId);
        Assert.Equal(orderId, notification.OrderId);
        Assert.Equal("SF-0101", notification.OrderNumber);
        Assert.Equal(nameof(PaymentConfirmedEvent), notification.EventType);
    }

    private sealed class RecordingRealtimeNotifier : IRealtimeNotifier
    {
        public List<EventLogDto> AdminEvents { get; } = new();
        public List<(Guid UserId, UserOrderNotificationDto Notification)> UserOrderNotifications { get; } = new();

        public Task BroadcastEventAsync(EventLogDto eventLog, CancellationToken ct = default)
        {
            AdminEvents.Add(eventLog);
            return Task.CompletedTask;
        }

        public Task BroadcastAlertAsync(StockAlertDto alert, CancellationToken ct = default) => Task.CompletedTask;
        public Task BroadcastDashboardUpdatedAsync(CancellationToken ct = default) => Task.CompletedTask;

        public Task NotifyUserOrderUpdatedAsync(Guid userId, UserOrderNotificationDto notification, CancellationToken ct = default)
        {
            UserOrderNotifications.Add((userId, notification));
            return Task.CompletedTask;
        }
    }
}

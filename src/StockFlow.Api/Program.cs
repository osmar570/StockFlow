using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using StackExchange.Redis;
using StockFlow.Api.Hubs;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Infrastructure;
using StockFlow.Infrastructure.Messaging;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddControllers();
var signalRBuilder = builder.Services.AddSignalR();
var redisSettings = builder.Configuration.GetSection("Redis").Get<RedisSettings>() ?? new RedisSettings();
if (redisSettings.Enabled && !string.IsNullOrWhiteSpace(redisSettings.ConnectionString))
{
    signalRBuilder.AddStackExchangeRedis(redisSettings.ConnectionString, o =>
    {
        o.Configuration.ChannelPrefix = RedisChannel.Literal(redisSettings.ChannelPrefix);
        o.Configuration.AbortOnConnectFail = false;
    });
}
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StockFlow API",
        Version = "v1",
        Description = "Event-driven inventory and orders management API backed by PostgreSQL, RabbitMQ and SignalR."
    });
    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Description = "JWT Authorization header. Example: \"Bearer {token}\"",
        Name = "Authorization",
        In = ParameterLocation.Header,
        Type = SecuritySchemeType.ApiKey,
        Scheme = "Bearer"
    });
    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        { new OpenApiSecurityScheme { Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" } }, Array.Empty<string>() }
    });
});

// Register SignalR real-time notifier before AddInfrastructure so it overrides NullRealtimeNotifier
builder.Services.AddSingleton<IRealtimeNotifier, SignalRRealtimeNotifier>();
var runWorkersInApi = builder.Configuration.GetValue<bool>("Workers:RunInApi", true);
builder.Services.AddInfrastructure(builder.Configuration, registerBackgroundWorkers: runWorkersInApi);

if (!runWorkersInApi && redisSettings.Enabled && !string.IsNullOrWhiteSpace(redisSettings.ConnectionString))
{
    builder.Services.AddHostedService<RedisRealtimeRelayService>();
}

builder.Services.AddScoped<CategoryService>();
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<DashboardService>();
builder.Services.AddScoped<EventQueryService>();

var jwt = builder.Configuration.GetSection("Jwt").Get<JwtSettings>() ?? new JwtSettings();
var validatedJwtSecret = JwtSecretValidator.Validate(jwt, builder.Environment.IsDevelopment());

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        o.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwt.Issuer,
            ValidAudience = jwt.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(validatedJwtSecret))
        };

        // Allow SignalR WebSocket connections to authenticate via ?access_token=
        o.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs/stockflow"))
                    context.Token = accessToken;
                return Task.CompletedTask;
            }
        };
    });
builder.Services.AddAuthorization();

var rateLimiting = builder.Configuration.GetSection("RateLimiting").Get<RateLimitingSettings>() ?? new RateLimitingSettings();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, ct) =>
    {
        var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
            : Math.Max(1, rateLimiting.AuthWindowSeconds);

        context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = "Too many requests. Please try again later.",
            retryAfterSeconds
        }, ct);
    };

    options.AddPolicy(RateLimitPolicies.Auth, httpContext =>
    {
        if (!rateLimiting.Enabled)
            return RateLimitPartition.GetNoLimiter("disabled");

        var clientKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, rateLimiting.AuthPermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, rateLimiting.AuthWindowSeconds)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });

    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
    {
        if (!rateLimiting.Enabled || httpContext.Request.Path.StartsWithSegments("/api/health"))
            return RateLimitPartition.GetNoLimiter("exempt");

        var clientKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientKey, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = Math.Max(1, rateLimiting.ApiPermitLimit),
            Window = TimeSpan.FromSeconds(Math.Max(1, rateLimiting.ApiWindowSeconds)),
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? new[] { "http://localhost:5173", "http://localhost:3000" };

builder.Services.AddCors(o => o.AddPolicy("Frontend", p => p
    .WithOrigins(allowedOrigins)
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()
    .WithExposedHeaders("X-Idempotent-Replayed", "Retry-After")));

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

var storageSettings = app.Configuration.GetSection("Storage").Get<StorageSettings>() ?? new StorageSettings();
if (!string.Equals(storageSettings.Provider, "S3", StringComparison.OrdinalIgnoreCase))
{
    var uploadsPath = Path.IsPathRooted(storageSettings.LocalRootPath)
        ? storageSettings.LocalRootPath
        : Path.Combine(app.Environment.ContentRootPath, string.IsNullOrWhiteSpace(storageSettings.LocalRootPath) ? "uploads" : storageSettings.LocalRootPath);
    Directory.CreateDirectory(uploadsPath);
    app.UseStaticFiles(new StaticFileOptions
    {
        FileProvider = new PhysicalFileProvider(uploadsPath),
        RequestPath = "/uploads"
    });
}

app.UseCors("Frontend");
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHub<StockFlowHub>("/hubs/stockflow");

// Apply EF Core migrations and seed initial data with retries for container startup resilience
using (var scope = app.Services.CreateScope())
{
    var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Startup");
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
    var demoUser = scope.ServiceProvider.GetRequiredService<IOptions<DemoUserSettings>>().Value;
    var checkoutOpts = scope.ServiceProvider.GetRequiredService<CheckoutOptions>();
    var signal = scope.ServiceProvider.GetRequiredService<OutboxSignal>();

    for (var attempt = 1; attempt <= 10; attempt++)
    {
        try
        {
            await DbSeeder.SeedAsync(db, hasher, demoUser, signal, checkoutOpts.ReservationTimeoutMinutes);
            break;
        }
        catch (Exception ex) when (attempt < 10)
        {
            logger.LogWarning(ex, "Database not ready yet (attempt {Attempt}/10). Retrying in 2s...", attempt);
            await Task.Delay(TimeSpan.FromSeconds(2));
        }
    }
}

app.Run();

/// <summary>Exposed for WebApplicationFactory&lt;Program&gt; integration tests.</summary>
public partial class Program;

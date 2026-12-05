using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StackExchange.Redis;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Infrastructure.Messaging;
using StockFlow.Infrastructure.Storage;

namespace StockFlow.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration config,
        bool registerBackgroundWorkers = true)
    {
        services.Configure<JwtSettings>(config.GetSection("Jwt"));
        services.Configure<DemoUserSettings>(config.GetSection("DemoUser"));
        services.Configure<RabbitMqSettings>(config.GetSection("RabbitMq"));
        services.Configure<RedisSettings>(config.GetSection("Redis"));
        services.Configure<StorageSettings>(config.GetSection("Storage"));

        var storageProvider = config.GetSection("Storage")["Provider"] ?? "Local";
        if (string.Equals(storageProvider, "S3", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IImageStorageService, S3ImageStorageService>();
        }
        else
        {
            services.AddSingleton<IImageStorageService, LocalImageStorageService>();
        }

        var checkoutOptions = config.GetSection("Checkout").Get<CheckoutOptions>() ?? new CheckoutOptions();
        services.AddSingleton(checkoutOptions);

        // Dev fallback: set UseInMemoryDatabase=true to run the API without PostgreSQL.
        if (config.GetValue<bool>("UseInMemoryDatabase"))
        {
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase("StockFlow"));
        }
        else
        {
            services.AddDbContext<AppDbContext>(o => o.UseNpgsql(
                config.GetConnectionString("DefaultConnection")));
        }

        services.AddScoped<ICategoryRepository, CategoryRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<ISystemSettingRepository, SystemSettingRepository>();
        services.AddScoped<IIdempotencyRepository, IdempotencyRepository>();
        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IEventLogRepository, EventLogRepository>();
        services.AddScoped<IStockAlertRepository, StockAlertRepository>();
        services.AddScoped<IDashboardSnapshotRepository, DashboardSnapshotRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddScoped<ITokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<EventProcessingService>();
        services.AddScoped<IHealthDiagnosticsService, HealthDiagnosticsService>();
        services.AddScoped<CheckoutService>();
        services.AddScoped<IdempotencyService>();
        services.AddScoped<UserManagementService>();

        // Default no-op real-time notifier (overridden by SignalR in StockFlow.Api or Redis in StockFlow.Worker)
        services.TryAddSingleton<IRealtimeNotifier, NullRealtimeNotifier>();

        // Optional Redis connection for cross-process outbox wakeups & worker->API realtime relay
        var redisSettings = config.GetSection("Redis").Get<RedisSettings>() ?? new RedisSettings();
        if (redisSettings.Enabled && !string.IsNullOrWhiteSpace(redisSettings.ConnectionString))
        {
            services.TryAddSingleton<IConnectionMultiplexer>(_ =>
            {
                var options = ConfigurationOptions.Parse(redisSettings.ConnectionString);
                options.AbortOnConnectFail = false;
                return ConnectionMultiplexer.Connect(options);
            });

            services.AddSingleton(sp =>
            {
                var mux = sp.GetRequiredService<IConnectionMultiplexer>();
                var channel = RedisChannel.Literal(redisSettings.OutboxNotifyChannel);
                return new OutboxSignal(() =>
                    mux.GetSubscriber().Publish(channel, "1", CommandFlags.FireAndForget));
            });
        }
        else
        {
            services.AddSingleton<OutboxSignal>();
        }

        // Event-driven messaging (RabbitMQ connection + pooled publisher)
        services.AddSingleton<RabbitMqConnectionProvider>();
        services.AddSingleton<IBrokerHealthChecker>(sp => sp.GetRequiredService<RabbitMqConnectionProvider>());
        services.AddSingleton<IEventBus, RabbitMqEventBus>();

        if (registerBackgroundWorkers)
            services.AddBackgroundWorkers(redisSettings);

        return services;
    }

    /// <summary>Registers background workers (Outbox publisher, RabbitMQ consumers, reservation expiration sweep).</summary>
    public static IServiceCollection AddBackgroundWorkers(this IServiceCollection services, RedisSettings? redisSettings = null)
    {
        services.AddHostedService<OutboxPublisherWorker>();
        services.AddHostedService<RabbitMqConsumerWorker>();
        services.AddHostedService<ReservationExpirationWorker>();

        if (redisSettings is { Enabled: true } && !string.IsNullOrWhiteSpace(redisSettings.ConnectionString))
            services.AddHostedService<RedisOutboxSignalListener>();

        return services;
    }
}

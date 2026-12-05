using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using StockFlow.Application;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace StockFlow.IntegrationTests;

/// <summary>
/// Shared Testcontainers collection fixture spinning up ephemeral PostgreSQL 16 and RabbitMQ 3.13
/// containers alongside a real <see cref="WebApplicationFactory{TEntryPoint}"/> hosting StockFlow.Api.
/// </summary>
public sealed class IntegrationTestFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("stockflow_test")
        .WithUsername("stockflow")
        .WithPassword("stockflow")
        .Build();

    private readonly RabbitMqContainer _rabbitmq = new RabbitMqBuilder()
        .WithImage("rabbitmq:3.13-management-alpine")
        .WithUsername("stockflow")
        .WithPassword("stockflow")
        .Build();

    private readonly string _tempUploadsDir = Path.Combine(Path.GetTempPath(), $"stockflow-it-uploads-{Guid.NewGuid():N}");

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;
    public string PostgresConnectionString => _postgres.GetConnectionString();
    public string RabbitMqHost => _rabbitmq.Hostname;
    public int RabbitMqAmqpPort => _rabbitmq.GetMappedPublicPort(5672);

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(_tempUploadsDir);

        await Task.WhenAll(_postgres.StartAsync(), _rabbitmq.StartAsync());

        Factory = new StockFlowWebApplicationFactory(
            PostgresConnectionString,
            RabbitMqHost,
            RabbitMqAmqpPort,
            _tempUploadsDir);

        // Trigger host startup, EF Core migrations, seeding, and RabbitMQ topology declaration
        using var client = Factory.CreateClient();
        using var response = await client.GetAsync("/api/health");
        response.EnsureSuccessStatusCode();
    }

    public HttpClient CreateClient() => Factory.CreateClient();

    public async Task<AuthResponse> LoginAsAdminAsync()
    {
        using var client = CreateClient();
        using var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest("admin", "admin123"));
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    public async Task<AuthResponse> RegisterCustomerAsync(string prefix = "cust")
    {
        using var client = CreateClient();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var request = new RegisterRequest($"{prefix}_{suffix}", $"{prefix}_{suffix}@stockflow.test", "StrongPass123!");
        using var response = await client.PostAsJsonAsync("/api/auth/register", request);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AuthResponse>())!;
    }

    public HttpClient CreateAuthenticatedClient(string jwt)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jwt);
        return client;
    }

    public async Task DisposeAsync()
    {
        if (Factory is not null)
            await Factory.DisposeAsync();

        await Task.WhenAll(_postgres.DisposeAsync().AsTask(), _rabbitmq.DisposeAsync().AsTask());

        try
        {
            if (Directory.Exists(_tempUploadsDir))
                Directory.Delete(_tempUploadsDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup errors
        }
    }

    private sealed class StockFlowWebApplicationFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly string _rabbitHost;
        private readonly int _rabbitPort;
        private readonly string _uploadsDir;

        public StockFlowWebApplicationFactory(
            string connectionString,
            string rabbitHost,
            int rabbitPort,
            string uploadsDir)
        {
            _connectionString = connectionString;
            _rabbitHost = rabbitHost;
            _rabbitPort = rabbitPort;
            _uploadsDir = uploadsDir;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            // UseSetting applies before Program.cs evaluates builder.Configuration (JWT, RateLimiting, Storage, DB, RabbitMQ)
            builder.UseSetting("UseInMemoryDatabase", "false");
            builder.UseSetting("Workers:RunInApi", "true");
            builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
            builder.UseSetting("Redis:Enabled", "false");
            builder.UseSetting("RateLimiting:Enabled", "false");
            builder.UseSetting("Jwt:Secret", "integration-test-super-strong-signing-key-0123456789abcdef");
            builder.UseSetting("Jwt:Issuer", "StockFlow");
            builder.UseSetting("Jwt:Audience", "StockFlow");
            builder.UseSetting("Storage:Provider", "Local");
            builder.UseSetting("Storage:LocalRootPath", _uploadsDir);
            builder.UseSetting("RabbitMq:Enabled", "true");
            builder.UseSetting("RabbitMq:Host", _rabbitHost);
            builder.UseSetting("RabbitMq:Port", _rabbitPort.ToString(CultureInfo.InvariantCulture));
            builder.UseSetting("RabbitMq:Username", "stockflow");
            builder.UseSetting("RabbitMq:Password", "stockflow");
            builder.UseSetting("RabbitMq:OutboxPollingIntervalMs", "250");
            builder.UseSetting("RabbitMq:MaxConsumerRetries", "1");
            builder.UseSetting("RabbitMq:RetryBaseDelayMs", "300");
        }
    }
}

[CollectionDefinition(Name)]
public sealed class IntegrationCollection : ICollectionFixture<IntegrationTestFixture>
{
    public const string Name = "StockFlowIntegration";
}

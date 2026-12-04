using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using StockFlow.Application;

namespace StockFlow.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration config)
    {
        services.Configure<JwtSettings>(config.GetSection("Jwt"));
        services.Configure<DemoUserSettings>(config.GetSection("DemoUser"));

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

        services.AddScoped<IProductRepository, ProductRepository>();
        services.AddScoped<IOrderRepository, OrderRepository>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<ITokenService, JwtTokenService>();
        services.AddScoped<IAuthService, AuthService>();
        return services;
    }
}

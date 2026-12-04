using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application;
using StockFlow.Application.Events;
using StockFlow.Infrastructure;

namespace StockFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class EventsController : ControllerBase
{
    private readonly EventQueryService _service;
    public EventsController(EventQueryService service) => _service = service;

    /// <summary>Lists paginated domain events consumed asynchronously via RabbitMQ.</summary>
    [HttpGet]
    public async Task<ActionResult<PagedResult<EventLogDto>>> List(
        [FromQuery] string? eventType,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await _service.ListEventsPagedAsync(eventType, page, pageSize, ct));
}

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class AlertsController : ControllerBase
{
    private readonly EventQueryService _service;
    public AlertsController(EventQueryService service) => _service = service;

    /// <summary>Lists stock alerts created and resolved asynchronously by the RabbitMQ alerts consumer.</summary>
    [HttpGet]
    public async Task<ActionResult<List<StockAlertDto>>> List(
        [FromQuery] bool activeOnly = true,
        CancellationToken ct = default)
        => Ok(await _service.ListAlertsAsync(activeOnly, ct));
}

[ApiController]
[Route("api/[controller]")]
public class HealthController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IBrokerHealthChecker _broker;
    private readonly IHealthDiagnosticsService _diagnostics;
    private readonly IHostEnvironment _env;

    public HealthController(
        AppDbContext db,
        IBrokerHealthChecker broker,
        IHealthDiagnosticsService diagnostics,
        IHostEnvironment env)
    {
        _db = db;
        _broker = broker;
        _diagnostics = diagnostics;
        _env = env;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<SystemHealthDto>> Get(CancellationToken ct = default)
    {
        var dbHealthy = await _db.Database.CanConnectAsync(ct);
        var brokerStatus = _broker.GetStatus();
        var brokerHealthy = _broker.IsHealthy();

        var healthy = dbHealthy && brokerHealthy;
        var dto = new SystemHealthDto(
            Status: healthy ? "Healthy" : "Degraded",
            Database: dbHealthy ? "Connected" : "Disconnected",
            RabbitMq: brokerStatus,
            Timestamp: DateTime.UtcNow);

        return healthy ? Ok(dto) : StatusCode(StatusCodes.Status503ServiceUnavailable, dto);
    }

    /// <summary>Returns detailed diagnostics for API runtime, PostgreSQL connections (active/max), and RabbitMQ queues.</summary>
    [HttpGet("details")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<DetailedHealthDto>> Details(CancellationToken ct = default)
    {
        var details = await _diagnostics.GetDetailedHealthAsync(_env.EnvironmentName, ct);
        return Ok(details);
    }
}

using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application;
using StockFlow.Domain.Entities;

namespace StockFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class OrdersController : ControllerBase
{
    private readonly OrderService _service;
    public OrdersController(OrderService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<PagedResult<OrderDto>>> List(
        [FromQuery] string? status,
        [FromQuery] DateTime? from,
        [FromQuery] DateTime? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        OrderStatus? parsed = null;
        if (!string.IsNullOrWhiteSpace(status) && !Enum.TryParse<OrderStatus>(status, true, out var s))
            return BadRequest(new { message = $"Invalid status '{status}'. Use Created, Completed or Cancelled." });
        if (!string.IsNullOrWhiteSpace(status)) parsed = Enum.Parse<OrderStatus>(status, true);
        return Ok(await _service.ListPagedAsync(parsed, from, to, page, pageSize, ct));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OrderDto>> Get(Guid id, CancellationToken ct = default)
        => Ok(await _service.GetAsync(id, ct));

    [HttpPost]
    public async Task<ActionResult<OrderDto>> Create([FromBody] CreateOrderRequest request, CancellationToken ct = default)
    {
        var created = await _service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<OrderDto>> Cancel(Guid id, CancellationToken ct = default)
        => Ok(await _service.CancelAsync(id, ct));

    [HttpPost("{id:guid}/complete")]
    public async Task<ActionResult<OrderDto>> Complete(Guid id, CancellationToken ct = default)
        => Ok(await _service.CompleteAsync(id, ct));
}

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class DashboardController : ControllerBase
{
    private readonly DashboardService _service;
    public DashboardController(DashboardService service) => _service = service;

    [HttpGet]
    public async Task<ActionResult<DashboardDto>> Get(
        [FromQuery] DateTime? from, [FromQuery] DateTime? to, CancellationToken ct = default)
        => Ok(await _service.GetAsync(from, to, ct));
}

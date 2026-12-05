using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StockFlow.Application;

namespace StockFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CheckoutController : ControllerBase
{
    private readonly CheckoutService _checkout;
    private readonly IdempotencyService _idempotency;

    public CheckoutController(CheckoutService checkout, IdempotencyService idempotency)
    {
        _checkout = checkout;
        _idempotency = idempotency;
    }

    private Guid GetUserId()
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out var id))
            throw new UnauthorizedAccessException("Invalid user token.");
        return id;
    }

    private bool IsAdmin() => User.IsInRole("Admin");

    [HttpGet("config")]
    [AllowAnonymous]
    public async Task<ActionResult<CheckoutSettingsDto>> GetConfig(CancellationToken ct = default)
        => Ok(await _checkout.GetSettingsAsync(ct));

    /// <summary>Starts checkout and holds stock for the configured payment window (supports Idempotency-Key header).</summary>
    [HttpPost("initiate")]
    public async Task<ActionResult<CheckoutResponseDto>> Initiate(
        [FromBody] InitiateCheckoutRequest request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var userId = GetUserId();
        var exec = await _idempotency.ExecuteAsync(
            idempotencyKey,
            userId,
            "POST:/api/checkout/initiate",
            request,
            async token => (StatusCodes.Status201Created, await _checkout.InitiateCheckoutAsync(userId, request, token)),
            ct);

        if (exec.Replayed)
            Response.Headers["X-Idempotent-Replayed"] = "true";

        return StatusCode(exec.StatusCode, exec.Data);
    }

    /// <summary>Placeholder payment gateway confirmation: deducts reserved stock and fires all purchase events (supports Idempotency-Key header).</summary>
    [HttpPost("{orderId:guid}/confirm-payment")]
    public async Task<ActionResult<OrderDto>> ConfirmPayment(
        Guid orderId,
        [FromBody] ConfirmPaymentRequest? request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey = null,
        CancellationToken ct = default)
    {
        var userId = GetUserId();
        var isAdmin = IsAdmin();
        var exec = await _idempotency.ExecuteAsync(
            idempotencyKey,
            userId,
            $"POST:/api/checkout/{orderId}/confirm-payment",
            request,
            async token => (StatusCodes.Status200OK, await _checkout.ConfirmPaymentAsync(orderId, userId, isAdmin, request, token)),
            ct);

        if (exec.Replayed)
            Response.Headers["X-Idempotent-Replayed"] = "true";

        return StatusCode(exec.StatusCode, exec.Data);
    }

    /// <summary>Cancels a checkout awaiting payment and releases the held stock immediately.</summary>
    [HttpPost("{orderId:guid}/cancel")]
    public async Task<ActionResult<OrderDto>> CancelCheckout(Guid orderId, CancellationToken ct = default)
        => Ok(await _checkout.CancelCheckoutAsync(orderId, GetUserId(), IsAdmin(), ct));

    [HttpGet("my-orders")]
    public async Task<ActionResult<PagedResult<OrderDto>>> MyOrders(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        CancellationToken ct = default)
        => Ok(await _checkout.ListMyOrdersAsync(GetUserId(), page, pageSize, ct));
}

/// <summary>Admin-only endpoint to inspect users and promote/demote roles (Admin / Customer).</summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class UsersController : ControllerBase
{
    private readonly UserManagementService _users;
    public UsersController(UserManagementService users) => _users = users;

    [HttpGet]
    public async Task<ActionResult<List<UserAdminDto>>> List(CancellationToken ct = default)
        => Ok(await _users.ListUsersAsync(ct));

    [HttpPut("{id:guid}/role")]
    public async Task<ActionResult<UserAdminDto>> UpdateRole(
        Guid id,
        [FromBody] UpdateUserRoleRequest request,
        CancellationToken ct = default)
    {
        var actor = User.Identity?.Name ?? User.FindFirstValue("unique_name") ?? "admin";
        return Ok(await _users.UpdateRoleAsync(id, request.Role, actor, ct));
    }
}

/// <summary>Admin-only runtime configuration for checkout stock hold duration.</summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Admin")]
public class SettingsController : ControllerBase
{
    private readonly CheckoutService _checkout;
    public SettingsController(CheckoutService checkout) => _checkout = checkout;

    [HttpGet("checkout")]
    public async Task<ActionResult<CheckoutSettingsDto>> GetCheckout(CancellationToken ct = default)
        => Ok(await _checkout.GetSettingsAsync(ct));

    [HttpPut("checkout")]
    public async Task<ActionResult<CheckoutSettingsDto>> UpdateCheckout(
        [FromBody] UpdateCheckoutSettingsRequest request,
        CancellationToken ct = default)
        => Ok(await _checkout.UpdateTimeoutAsync(request.ReservationTimeoutMinutes, ct));
}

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
    public CheckoutController(CheckoutService checkout) => _checkout = checkout;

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

    /// <summary>Starts checkout and holds stock for the configured payment window (default 60 minutes).</summary>
    [HttpPost("initiate")]
    public async Task<ActionResult<CheckoutResponseDto>> Initiate(
        [FromBody] InitiateCheckoutRequest request,
        CancellationToken ct = default)
    {
        try
        {
            var result = await _checkout.InitiateCheckoutAsync(GetUserId(), request, ct);
            return CreatedAtAction(nameof(MyOrders), result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }

    /// <summary>Placeholder payment gateway confirmation: deducts reserved stock and fires all purchase events.</summary>
    [HttpPost("{orderId:guid}/confirm-payment")]
    public async Task<ActionResult<OrderDto>> ConfirmPayment(
        Guid orderId,
        [FromBody] ConfirmPaymentRequest? request,
        CancellationToken ct = default)
    {
        try
        {
            return Ok(await _checkout.ConfirmPaymentAsync(orderId, GetUserId(), IsAdmin(), request, ct));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

    /// <summary>Cancels a checkout awaiting payment and releases the held stock immediately.</summary>
    [HttpPost("{orderId:guid}/cancel")]
    public async Task<ActionResult<OrderDto>> CancelCheckout(Guid orderId, CancellationToken ct = default)
    {
        try
        {
            return Ok(await _checkout.CancelCheckoutAsync(orderId, GetUserId(), IsAdmin(), ct));
        }
        catch (UnauthorizedAccessException) { return Forbid(); }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
    }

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
        try
        {
            var actor = User.Identity?.Name ?? User.FindFirstValue("unique_name") ?? "admin";
            return Ok(await _users.UpdateRoleAsync(id, request.Role, actor, ct));
        }
        catch (KeyNotFoundException ex) { return NotFound(new { message = ex.Message }); }
        catch (InvalidOperationException ex) { return Conflict(new { message = ex.Message }); }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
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
    {
        try
        {
            return Ok(await _checkout.UpdateTimeoutAsync(request.ReservationTimeoutMinutes, ct));
        }
        catch (ArgumentException ex) { return BadRequest(new { message = ex.Message }); }
    }
}

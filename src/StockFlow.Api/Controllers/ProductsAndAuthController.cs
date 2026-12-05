using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using StockFlow.Application;

namespace StockFlow.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _auth;
    public AuthController(IAuthService auth) => _auth = auth;

    /// <summary>Authenticates against the PostgreSQL Users table and returns a JWT + Refresh Token.</summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest request, CancellationToken ct = default)
    {
        var result = await _auth.LoginAsync(request, ct);
        return result is null ? Unauthorized(new { message = "Invalid username or password." }) : Ok(result);
    }

    /// <summary>Registers a new standard user account and returns a JWT + Refresh Token.</summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<AuthResponse>> Register([FromBody] RegisterRequest request, CancellationToken ct = default)
    {
        var result = await _auth.RegisterAsync(request, ct);
        return CreatedAtAction(nameof(Me), result);
    }

    /// <summary>Rotates a valid refresh token and issues a new JWT + Refresh Token pair.</summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Auth)]
    public async Task<ActionResult<AuthResponse>> Refresh([FromBody] RefreshTokenRequest request, CancellationToken ct = default)
    {
        var result = await _auth.RefreshAsync(request, ct);
        return result is null ? Unauthorized(new { message = "Invalid or expired refresh token." }) : Ok(result);
    }

    /// <summary>Revokes an active refresh token (logout).</summary>
    [HttpPost("revoke")]
    [Authorize]
    public async Task<IActionResult> Revoke([FromBody] RefreshTokenRequest request, CancellationToken ct = default)
    {
        await _auth.RevokeAsync(request, ct);
        return NoContent();
    }

    /// <summary>Returns the currently authenticated user profile.</summary>
    [HttpGet("me")]
    [Authorize]
    public async Task<ActionResult<UserProfileDto>> Me(CancellationToken ct = default)
    {
        var sub = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(sub, out var userId))
            return Unauthorized();

        var profile = await _auth.GetProfileAsync(userId, ct);
        return profile is null ? Unauthorized() : Ok(profile);
    }
}

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class CategoriesController : ControllerBase
{
    private readonly CategoryService _service;
    public CategoriesController(CategoryService service) => _service = service;

    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<List<CategoryDto>>> List(CancellationToken ct = default)
        => Ok(await _service.ListAsync(ct));

    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<CategoryDto>> Get(Guid id, CancellationToken ct = default)
        => Ok(await _service.GetAsync(id, ct));

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<CategoryDto>> Create([FromBody] CreateCategoryRequest request, CancellationToken ct = default)
    {
        var created = await _service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<CategoryDto>> Update(Guid id, [FromBody] UpdateCategoryRequest request, CancellationToken ct = default)
        => Ok(await _service.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct = default)
    {
        await _service.DeleteAsync(id, ct);
        return NoContent();
    }
}

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class ProductsController : ControllerBase
{
    private readonly ProductService _service;
    private readonly IImageStorageService _imageStorage;

    public ProductsController(ProductService service, IImageStorageService imageStorage)
    {
        _service = service;
        _imageStorage = imageStorage;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<ActionResult<PagedResult<ProductDto>>> List(
        [FromQuery] string? search,
        [FromQuery] string? category,
        [FromQuery] Guid? categoryId,
        [FromQuery] bool lowStockOnly = false,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
        => Ok(await _service.ListPagedAsync(search, category, categoryId, lowStockOnly, page, pageSize, ct));

    [HttpGet("{id:guid}")]
    [AllowAnonymous]
    public async Task<ActionResult<ProductDto>> Get(Guid id, CancellationToken ct = default)
        => Ok(await _service.GetAsync(id, ct));

    [HttpPost("upload-image")]
    [Authorize(Roles = "Admin")]
    [RequestSizeLimit(ImageUploadValidator.MaxImageSizeBytes)]
    public async Task<ActionResult<object>> UploadImage(IFormFile? file, CancellationToken ct = default)
    {
        if (file is null || file.Length == 0)
            throw new ArgumentException("Please select an image file to upload.");

        if (file.Length > ImageUploadValidator.MaxImageSizeBytes)
            throw new ArgumentException("Image exceeds the maximum allowed size of 5 MB.");

        await using var buffer = new MemoryStream((int)Math.Min(file.Length, ImageUploadValidator.MaxImageSizeBytes));
        await file.CopyToAsync(buffer, ct);

        var raw = buffer.GetBuffer();
        var headerLen = (int)Math.Min(buffer.Length, ImageUploadValidator.HeaderBytesRequired);
        var validated = ImageUploadValidator.Validate(file.FileName, buffer.Length, raw.AsSpan(0, headerLen));

        buffer.Position = 0;
        var fileName = $"{Guid.NewGuid():N}{validated.NormalizedExtension}";
        var imageUrl = await _imageStorage.UploadAsync(buffer, fileName, validated.ContentType, ct);

        return Ok(new { imageUrl, contentType = validated.ContentType });
    }

    [HttpPost]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ProductDto>> Create([FromBody] CreateProductRequest request, CancellationToken ct = default)
    {
        var created = await _service.CreateAsync(request, ct);
        return CreatedAtAction(nameof(Get), new { id = created.Id }, created);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<ActionResult<ProductDto>> Update(Guid id, [FromBody] UpdateProductRequest request, CancellationToken ct = default)
        => Ok(await _service.UpdateAsync(id, request, ct));

    [HttpDelete("{id:guid}")]
    [Authorize(Roles = "Admin")]
    public async Task<IActionResult> Delete(Guid id, CancellationToken ct = default)
    {
        await _service.DeleteAsync(id, ct);
        return NoContent();
    }
}

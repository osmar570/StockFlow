using StockFlow.Domain.Entities;

namespace StockFlow.Application;

/// <summary>Checkout configuration defaults bound from appsettings ("Checkout").</summary>
public class CheckoutOptions
{
    public const string TimeoutSettingKey = "Checkout:ReservationTimeoutMinutes";
    public int ReservationTimeoutMinutes { get; set; } = 60;
}

/// <summary>Orchestrates customer checkout, stock reservation holds, payment gateway confirmation, and timeout expiration.</summary>
public class CheckoutService
{
    private readonly IOrderRepository _orders;
    private readonly IProductRepository _products;
    private readonly ISystemSettingRepository _settings;
    private readonly IUnitOfWork _uow;
    private readonly CheckoutOptions _defaults;

    public CheckoutService(
        IOrderRepository orders,
        IProductRepository products,
        ISystemSettingRepository settings,
        IUnitOfWork uow,
        CheckoutOptions? defaults = null)
    {
        _orders = orders;
        _products = products;
        _settings = settings;
        _uow = uow;
        _defaults = defaults ?? new CheckoutOptions();
    }

    public async Task<CheckoutSettingsDto> GetSettingsAsync(CancellationToken ct = default)
    {
        var timeout = await GetReservationTimeoutMinutesAsync(ct);
        var methods = Enum.GetNames<PaymentMethod>().ToList();
        return new CheckoutSettingsDto(timeout, methods);
    }

    public async Task<CheckoutSettingsDto> UpdateTimeoutAsync(int minutes, CancellationToken ct = default)
    {
        if (minutes < 1 || minutes > 1440)
            throw new ArgumentException("Reservation timeout must be between 1 and 1440 minutes (24 hours).");

        await _settings.SetValueAsync(CheckoutOptions.TimeoutSettingKey, minutes.ToString(), ct);
        await _uow.SaveChangesAsync(ct);
        return await GetSettingsAsync(ct);
    }

    public async Task<int> GetReservationTimeoutMinutesAsync(CancellationToken ct = default)
    {
        var raw = await _settings.GetValueAsync(CheckoutOptions.TimeoutSettingKey, ct);
        if (int.TryParse(raw, out var parsed) && parsed >= 1 && parsed <= 1440)
            return parsed;
        return Math.Clamp(_defaults.ReservationTimeoutMinutes, 1, 1440);
    }

    /// <summary>Starts checkout: reserves stock for the configured payment window (default 60 min) without permanently deducting it.</summary>
    public async Task<CheckoutResponseDto> InitiateCheckoutAsync(
        Guid userId,
        InitiateCheckoutRequest request,
        CancellationToken ct = default)
    {
        if (request.Items is null || request.Items.Count == 0)
            throw new ArgumentException("Your cart needs at least one item to checkout.");

        if (!Enum.TryParse<PaymentMethod>(request.PaymentMethod, ignoreCase: true, out var paymentMethod))
            throw new ArgumentException($"Invalid payment method '{request.PaymentMethod}'. Allowed: Boleto, BankDeposit, Pix, CreditCard.");

        // Consolidate duplicate product lines and sort by ProductId to avoid lock-order deadlocks
        var grouped = request.Items
            .GroupBy(i => i.ProductId)
            .Select(g => new { ProductId = g.Key, Quantity = g.Sum(x => x.Quantity) })
            .OrderBy(g => g.ProductId)
            .ToList();

        var timeoutMinutes = await GetReservationTimeoutMinutesAsync(ct);

        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var expiresAt = DateTime.UtcNow.AddMinutes(timeoutMinutes);
            var order = new Order
            {
                OrderNumber = $"SF-{await _orders.NextOrderNumberAsync(token):D4}"
            };

            foreach (var line in grouped)
            {
                if (line.Quantity <= 0)
                    throw new ArgumentException("Item quantity must be greater than zero.");

                var product = await _products.GetByIdForUpdateAsync(line.ProductId, token)
                    ?? throw new KeyNotFoundException($"Product {line.ProductId} not found.");

                product.ReserveStock(line.Quantity, order.Id, expiresAt);
                await _products.UpdateAsync(product, token);

                order.Items.Add(new OrderItem
                {
                    OrderId = order.Id,
                    ProductId = product.Id,
                    ProductName = product.Name,
                    UnitPrice = product.Price,
                    Quantity = line.Quantity
                });
            }

            var instructions = BuildPaymentInstructions(order.OrderNumber, order.TotalAmount, paymentMethod, expiresAt);
            order.InitiateCheckout(userId, paymentMethod, expiresAt, instructions.Reference);

            await _orders.AddAsync(order, token);
            await _uow.SaveChangesAsync(token);

            return new CheckoutResponseDto(OrderDto.From(order), instructions);
        }, ct);
    }

    /// <summary>Confirms payment in the placeholder gateway: permanently deducts reserved stock and fires all completion events.</summary>
    public async Task<OrderDto> ConfirmPaymentAsync(
        Guid orderId,
        Guid actorUserId,
        bool isAdmin,
        ConfirmPaymentRequest? request = null,
        CancellationToken ct = default)
    {
        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var order = await _orders.GetByIdForUpdateAsync(orderId, token)
                ?? throw new KeyNotFoundException($"Order {orderId} not found.");

            if (!isAdmin && order.UserId != actorUserId)
                throw new UnauthorizedAccessException("You do not have permission to confirm payment for this order.");

            if (order.Status != OrderStatus.AwaitingPayment)
                throw new InvalidOperationException($"Order {order.OrderNumber} is not awaiting payment (status: {order.Status}).");

            if (order.IsPaymentExpired)
            {
                await ReleaseOrderReservationAsync(order, "PaymentTimeoutExpired", token);
                order.ExpirePayment();
                await _orders.UpdateAsync(order, token);
                await _uow.SaveChangesAsync(token);
                throw new InvalidOperationException($"Payment window for order {order.OrderNumber} has expired and stock was released.");
            }

            foreach (var item in order.Items.OrderBy(i => i.ProductId))
            {
                var product = await _products.GetByIdForUpdateAsync(item.ProductId, token)
                    ?? throw new KeyNotFoundException($"Product {item.ProductId} not found.");
                product.ConfirmReservedStock(item.Quantity, order.Id);
                await _products.UpdateAsync(product, token);
            }

            order.ConfirmPayment();
            await _orders.UpdateAsync(order, token);
            await _uow.SaveChangesAsync(token);
            return OrderDto.From(order);
        }, ct);
    }

    /// <summary>Cancels a pending checkout and releases all reserved stock immediately.</summary>
    public async Task<OrderDto> CancelCheckoutAsync(
        Guid orderId,
        Guid actorUserId,
        bool isAdmin,
        CancellationToken ct = default)
    {
        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var order = await _orders.GetByIdForUpdateAsync(orderId, token)
                ?? throw new KeyNotFoundException($"Order {orderId} not found.");

            if (!isAdmin && order.UserId != actorUserId)
                throw new UnauthorizedAccessException("You do not have permission to cancel this order.");

            var wasAwaitingPayment = order.Status == OrderStatus.AwaitingPayment;
            order.Cancel();

            if (wasAwaitingPayment)
            {
                await ReleaseOrderReservationAsync(order, "CancelledByCustomer", token);
            }
            else
            {
                foreach (var item in order.Items.OrderBy(i => i.ProductId))
                {
                    var product = await _products.GetByIdForUpdateAsync(item.ProductId, token);
                    if (product is not null)
                    {
                        product.RestoreStock(item.Quantity, order.Id);
                        await _products.UpdateAsync(product, token);
                    }
                }
            }

            await _orders.UpdateAsync(order, token);
            await _uow.SaveChangesAsync(token);
            return OrderDto.From(order);
        }, ct);
    }

    /// <summary>Finds all expired checkout holds using FOR UPDATE SKIP LOCKED, releases their reserved stock, and emits expiration events.</summary>
    public async Task<int> ExpireOverdueReservationsAsync(DateTime? utcNow = null, CancellationToken ct = default)
    {
        var now = utcNow ?? DateTime.UtcNow;

        return await _uow.ExecuteInTransactionAsync(async token =>
        {
            var expiredOrders = await _orders.ListExpiredAwaitingPaymentForUpdateAsync(now, batchSize: 50, token);
            if (expiredOrders.Count == 0) return 0;

            foreach (var order in expiredOrders)
            {
                await ReleaseOrderReservationAsync(order, "PaymentTimeoutExpired", token);
                order.ExpirePayment();
                await _orders.UpdateAsync(order, token);
            }

            await _uow.SaveChangesAsync(token);
            return expiredOrders.Count;
        }, ct);
    }

    public async Task<PagedResult<OrderDto>> ListMyOrdersAsync(
        Guid userId,
        int page = 1,
        int pageSize = 10,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safeSize = Math.Clamp(pageSize, 1, 100);
        var (items, total) = await _orders.ListByUserPagedAsync(userId, safePage, safeSize, ct);
        return PagedResult.Create(items.Select(OrderDto.From).ToList(), safePage, safeSize, total);
    }

    private async Task ReleaseOrderReservationAsync(Order order, string reason, CancellationToken ct)
    {
        foreach (var item in order.Items.OrderBy(i => i.ProductId))
        {
            var product = await _products.GetByIdForUpdateAsync(item.ProductId, ct);
            if (product is not null)
            {
                product.ReleaseReservedStock(item.Quantity, order.Id, reason);
                await _products.UpdateAsync(product, ct);
            }
        }
    }

    public static PaymentInstructionsDto BuildPaymentInstructions(
        string orderNumber,
        decimal totalAmount,
        PaymentMethod method,
        DateTime expiresAtUtc)
    {
        var code = Guid.NewGuid().ToString("N")[..10].ToUpperInvariant();
        return method switch
        {
            PaymentMethod.Pix => new PaymentInstructionsDto(
                Method: "Pix",
                Reference: $"00020126580014BR.GOV.BCB.PIX0114STOCKFLOW{code}5204000053039865802BR5909STOCKFLOW62100506{orderNumber.Replace("-", "")}",
                Title: "PIX Instantâneo (Gateway Placeholder)",
                Instructions: $"Escaneie ou copie o código PIX Copia e Cola abaixo para pagar {totalAmount:F2}. O estoque ficará reservado até o vencimento.",
                ExpiresAtUtc: expiresAtUtc),

            PaymentMethod.Boleto => new PaymentInstructionsDto(
                Method: "Boleto",
                Reference: $"74891.12345 67890.{code[..5]} 10000.{code[5..]} 1 9999{((long)(totalAmount * 100)):D10}",
                Title: "Boleto Bancário (Gateway Placeholder)",
                Instructions: $"Utilize a linha digitável gerada para o pedido {orderNumber}. Confirme no simulador abaixo para disparar os eventos de pagamento.",
                ExpiresAtUtc: expiresAtUtc),

            PaymentMethod.BankDeposit => new PaymentInstructionsDto(
                Method: "BankDeposit",
                Reference: $"DEP-{orderNumber}-{code[..6]}",
                Title: "Depósito / Transferência Bancária (Gateway Placeholder)",
                Instructions: $"Banco 748 (Sicredi) · Ag 0101 · C/C 12345-6 · Favorecido: StockFlow Ltda · Identificador: DEP-{orderNumber}-{code[..6]}.",
                ExpiresAtUtc: expiresAtUtc),

            PaymentMethod.CreditCard => new PaymentInstructionsDto(
                Method: "CreditCard",
                Reference: $"CARD-PREAUTH-{orderNumber}-{code[..6]}",
                Title: "Cartão de Crédito (Gateway Placeholder)",
                Instructions: $"Pré-autorização criada para o pedido {orderNumber}. Informe os dados simulados e confirme para capturar o pagamento e emitir os eventos.",
                ExpiresAtUtc: expiresAtUtc),

            _ => new PaymentInstructionsDto(method.ToString(), code, method.ToString(), "Complete payment before expiration.", expiresAtUtc)
        };
    }
}

/// <summary>Admin-only user role management service.</summary>
public class UserManagementService
{
    private readonly IUserRepository _users;
    private readonly IUnitOfWork _uow;

    public UserManagementService(IUserRepository users, IUnitOfWork uow)
    {
        _users = users;
        _uow = uow;
    }

    public async Task<List<UserAdminDto>> ListUsersAsync(CancellationToken ct = default)
    {
        var users = await _users.ListAllAsync(ct);
        return users.Select(UserAdminDto.From).ToList();
    }

    public async Task<UserAdminDto> UpdateRoleAsync(
        Guid targetUserId,
        string newRole,
        string actorUsername,
        CancellationToken ct = default)
    {
        var normalizedRole = newRole?.Trim() ?? string.Empty;
        if (normalizedRole is not ("Admin" or "Customer"))
            throw new ArgumentException("Role must be 'Admin' or 'Customer'.");

        var user = await _users.GetByIdAsync(targetUserId, ct)
            ?? throw new KeyNotFoundException($"User {targetUserId} not found.");

        if (user.Role == "Admin" && normalizedRole != "Admin")
        {
            var adminCount = await _users.CountByRoleAsync("Admin", ct);
            if (adminCount <= 1)
                throw new InvalidOperationException("Cannot demote the last remaining administrator.");
        }

        user.ChangeRole(normalizedRole, actorUsername);
        await _users.UpdateAsync(user, ct);
        await _uow.SaveChangesAsync(ct);
        return UserAdminDto.From(user);
    }
}

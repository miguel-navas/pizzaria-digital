using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Loyalty;
using Pizzaria.Bff.Push;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Endpoints da Sprint S5 (US-701/US-702/US-703/US-704/US-801/US-802/US-901/US-902).
/// - GET /api/orders/{id}/timeline — US-701; dono ou admin da loja.
/// - POST /api/orders/{id}/delivery/events — US-702; admin da loja.
/// - GET /api/orders/{id}/notifications — US-704; dono ou admin da loja.
/// - GET /api/push/vapid-public-key — US-703; público.
/// - POST/DELETE /api/push/subscriptions — US-703; autenticado.
/// - GET /api/push/deliveries — US-703; próprio usuário.
/// - POST /api/checkout/coupons/validate — US-802; autenticado.
/// - GET /api/loyalty/me e /api/loyalty/statement — US-902; autenticado.
/// - POST/GET /api/admin/coupons e POST /api/admin/coupons/{id}/deactivate
///   — US-802; qualquer admin (cupom é da rede, sem loja).
///
/// Identidade: só usuário real (Guid na claim NameIdentifier). A identidade
/// demo S0 ("demo-...") não é Guid e recebe 404 user_not_found nos endpoints
/// de dono — exceto nos de admin, onde vale como NetworkAdmin (AdminAuth).
/// </summary>
public static class Sprint5Endpoints
{
    public record TimelineEventDto(string Status, DateTimeOffset At, string Label);
    public record TimelineDto(
        Guid OrderId, string Number, string Status, string Fulfillment,
        int EtaMinutes, string EtaLabel, string? TrackingCode, string? Partner,
        List<TimelineEventDto> Timeline);
    public record DeliveryEventRequest(string? Event, string? ProofType, string? ProofDetail);
    public record NotificationDto(Guid Id, string Channel, string Kind, string Recipient, string Content, DateTimeOffset SentAt);
    public record PushSubscriptionRequest(string? Endpoint, string? P256dh, string? Auth);
    public record PushDeliveryDto(Guid Id, Guid OrderId, string Status, string Title, string Body, DateTimeOffset SentAt);
    public record CouponValidateRequest(string? Code);
    public record CouponRequest(
        string? Code, string? DiscountType, decimal? DiscountValue,
        DateTimeOffset? ValidFrom, DateTimeOffset? ValidTo, int? MaxUses, int? MaxUsesPerCpf, bool? Active);
    public record CouponDto(
        Guid Id, string Code, string DiscountType, decimal DiscountValue,
        DateTimeOffset ValidFrom, DateTimeOffset ValidTo, int? MaxUses, int? MaxUsesPerCpf,
        bool Active, DateTimeOffset CreatedAt);
    public record LoyaltyStampDto(string OrderNumber, DateTimeOffset EarnedAt);
    public record LoyaltyStatementDto(Guid OrderId, string OrderNumber, DateTimeOffset EarnedAt, string Source);

    private static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static IResult OpError(OrderOperationError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        403 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 403),
        502 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 502),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };

    private static CouponDto ToCouponDto(Coupon c) => new(
        c.Id, c.Code, c.DiscountType, c.DiscountValue, c.ValidFrom, c.ValidTo,
        c.MaxUses, c.MaxUsesPerCpf, c.Active, c.CreatedAt);

    /// <summary>Dono do pedido ou admin da loja dele (os demais → 404, sem vazar existência).</summary>
    private static async Task<(Order? Order, IResult? Error)> LoadOrderForOwnerOrAdminAsync(
        Guid orderId, ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var actor = await AdminAuth.ResolveActorAsync(user, db, ct);
        if (actor is null)
            return (null, Results.NotFound(new { error = "user_not_found" }));
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return (null, Results.NotFound(new { error = "order_not_found" }));
        var userId = CurrentUserId(user);
        var isOwner = userId is not null && order.UserId == userId.Value;
        var isStoreAdmin = actor.IsAdmin && actor.CanManageStore(order.StoreId);
        if (!isOwner && !isStoreAdmin)
            return (null, Results.NotFound(new { error = "order_not_found" }));
        return (order, null);
    }

    public static void MapSprint5Endpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // --- US-701: linha do tempo do pedido ---
        api.MapGet("/orders/{id:guid}/timeline", async (Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var (order, error) = await LoadOrderForOwnerOrAdminAsync(id, user, db, ct);
            if (error is not null || order is null) return error!;
            var events = await db.OrderEvents.AsNoTracking()
                .Where(e => e.OrderId == id)
                .OrderBy(e => e.At)
                .ToListAsync(ct);
            var dispatch = await db.Dispatches.AsNoTracking()
                .FirstOrDefaultAsync(d => d.OrderId == id, ct);
            return Results.Ok(new TimelineDto(
                order.Id, order.Number, order.Status, order.Fulfillment,
                order.EtaMinutes, order.EtaLabel,
                dispatch?.TrackingCode, dispatch?.Partner,
                events.Select(e => new TimelineEventDto(e.Status, e.At, OrderStatusLabels.LabelFor(e.Status))).ToList()));
        });

        // --- US-702: eventos do parceiro de entrega ---
        api.MapPost("/orders/{id:guid}/delivery/events", async (
            Guid id, DeliveryEventRequest req, ClaimsPrincipal user, AppDbContext db,
            OrderOperationsService svc, CancellationToken ct) =>
        {
            var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
            if (order is null) return Results.NotFound(new { error = "order_not_found" });
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, order.StoreId, ct);
            if (error is not null) return error;
            var (updated, dispatch, events, opError) = await svc.RecordDeliveryEventAsync(
                id, order.StoreId, req.Event ?? "", req.ProofType, req.ProofDetail, ct);
            if (opError is not null) return OpError(opError);
            return Results.Ok(new
            {
                order = CheckoutEndpoints.ToOrderDto(updated!, includePickupCode: true),
                dispatch = new
                {
                    dispatch!.Partner,
                    dispatch.TrackingCode,
                    dispatch.Status,
                    dispatch.DeliveredAt,
                    dispatch.ProofType,
                    dispatch.ProofDetail,
                },
                events = events!.Select(e => new OrderOperationsEndpoints.DeliveryEventDto(
                    e.Event, e.At, e.ProofType, e.ProofDetail)).ToList(),
            });
        });

        // --- US-704: logs de notificação do pedido ---
        api.MapGet("/orders/{id:guid}/notifications", async (Guid id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var (order, error) = await LoadOrderForOwnerOrAdminAsync(id, user, db, ct);
            if (error is not null || order is null) return error!;
            var logs = await db.NotificationLogs.AsNoTracking()
                .Where(l => l.OrderId == order.Id)
                .OrderBy(l => l.SentAt)
                .ToListAsync(ct);
            return Results.Ok(logs.Select(l => new NotificationDto(
                l.Id, l.Channel, l.Kind, l.Recipient, l.Content, l.SentAt)).ToList());
        });

        // --- US-703: Web Push (dev) ---
        app.MapGet("/api/push/vapid-public-key", (VapidKeys keys) =>
            Results.Ok(new { publicKey = keys.PublicKey }));

        api.MapPost("/push/subscriptions", async (PushSubscriptionRequest req, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(req.Endpoint) || string.IsNullOrWhiteSpace(req.P256dh) || string.IsNullOrWhiteSpace(req.Auth))
                return Results.BadRequest(new { error = "invalid_request", detail = "endpoint, p256dh e auth são obrigatórios." });
            var endpoint = req.Endpoint.Trim();
            var existing = await db.PushSubscriptions
                .FirstOrDefaultAsync(s => s.UserId == userId.Value && s.Endpoint == endpoint, ct);
            if (existing is null)
            {
                existing = new PushSubscription
                {
                    UserId = userId.Value,
                    Endpoint = endpoint,
                    P256dh = req.P256dh.Trim(),
                    Auth = req.Auth.Trim(),
                };
                db.PushSubscriptions.Add(existing);
            }
            else
            {
                existing.P256dh = req.P256dh.Trim();
                existing.Auth = req.Auth.Trim();
            }
            await db.SaveChangesAsync(ct);
            return Results.Created($"/api/push/subscriptions/{existing.Id}",
                new { id = existing.Id, endpoint = existing.Endpoint });
        });

        // DELETE com o endpoint na query string (?endpoint=...) — DELETE não
        // recebe corpo inferido pelo minimal API (exige [FromBody] explícito).
        api.MapDelete("/push/subscriptions", async (string? endpoint, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(endpoint))
                return Results.BadRequest(new { error = "invalid_request", detail = "endpoint é obrigatório (query ?endpoint=...)." });
            var existing = await db.PushSubscriptions
                .FirstOrDefaultAsync(s => s.UserId == userId.Value && s.Endpoint == endpoint.Trim(), ct);
            if (existing is null) return Results.NotFound(new { error = "subscription_not_found" });
            db.PushSubscriptions.Remove(existing);
            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        api.MapGet("/push/deliveries", async (ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var list = await db.PushDeliveries.AsNoTracking()
                .Where(d => d.UserId == userId.Value)
                .OrderByDescending(d => d.SentAt)
                .ToListAsync(ct);
            return Results.Ok(list.Select(d => new PushDeliveryDto(
                d.Id, d.OrderId, d.Status, d.Title, d.Body, d.SentAt)).ToList());
        });

        // --- US-802: validar cupom ---
        api.MapPost("/checkout/coupons/validate", async (CouponValidateRequest req, ClaimsPrincipal user, CouponService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(req.Code))
                return Results.BadRequest(new { error = "invalid_request", detail = "code é obrigatório." });
            var (coupon, reason) = await svc.ValidateAsync(req.Code, userId.Value, ct);
            if (coupon is null)
                return Results.Ok(new { valid = false, code = CouponService.NormalizeCode(req.Code), reason });
            return Results.Ok(new
            {
                valid = true,
                code = coupon.Code,
                discountType = coupon.DiscountType,
                discountValue = coupon.DiscountValue,
            });
        });

        // --- US-901/US-902: fidelidade ---
        // S6 (US-903): o progresso conta só os selos DISPONÍVEIS (não
        // resgatados) — depois do resgate, o progresso volta a 0/10 rumo à
        // próxima cortesia. O extrato (/statement) continua histórico (todos).
        api.MapGet("/loyalty/me", async (ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var stamps = await db.LoyaltyStamps.AsNoTracking()
                .Where(s => s.UserId == userId.Value && s.RedeemedAt == null)
                .OrderBy(s => s.EarnedAt)
                .ToListAsync(ct);
            var numbers = await db.Orders.AsNoTracking()
                .Where(o => stamps.Select(s => s.OrderId).Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, o => o.Number, ct);
            var count = stamps.Count;
            return Results.Ok(new
            {
                stamps = count,
                goal = LoyaltyService.Goal,
                remaining = Math.Max(0, LoyaltyService.Goal - count),
                progressLabel = $"{count}/{LoyaltyService.Goal}",
                stampsList = stamps.Select(s => new LoyaltyStampDto(
                    numbers.TryGetValue(s.OrderId, out var n) ? n : "?",
                    s.EarnedAt)).ToList(),
            });
        });

        api.MapGet("/loyalty/statement", async (ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var stamps = await db.LoyaltyStamps.AsNoTracking()
                .Where(s => s.UserId == userId.Value)
                .OrderByDescending(s => s.EarnedAt)
                .ToListAsync(ct);
            var numbers = await db.Orders.AsNoTracking()
                .Where(o => stamps.Select(s => s.OrderId).Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, o => o.Number, ct);
            return Results.Ok(new
            {
                stamps = stamps.Select(s => new LoyaltyStatementDto(
                    s.OrderId,
                    numbers.TryGetValue(s.OrderId, out var n) ? n : "?",
                    s.EarnedAt, s.Source)).ToList(),
                total = stamps.Count,
            });
        });

        // --- US-802: admin de cupons (rede toda, sem loja) ---
        var coupons = app.MapGroup("/api/admin/coupons").RequireAuthorization();

        coupons.MapGet("/", async (ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireAdminAsync(user, db, ct);
            if (error is not null) return error;
            var list = await svc.ListCouponsAsync(ct);
            return Results.Ok(list.Select(ToCouponDto).ToList());
        });

        coupons.MapPost("/", async (CouponRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireAdminAsync(user, db, ct);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(req.Code) || req.DiscountType is null || req.DiscountValue is null
                || req.ValidFrom is null || req.ValidTo is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "code, discountType, discountValue, validFrom e validTo são obrigatórios." });
            var (coupon, adminError) = await svc.CreateCouponAsync(
                req.Code, req.DiscountType, req.DiscountValue.Value, req.ValidFrom.Value, req.ValidTo.Value,
                req.MaxUses, req.MaxUsesPerCpf, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Created($"/api/admin/coupons/{coupon!.Id}", ToCouponDto(coupon));
        });

        coupons.MapPost("/{id:guid}/deactivate", async (Guid id, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireAdminAsync(user, db, ct);
            if (error is not null) return error;
            var (coupon, adminError) = await svc.DeactivateCouponAsync(id, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Ok(ToCouponDto(coupon!));
        });
    }
}

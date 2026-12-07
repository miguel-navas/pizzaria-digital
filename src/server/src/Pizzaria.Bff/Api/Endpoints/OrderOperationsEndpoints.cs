using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Cancelamento e consulta da entrega (S4 — US-505 e US-602).
/// - POST /api/orders/{id}/cancel — JWT; cliente dono ou admin. Regra por
///   status em OrderOperationsService (cliente: awaiting_payment/confirmed;
///   admin: + preparing e ready/out_for_delivery com justificativa).
///   Pedido pago online → estorno integral (fake em dev) e status "refunded".
/// - GET /api/orders/{id}/delivery — JWT; cliente dono ou admin da loja do
///   pedido. Sem acionamento (pedido ainda não ficou ready) → 404
///   delivery_not_found.
/// </summary>
public static class OrderOperationsEndpoints
{
    public record CancelRequest(string? Reason);
    public record RefundDto(Guid Id, string Method, decimal Amount, string Status, string? ProviderRefundId);
    public record CancelResponse(CheckoutEndpoints.OrderDto Order, RefundDto? Refund);
    /// <summary>Evento do parceiro (S5, US-702): "collected" | "delivered".</summary>
    public record DeliveryEventDto(string Event, DateTimeOffset At, string? ProofType, string? ProofDetail);
    /// <summary>
    /// Acionamento da entrega (S4, US-602; S5, US-702: inclui os eventos do
    /// parceiro e a prova de entrega).
    /// </summary>
    public record DispatchDto(
        Guid OrderId, string Partner, string TrackingCode, string Status,
        DateTimeOffset RequestedAt, DateTimeOffset UpdatedAt,
        DateTimeOffset? DeliveredAt = null, string? ProofType = null, string? ProofDetail = null,
        List<DeliveryEventDto>? Events = null);

    private static IResult OpError(OrderOperationError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        403 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 403),
        502 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 502),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };

    public static void MapOrderOperationsEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        api.MapPost("/orders/{id:guid}/cancel", async (
            Guid id, CancelRequest? req, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var actor = await AdminAuth.ResolveActorAsync(user, db, ct);
            if (actor is null) return Results.NotFound(new { error = "user_not_found" });
            var userId = AdminAuth.CurrentUserId(user);
            // O dono cancela os próprios pedidos; o admin cancela qualquer
            // pedido da loja que gerencia (a regra por status vive no serviço).
            // Quem não é nem dono nem admin recebe 404 (sem vazar existência).
            var (order, refund, error) = await CancelWithOwnershipAsync(id, userId, actor, req?.Reason, db, svc, ct);
            if (error is not null) return OpError(error);
            return Results.Ok(new CancelResponse(
                CheckoutEndpoints.ToOrderDto(order!, includePickupCode: true),
                refund is null ? null : new RefundDto(refund.Id, refund.Method, refund.Amount, refund.Status, refund.ProviderRefundId)));
        });

        api.MapGet("/orders/{id:guid}/delivery", async (
            Guid id, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var actor = await AdminAuth.ResolveActorAsync(user, db, ct);
            if (actor is null) return Results.NotFound(new { error = "user_not_found" });
            var userId = AdminAuth.CurrentUserId(user);
            var dispatch = await svc.GetDispatchAsync(id, ct);
            if (dispatch is null) return Results.NotFound(new { error = "delivery_not_found", detail = "Este pedido ainda não foi acionado para entrega (só após ficar ready)." });
            // Dono ou admin da loja do pedido; os demais recebem 404 (sem vazar existência).
            var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == id, ct);
            if (order is null) return Results.NotFound(new { error = "delivery_not_found" });
            var isOwner = userId is not null && order.UserId == userId.Value;
            var isStoreAdmin = actor.IsAdmin && actor.CanManageStore(order.StoreId);
            if (!isOwner && !isStoreAdmin) return Results.NotFound(new { error = "delivery_not_found" });
            var events = await svc.DeliveryEventsAsync(id, ct);
            return Results.Ok(new DispatchDto(
                dispatch.OrderId, dispatch.Partner, dispatch.TrackingCode, dispatch.Status,
                dispatch.RequestedAt, dispatch.UpdatedAt,
                dispatch.DeliveredAt, dispatch.ProofType, dispatch.ProofDetail,
                events.Select(e => new DeliveryEventDto(e.Event, e.At, e.ProofType, e.ProofDetail)).ToList()));
        });
    }

    private static async Task<(Order? Order, Refund? Refund, OrderOperationError? Error)> CancelWithOwnershipAsync(
        Guid orderId, Guid? userId, Actor actor, string? reason, AppDbContext db,
        OrderOperationsService svc, CancellationToken ct)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId, ct);
        if (order is null)
            return (null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado."));
        var isOwner = userId is not null && order.UserId == userId.Value;
        var isStoreAdmin = actor.IsAdmin && actor.CanManageStore(order.StoreId);
        if (!isOwner && !isStoreAdmin)
            return (null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado."));
        return await svc.CancelAsync(orderId, actor.UserId, isStoreAdmin, reason, ct);
    }
}

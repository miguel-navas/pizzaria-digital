using System.Security.Claims;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// KDS da cozinha por loja (S4, US-1001). Tudo sob /api/stores/{id}/kds,
/// só admin da loja (StoreAdmin da própria loja ou NetworkAdmin).
/// - GET /queue — fila confirmed/preparing/ready, ordenada por tempo (mais
///   antiga primeiro), com itens, horário e tempo decorrido (elapsedMinutes).
/// - POST /orders/{orderId}/accept — confirmed → preparing.
/// - POST /orders/{orderId}/reject {reason} — confirmed → cancelled (se já
///   pago, estorna via fake — mesmo caminho do cancelamento US-505).
/// - POST /orders/{orderId}/advance — preparing → ready (entrega: aciona o
///   parceiro US-602; retirada: pronto p/ retirar) e ready → out_for_delivery.
/// - POST /orders/{orderId}/confirm-pickup {code} — retirada: ready → picked_up.
/// - GET /orders/{orderId} — detalhe (inclui pickupCode p/ retirada).
/// - GET /orders/{orderId}/ticket — comanda imprimível (DADOS p/ impressão;
///   NÃO existe impressora real — o front imprime/exibe a comanda).
/// </summary>
public static class KdsEndpoints
{
    public record KdsOrderDto(
        Guid OrderId, string Number, string Status, string Fulfillment,
        decimal Total, DateTimeOffset CreatedAt, int ElapsedMinutes,
        string? AddressSnapshot, string? PickupCode,
        List<CheckoutEndpoints.OrderItemDto> Items, string PaymentMethod, string PaymentStatus);
    public record RejectRequest(string? Reason);
    public record ConfirmPickupRequest(string? Code);
    public record TicketDto(
        string Number, string StoreId, string Status, string Fulfillment,
        DateTimeOffset CreatedAt, int ElapsedMinutes, string? AddressSnapshot,
        string? PickupCode, List<CheckoutEndpoints.OrderItemDto> Items, decimal Total, string PaymentMethod);

    private static IResult OpError(OrderOperationError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        403 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 403),
        502 => Results.Json(new { error = e.Code, detail = e.Detail }, statusCode: 502),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };

    private static KdsOrderDto ToKdsDto(Order o) => new(
        o.Id, o.Number, o.Status, o.Fulfillment, o.Total, o.CreatedAt,
        (int)Math.Max(0, (DateTimeOffset.UtcNow - o.CreatedAt).TotalMinutes),
        o.AddressSnapshot, o.Fulfillment == "pickup" ? o.PickupCode : null,
        o.Items.OrderBy(i => i.Description).Select(i =>
            new CheckoutEndpoints.OrderItemDto(i.CartItemId, i.Description, i.Quantity, i.UnitPrice, i.UnitPrice * i.Quantity)).ToList(),
        o.Payment?.Method ?? "", o.Payment?.Status ?? "");

    public static void MapKdsEndpoints(this WebApplication app)
    {
        var kds = app.MapGroup("/api/stores/{id}/kds").RequireAuthorization();

        kds.MapGet("/queue", async (string id, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var queue = await svc.KdsQueueAsync(id, ct);
            return Results.Ok(queue.Select(ToKdsDto).ToList());
        });

        kds.MapGet("/orders/{orderId:guid}", async (string id, Guid orderId, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var order = await svc.GetOrderForStoreAsync(orderId, id, ct);
            return order is null
                ? Results.NotFound(new { error = "order_not_found" })
                : Results.Ok(ToKdsDto(order));
        });

        kds.MapPost("/orders/{orderId:guid}/accept", async (string id, Guid orderId, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (order, opError) = await svc.AcceptAsync(orderId, id, ct);
            return opError is not null ? OpError(opError) : Results.Ok(ToKdsDto(order!));
        });

        kds.MapPost("/orders/{orderId:guid}/reject", async (string id, Guid orderId, RejectRequest? req, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (actor, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (order, _, opError) = await svc.RejectAsync(orderId, id, actor!.UserId, req?.Reason, ct);
            return opError is not null ? OpError(opError) : Results.Ok(ToKdsDto(order!));
        });

        kds.MapPost("/orders/{orderId:guid}/advance", async (string id, Guid orderId, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (order, dispatch, opError) = await svc.AdvanceAsync(orderId, id, ct);
            if (opError is not null) return OpError(opError);
            return Results.Ok(new
            {
                order = ToKdsDto(order!),
                dispatch = dispatch is null ? null : new
                {
                    dispatch.Partner,
                    dispatch.TrackingCode,
                    dispatch.Status,
                },
            });
        });

        kds.MapPost("/orders/{orderId:guid}/confirm-pickup", async (string id, Guid orderId, ConfirmPickupRequest? req, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (order, opError) = await svc.ConfirmPickupAsync(orderId, id, req?.Code, ct);
            return opError is not null ? OpError(opError) : Results.Ok(ToKdsDto(order!));
        });

        kds.MapGet("/orders/{orderId:guid}/ticket", async (string id, Guid orderId, ClaimsPrincipal user, AppDbContext db, OrderOperationsService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var order = await svc.GetOrderForStoreAsync(orderId, id, ct);
            if (order is null) return Results.NotFound(new { error = "order_not_found" });
            return Results.Ok(new TicketDto(
                order.Number, order.StoreId, order.Status, order.Fulfillment, order.CreatedAt,
                (int)Math.Max(0, (DateTimeOffset.UtcNow - order.CreatedAt).TotalMinutes),
                order.AddressSnapshot, order.Fulfillment == "pickup" ? order.PickupCode : null,
                order.Items.OrderBy(i => i.Description).Select(i =>
                    new CheckoutEndpoints.OrderItemDto(i.CartItemId, i.Description, i.Quantity, i.UnitPrice, i.UnitPrice * i.Quantity)).ToList(),
                order.Total, order.Payment?.Method ?? ""));
        });
    }
}

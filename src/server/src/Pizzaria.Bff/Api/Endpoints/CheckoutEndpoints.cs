using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Pizzaria.Bff.Checkout;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Checkout e pedidos (S3 — US-402/US-501–US-504).
/// - POST /api/checkout/preview — JWT; 200 sempre (mesmo bloqueado) com
///   blocked[] + canCheckout:false; o front bloqueia, o create recusa.
/// - POST /api/checkout/orders — JWT; 201 com o pedido; bloqueado → 400 com
///   os mesmos códigos do preview; carrinho vazio → 400.
/// - GET /api/orders — JWT; lista dos meus pedidos (resumo).
/// - GET /api/orders/{id} — JWT, só o dono; pedido completo + itens + pagamento.
/// - POST /api/payments/mercadopago/webhook — PÚBLICO; assinatura HMAC-SHA256
///   (x-signature "ts=...,v1=...") com MercadoPago:WebhookSecret; inválida →
///   401; payload inválido → 400; idempotente por payment id; aprovado de
///   pedido awaiting_payment → confirmed + OrderPaid no outbox.
/// - Só o webhook (ou o pagamento na entrega/retirada) confirma o pedido —
///   nunca aceitar confirmação vinda do front (não existe endpoint p/ isso).
///
/// Identidade: só usuário real (Guid na claim NameIdentifier). A identidade
/// demo S0 ("demo-...") não é Guid e recebe 404 user_not_found — mesmo
/// comportamento de /api/account/me e do carrinho.
/// </summary>
public static class CheckoutEndpoints
{
    // --- Requests ---
    public record CheckoutRequestDto(
        string? Fulfillment, Guid? AddressId, string? PaymentMethod, decimal? ChangeFor, string? CardToken,
        string? CouponCode = null, bool RedeemLoyalty = false);

    // --- Responses (contrato S3 — o front implementa contra isto; campos S5/S6 são ADITIVOS) ---
    public record PreviewItemDto(Guid CartItemId, string Description, int Quantity, decimal UnitPrice, decimal Total);
    public record BlockDto(string Code, string Detail);
    /// <summary>Um desconto aplicado (S5, US-801/US-802; S6, US-903: kind "loyalty").</summary>
    public record DiscountDto(string Kind, string Name, string? Code, decimal Amount);
    /// <summary>Info do resgate de fidelidade no preview (S6, US-903).</summary>
    public record LoyaltyRedemptionDto(int StampsUsed, string FlavorId, string FlavorName, string StoreId);
    public record PreviewDto(
        string StoreId, List<PreviewItemDto> Items, decimal Subtotal, decimal DeliveryFee, decimal Total,
        decimal MinOrder, bool MinOrderMet, int EtaMinutes, string EtaLabel, List<BlockDto> Blocked, bool CanCheckout,
        decimal PromotionDiscount = 0m, decimal CouponDiscount = 0m, decimal DiscountTotal = 0m,
        List<DiscountDto>? Discounts = null, decimal LoyaltyDiscount = 0m,
        LoyaltyRedemptionDto? LoyaltyRedemption = null);

    public record PaymentDto(
        string Method, string Status, string? PaymentId,
        string? PixQrCode, string? PixCopyPaste, DateTimeOffset? PixExpiresAt, decimal? ChangeFor, string? CardLastFour);

    public record OrderItemDto(Guid CartItemId, string Description, int Quantity, decimal UnitPrice, decimal Total);
    public record OrderDto(
        Guid OrderId, string Number, string Status, string StoreId, string Fulfillment,
        decimal Subtotal, decimal DeliveryFee, decimal Total, int EtaMinutes, string EtaLabel,
        string? AddressSnapshot, DateTimeOffset CreatedAt, List<OrderItemDto> Items, PaymentDto Payment,
        string? PickupCode = null,
        decimal PromotionDiscount = 0m, decimal CouponDiscount = 0m, decimal DiscountTotal = 0m,
        List<DiscountDto>? Discounts = null, string? CouponCode = null, Guid? PromotionId = null,
        decimal LoyaltyDiscount = 0m, Guid? LoyaltyRedemptionId = null);
    public record OrderSummaryDto(
        Guid OrderId, string Number, string Status, string StoreId, string Fulfillment,
        decimal Total, int EtaMinutes, string PaymentMethod, string PaymentStatus, DateTimeOffset CreatedAt);

    private static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static CheckoutRequest ToDomain(CheckoutRequestDto r) => new(
        r.Fulfillment, r.AddressId, r.PaymentMethod, r.ChangeFor, r.CardToken, r.CouponCode, r.RedeemLoyalty);

    private static PreviewDto ToPreviewDto(CheckoutPreview p) => new(
        p.StoreId,
        p.Items.Select(i => new PreviewItemDto(i.CartItemId, i.Description, i.Quantity, i.UnitPrice, i.Total)).ToList(),
        p.Subtotal, p.DeliveryFee, p.Total, p.MinOrder, p.MinOrderMet, p.EtaMinutes, p.EtaLabel,
        p.Blocked.Select(b => new BlockDto(b.Code, b.Detail)).ToList(), p.CanCheckout,
        p.PromotionDiscount, p.CouponDiscount, p.DiscountTotal,
        (p.Discounts ?? []).Select(d => new DiscountDto(d.Kind, d.Name, d.Code, d.Amount)).ToList(),
        p.LoyaltyDiscount,
        p.LoyaltyRedemption is null
            ? null
            : new LoyaltyRedemptionDto(
                p.LoyaltyRedemption.StampsUsed, p.LoyaltyRedemption.FlavorId,
                p.LoyaltyRedemption.FlavorName, p.LoyaltyRedemption.StoreId));

    private static PaymentDto ToPaymentDto(Payment p) => new(
        p.Method, p.Status, p.MercadoPagoPaymentId,
        p.PixQrCode, p.PixCopyPaste, p.PixExpiresAt, p.ChangeFor, p.CardLastFour);

    /// <summary>
    /// DTO do pedido. PickupCode (S4, US-603) SÓ vai quando includePickupCode:
    /// detalhe do dono e telas de atendente/KDS. A lista de pedidos nunca traz
    /// o código (qualquer um com o token veria todos os códigos).
    /// Descontos (S5, US-801/US-802; S6, US-903): lidos do snapshot JSON do
    /// pedido (DiscountsJson); pedidos antigos (sem snapshot) derivam a lista
    /// dos campos escalares. discountTotal = promotionDiscount + couponDiscount
    /// + loyaltyDiscount (frete grátis NÃO soma aqui — o DeliveryFee já vem zerado).
    /// </summary>
    internal static OrderDto ToOrderDto(Order o, bool includePickupCode = false) => new(
        o.Id, o.Number, o.Status, o.StoreId, o.Fulfillment,
        o.Subtotal, o.DeliveryFee, o.Total, o.EtaMinutes, o.EtaLabel,
        o.AddressSnapshot, o.CreatedAt,
        o.Items.OrderBy(i => i.Description).Select(i =>
            new OrderItemDto(i.CartItemId, i.Description, i.Quantity, i.UnitPrice, i.UnitPrice * i.Quantity)).ToList(),
        o.Payment is null
            ? new PaymentDto("", "pending", null, null, null, null, null, null)
            : ToPaymentDto(o.Payment),
        includePickupCode ? o.PickupCode : null,
        o.PromotionDiscount, o.CouponDiscount, o.PromotionDiscount + o.CouponDiscount + o.LoyaltyDiscount,
        ReadDiscounts(o), o.CouponCode, o.PromotionId, o.LoyaltyDiscount, o.LoyaltyRedemptionId);

    private static List<DiscountDto> ReadDiscounts(Order o)
    {
        if (!string.IsNullOrWhiteSpace(o.DiscountsJson))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<List<DiscountDto>>(o.DiscountsJson,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (parsed is not null)
                {
                    // Pedido resgatado sem o snapshot de fidelidade (dado antigo):
                    // completa a partir do escalar.
                    if (o.LoyaltyDiscount > 0 && parsed.All(d => d.Kind != "loyalty"))
                        parsed.Add(new DiscountDto("loyalty", "Pizza grátis (fidelidade)", null, o.LoyaltyDiscount));
                    return parsed;
                }
            }
            catch (JsonException)
            {
                // Snapshot corrompido: cai p/ a derivação dos escalares.
            }
        }
        var discounts = new List<DiscountDto>();
        if (o.PromotionDiscount > 0)
            discounts.Add(new DiscountDto("promotion", "Promoção automática", null, o.PromotionDiscount));
        if (o.CouponCode is not null)
            discounts.Add(new DiscountDto("coupon", o.CouponCode, o.CouponCode, o.CouponDiscount));
        if (o.LoyaltyDiscount > 0)
            discounts.Add(new DiscountDto("loyalty", "Pizza grátis (fidelidade)", null, o.LoyaltyDiscount));
        return discounts;
    }

    private static IResult CheckoutError(CheckoutService.CheckoutError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        _ => Results.BadRequest(new
        {
            error = e.Code,
            detail = e.Detail,
            blocked = (e.Blocked ?? []).Select(b => new BlockDto(b.Code, b.Detail)),
        }),
    };

    public static void MapCheckoutEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // POST /api/checkout/preview — 200 mesmo bloqueado (canCheckout:false).
        api.MapPost("/checkout/preview", async (CheckoutRequestDto req, ClaimsPrincipal user, CheckoutService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var (preview, error) = await svc.PreviewAsync(userId.Value, ToDomain(req), ct);
            if (error is not null) return CheckoutError(error);
            return Results.Ok(ToPreviewDto(preview!));
        });

        // POST /api/checkout/orders — 201; bloqueado → 400 (mesmos códigos); vazio → 400.
        api.MapPost("/checkout/orders", async (CheckoutRequestDto req, ClaimsPrincipal user, CheckoutService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var (order, error) = await svc.CreateOrderAsync(userId.Value, ToDomain(req), ct);
            if (error is not null) return CheckoutError(error);
            return Results.Created($"/api/orders/{order!.Id}", ToOrderDto(order));
        });

        // GET /api/orders — meus pedidos (resumo, mais recentes primeiro).
        api.MapGet("/orders", async (ClaimsPrincipal user, CheckoutService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var orders = await svc.ListOrdersAsync(userId.Value, ct);
            return Results.Ok(orders.Select(o => new OrderSummaryDto(
                o.Id, o.Number, o.Status, o.StoreId, o.Fulfillment, o.Total, o.EtaMinutes,
                o.Payment?.Method ?? "", o.Payment?.Status ?? "", o.CreatedAt)).ToList());
        });

        // GET /api/orders/{id} — só o dono (outro usuário → 404, não vaza existência).
        api.MapGet("/orders/{id:guid}", async (Guid id, ClaimsPrincipal user, CheckoutService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var order = await svc.GetOrderAsync(userId.Value, id, ct);
            return order is null
                ? Results.NotFound(new { error = "order_not_found" })
                : Results.Ok(ToOrderDto(order, includePickupCode: true));
        });
    }

    public static void MapMercadoPagoWebhook(this WebApplication app)
    {
        // POST /api/payments/mercadopago/webhook — PÚBLICO (o Mercado Pago
        // chama sem JWT). A autenticação é a assinatura HMAC-SHA256.
        app.MapPost("/api/payments/mercadopago/webhook", async (
            HttpRequest request, CheckoutService svc, IOptions<MercadoPagoOptions> options, ILogger<Program> logger, CancellationToken ct) =>
        {
            var signature = request.Headers.TryGetValue("x-signature", out var sig) ? sig.ToString() : null;
            var requestId = request.Headers.TryGetValue("x-request-id", out var rid) ? rid.ToString() : null;

            JsonElement payload;
            try
            {
                payload = await request.ReadFromJsonAsync<JsonElement>(ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Webhook MP: corpo inválido (não é JSON)");
                return Results.BadRequest(new { error = "invalid_payload", detail = "Corpo deve ser JSON." });
            }

            // data.id é o payment id; sem ele não há o que verificar nem processar.
            var dataId = payload.TryGetProperty("data", out var data)
                && data.TryGetProperty("id", out var idProp)
                ? idProp.ValueKind == JsonValueKind.Number
                    ? idProp.GetRawText()
                    : idProp.GetString()
                : null;
            if (string.IsNullOrWhiteSpace(dataId))
                return Results.BadRequest(new { error = "invalid_payload", detail = "data.id é obrigatório." });

            if (!MercadoPagoSignature.Verify(options.Value.WebhookSecret, signature, requestId, dataId))
            {
                logger.LogWarning("Webhook MP: assinatura inválida p/ payment {PaymentId}", dataId);
                return Results.Unauthorized();
            }

            // Só notificações de pagamento movem pedido; outros tipos → 200 ignorado.
            var type = payload.TryGetProperty("type", out var t) ? t.GetString() : null;
            if (type is not null && !string.Equals(type, "payment", StringComparison.OrdinalIgnoreCase))
                return Results.Ok(new { status = "ignored", type });

            var (result, _) = await svc.ProcessPaymentNotificationAsync(dataId, ct);
            return Results.Ok(new { status = result, paymentId = dataId });
        });
    }
}

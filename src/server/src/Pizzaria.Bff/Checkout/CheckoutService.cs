using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Delivery;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Checkout;

/// <summary>Entrada do checkout (preview e create — mesmo body, + cardToken no create).</summary>
public sealed record CheckoutRequest(
    string? Fulfillment,
    Guid? AddressId,
    string? PaymentMethod,
    decimal? ChangeFor,
    string? CardToken);

/// <summary>Um bloqueio do checkout (contrato S3): código estável + detalhe legível.</summary>
public sealed record CheckoutBlock(string Code, string Detail);

/// <summary>Item do preview: preço SEMPRE recalculado pelo servidor.</summary>
public sealed record PreviewItem(Guid CartItemId, string Description, int Quantity, decimal UnitPrice, decimal Total);

/// <summary>Resultado do preview (200 mesmo com bloqueios; canCheckout=false bloqueia o front).</summary>
public sealed record CheckoutPreview(
    string StoreId,
    List<PreviewItem> Items,
    decimal Subtotal,
    decimal DeliveryFee,
    decimal Total,
    decimal MinOrder,
    bool MinOrderMet,
    int EtaMinutes,
    string EtaLabel,
    List<CheckoutBlock> Blocked,
    bool CanCheckout);

/// <summary>
/// Serviço de domínio do checkout (S3 — US-402/US-501–US-504; S4 — US-601/US-603).
/// Regras que vivem aqui (nunca no endpoint):
/// - TUDO é revalidado no servidor a partir do carrinho ativo: item 86
///   bloqueia, preço é recalculado (o do cliente é ignorado — o cliente
///   nem envia preço), frete e pedido mínimo são validados de novo no create;
/// - frete por zona DA LOJA (S4, US-601): a taxa vem das DeliveryZones ativas
///   (seed provisório, a confirmar com a operação: 0–3 km R$ 5,00; 3–6 km
///   R$ 8,00; acima de 6 km fora da área). A regra fixa da S3 foi removida;
/// - pedido mínimo R$ 25,00 sobre o subtotal (sem frete);
/// - ETA (seed/provisório): entrega 40–60 min (etaMinutes 50), retirada 25 min;
/// - endereço sem coordenadas NÃO usa distância 0 — delivery é bloqueado com
///   "address_without_coordinates" (distância 0 seria frete errado);
/// - só o webhook do Mercado Pago (ou o pagamento na entrega/retirada) move
///   o pedido para confirmado — nunca aceitar confirmação vinda do front;
/// - pedido de retirada ganha PickupCode de 4 dígitos na criação (S4, US-603),
///   único entre os pedidos de retirada ativos.
/// </summary>
public sealed class CheckoutService(AppDbContext db, CartService carts, IMercadoPagoClient mercadoPago, DeliveryZoneService zones, ILogger<CheckoutService> logger)
{
    public const decimal MinOrder = 25.00m;
    public const int DeliveryEtaMinutes = 50; // rótulo "40–60 min"
    public const int PickupEtaMinutes = 25;

    /// <summary>Erro de validação do request (400) — distinto de bloqueio de negócio (que vai em Blocked).</summary>
    public sealed record CheckoutError(string Code, int StatusCode, string Detail, List<CheckoutBlock>? Blocked = null);

    // --- Preview ---

    public async Task<(CheckoutPreview? Preview, CheckoutError? Error)> PreviewAsync(
        Guid userId, CheckoutRequest req, CancellationToken ct)
    {
        var validation = ValidateRequest(req);
        if (validation is not null) return (null, validation);

        var cart = await LoadCartAsync(userId, ct);
        if (cart is null || cart.Items.Count == 0)
        {
            return (EmptyPreview(null, [new CheckoutBlock("empty_cart", "O carrinho está vazio.")]), null);
        }

        var store = await db.Stores.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == cart.StoreId, ct);
        if (store is null)
            return (null, new CheckoutError("store_not_found", 404, $"Loja {cart.StoreId} não encontrada."));

        var (items, blocked) = await BuildItemsAsync(cart, ct);
        var subtotal = items.Sum(i => i.Total);

        var (fee, etaMinutes, etaLabel, zoneBlocked) = await DeliveryForAsync(userId, req, store, ct);
        blocked.AddRange(zoneBlocked);

        var minOrderMet = subtotal >= MinOrder;
        if (!minOrderMet)
            blocked.Add(new CheckoutBlock("below_min_order",
                $"Pedido mínimo de {MinOrder.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (subtotal sem frete)."));

        var total = subtotal + fee;
        var preview = new CheckoutPreview(
            store.Id, items, subtotal, fee, total, MinOrder, minOrderMet,
            etaMinutes, etaLabel, blocked, blocked.Count == 0);
        return (preview, null);
    }

    // --- Create ---

    public async Task<(Order? Order, CheckoutError? Error)> CreateOrderAsync(
        Guid userId, CheckoutRequest req, CancellationToken ct)
    {
        var validation = ValidateRequest(req);
        if (validation is not null) return (null, validation);

        var cart = await LoadCartAsync(userId, ct);
        if (cart is null || cart.Items.Count == 0)
            return (null, new CheckoutError("empty_cart", 400, "O carrinho está vazio.",
                [new CheckoutBlock("empty_cart", "O carrinho está vazio.")]));

        var store = await db.Stores.AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == cart.StoreId, ct);
        if (store is null)
            return (null, new CheckoutError("store_not_found", 404, $"Loja {cart.StoreId} não encontrada."));

        var (items, blocked) = await BuildItemsAsync(cart, ct);
        var subtotal = items.Sum(i => i.Total);
        var (fee, etaMinutes, etaLabel, zoneBlocked) = await DeliveryForAsync(userId, req, store, ct);
        blocked.AddRange(zoneBlocked);
        if (subtotal < MinOrder)
            blocked.Add(new CheckoutBlock("below_min_order",
                $"Pedido mínimo de {MinOrder.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (subtotal sem frete)."));

        if (blocked.Count > 0)
            return (null, new CheckoutError("checkout_blocked", 400, "O checkout está bloqueado.", blocked));

        // Validações específicas do método (depois dos bloqueios de negócio).
        if (req.PaymentMethod == PaymentMethods.Card && string.IsNullOrWhiteSpace(req.CardToken))
            return (null, new CheckoutError("missing_card_token", 400, "cardToken é obrigatório para pagamento com cartão online."));
        if (req.PaymentMethod == PaymentMethods.CashOnDelivery && req.ChangeFor is not null && req.ChangeFor.Value < subtotal + fee)
            return (null, new CheckoutError("invalid_change_for", 400, "O valor de troco deve ser maior ou igual ao total do pedido."));

        var fulfillment = req.Fulfillment!.ToLowerInvariant();
        var total = subtotal + fee;
        var address = fulfillment == "delivery" ? await ResolveAddressAsync(userId, req.AddressId, ct) : null;

        var order = new Order
        {
            Number = await NextOrderNumberAsync(ct),
            UserId = userId,
            StoreId = store.Id,
            Fulfillment = fulfillment,
            Status = PaymentMethods.IsOnline(req.PaymentMethod!) ? OrderStatuses.AwaitingPayment : OrderStatuses.Confirmed,
            Subtotal = subtotal,
            DeliveryFee = fee,
            Total = total,
            EtaMinutes = etaMinutes,
            EtaLabel = etaLabel,
            AddressId = address?.Id,
            AddressSnapshot = address is null ? null : FormatAddress(address),
            // Código de retirada (S4, US-603): só p/ pickup, gerado pelo servidor.
            PickupCode = fulfillment == "pickup" ? await NewPickupCodeAsync(ct) : null,
        };
        foreach (var item in items)
        {
            order.Items.Add(new OrderItem
            {
                OrderId = order.Id,
                CartItemId = item.CartItemId,
                Description = item.Description,
                Quantity = item.Quantity,
                UnitPrice = item.UnitPrice,
            });
        }

        var payment = new Payment
        {
            OrderId = order.Id,
            Method = req.PaymentMethod!,
            Status = PaymentStatuses.Pending,
            ChangeFor = req.PaymentMethod == PaymentMethods.CashOnDelivery ? req.ChangeFor : null,
        };
        order.Payment = payment;

        // Pagamento online: cria no Mercado Pago ANTES de persistir (se o
        // provedor recusar, nada é gravado — o carrinho fica intacto).
        if (req.PaymentMethod == PaymentMethods.Pix)
        {
            MercadoPagoPaymentResult mp;
            try
            {
                mp = await mercadoPago.CreatePixPaymentAsync(total, $"Pedido {order.Number}", order.Number, ct);
            }
            catch (MercadoPagoException ex)
            {
                logger.LogWarning(ex, "Falha ao criar pagamento Pix p/ pedido {OrderNumber}", order.Number);
                return (null, new CheckoutError("payment_provider_error", 502, "Não foi possível criar o pagamento Pix. Tente novamente."));
            }
            payment.MercadoPagoPaymentId = mp.PaymentId;
            payment.Status = MapProviderStatus(mp.Status);
            payment.PixQrCode = mp.PixQrCode;
            payment.PixCopyPaste = mp.PixCopyPaste;
            payment.PixExpiresAt = mp.PixExpiresAt;
        }
        else if (req.PaymentMethod == PaymentMethods.Card)
        {
            MercadoPagoPaymentResult mp;
            try
            {
                mp = await mercadoPago.CreateCardPaymentAsync(req.CardToken!, total, $"Pedido {order.Number}", order.Number, ct);
            }
            catch (MercadoPagoException ex)
            {
                logger.LogWarning(ex, "Falha ao criar pagamento com cartão p/ pedido {OrderNumber}", order.Number);
                return (null, new CheckoutError("payment_provider_error", 502, "Não foi possível processar o pagamento com cartão. Tente novamente."));
            }
            payment.MercadoPagoPaymentId = mp.PaymentId;
            payment.Status = MapProviderStatus(mp.Status);
            payment.CardLastFour = mp.CardLastFour;
            // Cartão aprovado pelo provedor NÃO confirma o pedido aqui: só o
            // webhook move awaiting_payment → confirmed (US-503). O cliente
            // pode acompanhar o status; se o webhook falhar, o pedido segue
            // aguardando e o pagamento pode ser reconciliado depois.
        }

        db.Orders.Add(order);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = "OrderCreated",
            Payload = JsonSerializer.Serialize(new
            {
                orderId = order.Id,
                number = order.Number,
                userId,
                storeId = order.StoreId,
                fulfillment,
                status = order.Status,
                total,
            }),
        });
        // Carrinho consumido na criação do pedido (o pedido guarda snapshot).
        db.CartItems.RemoveRange(cart.Items);
        db.Carts.Remove(cart);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Pedido {OrderNumber} criado ({OrderId}) — {Method} {Status}",
            order.Number, order.Id, payment.Method, order.Status);
        return (order, null);
    }

    // --- Leitura ---

    public async Task<List<Order>> ListOrdersAsync(Guid userId, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .Include(o => o.Payment)
            .Where(o => o.UserId == userId)
            .OrderByDescending(o => o.CreatedAt)
            .ToListAsync(ct);

    public async Task<Order?> GetOrderAsync(Guid userId, Guid orderId, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .Include(o => o.Payment)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.UserId == userId, ct);

    // --- Webhook (US-503) ---

    /// <summary>
    /// Processa uma notificação de pagamento do Mercado Pago (já com assinatura
    /// verificada pelo endpoint). Idempotente por payment id: reprocessar o
    /// mesmo id retorna o registro existente sem mudar nada. A fonte de
    /// verdade é a consulta ao provedor (GetPaymentAsync) — nunca o payload.
    /// Retorna (resultado, httpStatus): 200 sempre que o payload é válido,
    /// mesmo p/ pagamento desconhecido (o Mercado Pago espera 200).
    /// </summary>
    public async Task<(string Result, int Status)> ProcessPaymentNotificationAsync(
        string paymentId, CancellationToken ct)
    {
        var existing = await db.ProcessedWebhooks.AsNoTracking()
            .FirstOrDefaultAsync(p => p.MercadoPagoPaymentId == paymentId, ct);
        if (existing is not null)
            return (existing.Result == "confirmed" ? "already_processed" : existing.Result, 200);

        var provider = await mercadoPago.GetPaymentAsync(paymentId, ct);
        if (provider is null)
        {
            db.ProcessedWebhooks.Add(new ProcessedWebhook
            { MercadoPagoPaymentId = paymentId, Result = "payment_not_found" });
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Webhook MP: pagamento {PaymentId} não encontrado no provedor", paymentId);
            return ("payment_not_found", 200);
        }

        var payment = await db.Payments.Include(p => p.Order)
            .FirstOrDefaultAsync(p => p.MercadoPagoPaymentId == paymentId, ct);
        if (payment is null || payment.Order is null)
        {
            db.ProcessedWebhooks.Add(new ProcessedWebhook
            { MercadoPagoPaymentId = paymentId, Result = "unknown_payment" });
            await db.SaveChangesAsync(ct);
            logger.LogWarning("Webhook MP: pagamento {PaymentId} ({Status}) sem pedido neste BFF", paymentId, provider.Status);
            return ("unknown_payment", 200);
        }

        var order = payment.Order;
        string result;
        if (provider.Status == "approved")
        {
            payment.Status = PaymentStatuses.Approved;
            payment.UpdatedAt = DateTimeOffset.UtcNow;
            if (order.Status == OrderStatuses.AwaitingPayment)
            {
                order.Status = OrderStatuses.Confirmed;
                order.UpdatedAt = DateTimeOffset.UtcNow;
                db.OutboxMessages.Add(new OutboxMessage
                {
                    Type = "OrderPaid",
                    Payload = JsonSerializer.Serialize(new
                    {
                        orderId = order.Id,
                        number = order.Number,
                        paymentId = payment.MercadoPagoPaymentId,
                        method = payment.Method,
                    }),
                });
                result = "confirmed";
                logger.LogInformation("Pedido {OrderNumber} confirmado via webhook MP ({PaymentId})", order.Number, paymentId);
            }
            else
            {
                result = "already_confirmed";
            }
        }
        else if (provider.Status is "rejected" or "cancelled")
        {
            payment.Status = PaymentStatuses.Rejected;
            payment.UpdatedAt = DateTimeOffset.UtcNow;
            result = "rejected";
            logger.LogInformation("Webhook MP: pagamento {PaymentId} {Status}; pedido {OrderNumber} segue aguardando",
                paymentId, provider.Status, order.Number);
        }
        else
        {
            // pending / in_process: nada muda no pedido; registra p/ não reprocessar
            // a mesma notificação, mas um novo evento do provedor (outro
            // delivery do webhook) chegaria com o mesmo payment id — por isso
            // NÃO marcamos pending como processado: só approved/rejected
            // finalizam. Retorna 200 sem gravar ProcessedWebhook.
            return ("pending", 200);
        }

        db.ProcessedWebhooks.Add(new ProcessedWebhook
        { MercadoPagoPaymentId = paymentId, OrderId = order.Id, Result = result });
        await db.SaveChangesAsync(ct);
        return (result, 200);
    }

    // --- Internos ---

    private static CheckoutError? ValidateRequest(CheckoutRequest req)
    {
        var fulfillment = req.Fulfillment?.ToLowerInvariant();
        if (fulfillment is not ("delivery" or "pickup"))
            return new CheckoutError("invalid_fulfillment", 400, "fulfillment deve ser \"delivery\" ou \"pickup\".");
        if (!PaymentMethods.IsValid(req.PaymentMethod))
            return new CheckoutError("invalid_payment_method", 400,
                $"paymentMethod inválido: {req.PaymentMethod ?? "null"} (válidos: {string.Join(", ", PaymentMethods.All)}).");
        if (req.ChangeFor is not null && req.ChangeFor.Value < 0)
            return new CheckoutError("invalid_change_for", 400, "changeFor não pode ser negativo.");
        return null;
    }

    private async Task<Carts.Cart?> LoadCartAsync(Guid userId, CancellationToken ct) =>
        await db.Carts.Include(c => c.Items)
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);

    private static CheckoutPreview EmptyPreview(string? storeId, List<CheckoutBlock> blocked) => new(
        storeId ?? "", [], 0m, 0m, 0m, MinOrder, false, 0, "", blocked, false);

    /// <summary>
    /// Revalida cada item do carrinho a partir do catálogo atual: item 86 →
    /// "item_unavailable"; preço fresco ≠ snapshot → "price_changed" (com o
    /// novo total no detalhe). O preço usado é sempre o fresco.
    /// </summary>
    private async Task<(List<PreviewItem> Items, List<CheckoutBlock> Blocked)> BuildItemsAsync(
        Carts.Cart cart, CancellationToken ct)
    {
        var items = new List<PreviewItem>();
        var blocked = new List<CheckoutBlock>();
        foreach (var item in cart.Items.OrderBy(i => i.CreatedAt))
        {
            var fresh = await carts.TryComputeFreshUnitPriceAsync(cart.StoreId, item, ct);
            var description = Describe(item);
            if (fresh is null)
            {
                blocked.Add(new CheckoutBlock("item_unavailable",
                    $"'{description}' não está mais disponível (86). Remova-o do carrinho para continuar."));
                continue;
            }
            if (fresh.Value != item.UnitPrice)
            {
                blocked.Add(new CheckoutBlock("price_changed",
                    $"O preço de '{description}' mudou de {item.UnitPrice.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} para {fresh.Value.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (novo total do item: {(fresh.Value * item.Quantity).ToString("C", CultureInfo.GetCultureInfo("pt-BR"))})."));
            }
            items.Add(new PreviewItem(item.Id, description, item.Quantity, fresh.Value, fresh.Value * item.Quantity));
        }
        return (items, blocked);
    }

    /// <summary>
    /// Frete por zona da loja (S4, US-601) + ETA. Retirada: sem frete, sem endereço, ETA 25 min.
    /// Delivery: precisa de endereço (o informado ou o padrão); sem endereço →
    /// "address_required"; sem coordenadas → "address_without_coordinates"
    /// (nunca distância 0); sem zona ativa p/ a distância → "out_of_delivery_area".
    /// </summary>
    private async Task<(decimal Fee, int EtaMinutes, string EtaLabel, List<CheckoutBlock> Blocked)> DeliveryForAsync(
        Guid userId, CheckoutRequest req, Catalog.Store store, CancellationToken ct)
    {
        var blocked = new List<CheckoutBlock>();
        if (req.Fulfillment?.ToLowerInvariant() == "pickup")
            return (0m, PickupEtaMinutes, "25 min", blocked);

        var address = await ResolveAddressAsync(userId, req.AddressId, ct);
        if (address is null)
        {
            blocked.Add(new CheckoutBlock("address_required",
                "Informe um endereço de entrega (addressId) ou cadastre um endereço padrão."));
            return (0m, DeliveryEtaMinutes, "40–60 min", blocked);
        }
        if (address.Latitude is null || address.Longitude is null)
        {
            blocked.Add(new CheckoutBlock("address_without_coordinates",
                "O endereço de entrega não tem coordenadas — não é possível calcular o frete. Atualize o endereço com latitude/longitude."));
            return (0m, DeliveryEtaMinutes, "40–60 min", blocked);
        }
        var distanceKm = CatalogEndpoints.HaversineKm(
            store.Latitude, store.Longitude, address.Latitude.Value, address.Longitude.Value);
        var fee = await zones.GetFeeAsync(store.Id, distanceKm, ct);
        if (fee is null)
        {
            var maxKm = await zones.GetMaxKmAsync(store.Id, ct);
            var limit = maxKm is null ? "sem área de entrega configurada" : $"limite {maxKm.Value:F0} km";
            blocked.Add(new CheckoutBlock("out_of_delivery_area",
                $"Endereço a {distanceKm:F1} km da loja — fora da área de entrega ({limit}). Retirada na loja continua disponível."));
            return (0m, DeliveryEtaMinutes, "40–60 min", blocked);
        }
        return (fee.Value, DeliveryEtaMinutes, "40–60 min", blocked);
    }

    private async Task<Address?> ResolveAddressAsync(Guid userId, Guid? addressId, CancellationToken ct)
    {
        if (addressId is not null)
            return await db.Addresses.AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == addressId.Value && a.UserId == userId, ct);
        return await db.Addresses.AsNoTracking()
            .Where(a => a.UserId == userId && a.IsDefault)
            .OrderByDescending(a => a.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    private static string FormatAddress(Address a) =>
        $"{a.Street}{(string.IsNullOrWhiteSpace(a.Number) ? "" : ", " + a.Number)}" +
        $"{(string.IsNullOrWhiteSpace(a.Complement) ? "" : " — " + a.Complement)}" +
        $"{(string.IsNullOrWhiteSpace(a.Neighborhood) ? "" : ", " + a.Neighborhood)}, {a.City}" +
        $"{(string.IsNullOrWhiteSpace(a.State) ? "" : " — " + a.State)} — CEP {a.ZipCode}";

    /// <summary>Descrição legível do item p/ preview/pedido (a partir do snapshot do carrinho).</summary>
    public static string Describe(CartItem item)
    {
        if (item.Kind == "product")
            return item.ProductName ?? "Produto";
        var flavors = item.FlavorNames.Count == 2
            ? $"meio a meio {item.FlavorNames[0]} + {item.FlavorNames[1]}"
            : item.FlavorNames.FirstOrDefault() ?? "Pizza";
        var desc = $"Pizza {item.Size} {flavors}";
        if (!string.IsNullOrWhiteSpace(item.CrustName))
            desc += $", borda {item.CrustName}";
        if (item.ExtraIds.Count > 0)
            desc += $" (+{item.ExtraIds.Count} {(item.ExtraIds.Count == 1 ? "adicional" : "adicionais")})";
        return desc;
    }

    private async Task<string> NextOrderNumberAsync(CancellationToken ct)
    {
        var prefix = DateTimeOffset.UtcNow.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        var count = await db.Orders.CountAsync(o => o.Number.StartsWith(prefix), ct);
        return $"{prefix}-{(count + 1):D4}";
    }

    /// <summary>
    /// Código de retirada de 4 dígitos (S4, US-603): 1000–9999, único entre os
    /// pedidos de retirada ainda ativos (não terminais). Colisão é improvável
    /// (9000 códigos); após 20 tentativas usa um derivado de Guid.
    /// </summary>
    private async Task<string> NewPickupCodeAsync(CancellationToken ct)
    {
        for (var i = 0; i < 20; i++)
        {
            var code = Random.Shared.Next(1000, 10000).ToString("D4", CultureInfo.InvariantCulture);
            var clash = await db.Orders.AnyAsync(o => o.PickupCode == code
                && o.Fulfillment == "pickup"
                && !OrderStatuses.IsTerminal(o.Status), ct);
            if (!clash) return code;
        }
        return (1000 + (Guid.NewGuid().GetHashCode() & 0x7FFFFFFF) % 9000)
            .ToString("D4", CultureInfo.InvariantCulture);
    }

    private static string MapProviderStatus(string status) => status switch
    {
        "approved" => PaymentStatuses.Approved,
        "rejected" or "cancelled" => PaymentStatuses.Rejected,
        _ => PaymentStatuses.Pending,
    };
}

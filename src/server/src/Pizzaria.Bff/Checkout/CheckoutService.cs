using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Delivery;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Loyalty;
using Pizzaria.Bff.Promotions;
using Pizzaria.Bff.Tracking;

namespace Pizzaria.Bff.Checkout;

/// <summary>Entrada do checkout (preview e create — mesmo body, + cardToken no create). CouponCode é S5, US-802; RedeemLoyalty é S6, US-903.</summary>
public sealed record CheckoutRequest(
    string? Fulfillment,
    Guid? AddressId,
    string? PaymentMethod,
    decimal? ChangeFor,
    string? CardToken,
    string? CouponCode = null,
    bool RedeemLoyalty = false);

/// <summary>Um bloqueio do checkout (contrato S3): código estável + detalhe legível.</summary>
public sealed record CheckoutBlock(string Code, string Detail);

/// <summary>Item do preview: preço SEMPRE recalculado pelo servidor.</summary>
public sealed record PreviewItem(Guid CartItemId, string Description, int Quantity, decimal UnitPrice, decimal Total);

/// <summary>Um desconto aplicado (S5, US-801/US-802; S6, US-903: kind "loyalty").</summary>
public sealed record AppliedDiscount(string Kind, string Name, string? Code, decimal Amount);

/// <summary>Info do resgate de fidelidade no preview (S6, US-903).</summary>
public sealed record LoyaltyRedemptionInfo(int StampsUsed, string FlavorId, string FlavorName, string StoreId);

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
    bool CanCheckout,
    decimal PromotionDiscount = 0m,
    decimal CouponDiscount = 0m,
    decimal DiscountTotal = 0m,
    List<AppliedDiscount>? Discounts = null,
    decimal LoyaltyDiscount = 0m,
    LoyaltyRedemptionInfo? LoyaltyRedemption = null);

/// <summary>
/// Serviço de domínio do checkout (S3 — US-402/US-501–US-504; S4 — US-601/US-603;
/// S5 — US-701/US-704/US-801/US-802; S6 — US-903/US-1004).
/// Regras que vivem aqui (nunca no endpoint):
/// - TUDO é revalidado no servidor a partir do carrinho ativo: item 86
///   bloqueia, preço é recalculado (o do cliente é ignorado — o cliente
///   nem envia preço), frete e pedido mínimo são validados de novo no create;
/// - frete por zona DA LOJA (S4, US-601): a taxa vem das DeliveryZones ativas
///   (seed provisório, a confirmar com a operação: 0–3 km R$ 5,00; 3–6 km
///   R$ 8,00; acima de 6 km fora da área). A regra fixa da S3 foi removida;
/// - pedido mínimo R$ 25,00 sobre o subtotal (sem frete);
/// - ETA (seed/provisório): entrega 40–60 min (etaMinutes 50), retirada 25 min;
///   em pico (fila >= 5, S6 US-1004) soma 15 min (provisório);
/// - endereço sem coordenadas NÃO usa distância 0 — delivery é bloqueado com
///   "address_without_coordinates" (distância 0 seria frete errado);
/// - só o webhook do Mercado Pago (ou o pagamento na entrega/retirada) move
///   o pedido para confirmado — nunca aceitar confirmação vinda do front;
/// - pedido de retirada ganha PickupCode de 4 dígitos na criação (S4, US-603),
///   único entre os pedidos de retirada ativos;
/// - descontos (S5): promoção automática (US-801, motor PromotionEngine) e
///   cupom (US-802, CouponService), nesta ordem — cupom percent/fixed incide
///   sobre (subtotal − desconto da promoção); free_shipping zera o frete.
///   total = subtotal − discountTotal + deliveryFee (nunca negativo).
///   Sem promoção/cupom, os totais são idênticos aos atuais (campos novos
///   são ADITIVOS). O uso do cupom é registrado na criação do pedido, na
///   mesma transação;
/// - resgate de fidelidade (S6, US-903 — D2): com RedeemLoyalty, a pizza
///   inteira (1 pizza G, 1 sabor, borda requeijão, sabor elegível) sai
///   grátis (loyaltyDiscount = total da pizza); promoção e cupom NÃO se
///   combinam (cupom → 400 coupon_not_allowed_with_redemption); o pedido
///   mínimo é dispensado; o frete continua sendo cobrado (D2); total 0
///   (retirada) confirma na hora, sem Mercado Pago, pagamento "approved";
///   os 10 selos + o registro de resgate são gravados na MESMA transação
///   da criação do pedido;
/// - loja fechada (S6, US-1004): checkout bloqueia com "store_closed"
///   quando a loja não está efetivamente aberta (ver StoreHours);
/// - toda mudança de status registra o evento de timeline + SignalR e, nos
///   gatilhos, push/notificação (US-701/US-703/US-704) via OrderStatusTracker.
/// </summary>
public sealed class CheckoutService(
    AppDbContext db, CartService carts, IMercadoPagoClient mercadoPago, DeliveryZoneService zones,
    PromotionEngine promotions, CouponService coupons, OrderStatusTracker tracker,
    LoyaltyService loyalty, ILogger<CheckoutService> logger)
{
    public const decimal MinOrder = 25.00m;
    public const int DeliveryEtaMinutes = 50; // rótulo "40–60 min"
    public const int PickupEtaMinutes = 25;

    /// <summary>Erro de validação do request (400) — distinto de bloqueio de negócio (que vai em Blocked).</summary>
    public sealed record CheckoutError(string Code, int StatusCode, string Detail, List<CheckoutBlock>? Blocked = null);

    /// <summary>Descontos calculados p/ um preview/create (S5, US-801/US-802).</summary>
    private sealed record DiscountComputation(
        decimal PromotionDiscount,
        decimal CouponDiscount,
        decimal DiscountTotal,
        List<AppliedDiscount> Discounts,
        PromotionEvaluation? Promotion,
        Coupon? Coupon,
        bool FreeShipping,
        decimal DeliveryFee,
        string? CouponReason);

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

        var (items, blocked, promoInputs) = await BuildItemsAsync(cart, ct);
        var subtotal = items.Sum(i => i.Total);

        // Loja fechada (S6, US-1004): bloqueio no preview (erro no create).
        if (!StoreHours.IsEffectivelyOpen(store, DateTimeOffset.UtcNow))
            blocked.Add(new CheckoutBlock("store_closed",
                "A loja está fechada no momento. Confira o horário de funcionamento e tente novamente."));

        var (fee, etaMinutes, etaLabel, zoneBlocked) = await DeliveryForAsync(userId, req, store, ct);
        blocked.AddRange(zoneBlocked);

        // Descontos: promoção automática → cupom (S5, US-801/US-802) OU
        // resgate de fidelidade (S6, US-903) — nunca os dois juntos.
        decimal loyaltyDiscount = 0m;
        LoyaltyRedemptionInfo? loyaltyInfo = null;
        DiscountComputation discounts;
        if (req.RedeemLoyalty)
        {
            if (!string.IsNullOrWhiteSpace(req.CouponCode))
                return (null, new CheckoutError("coupon_not_allowed_with_redemption", 400,
                    "Cupom não pode ser combinado com o resgate da pizza grátis (fidelidade)."));
            discounts = new DiscountComputation(0m, 0m, 0m, [], null, null, false, fee, null);
            var redemption = await CheckRedemptionAsync(userId, store.Id, cart, items, ct);
            if (redemption.ErrorCode is not null)
                blocked.Add(new CheckoutBlock(redemption.ErrorCode, redemption.ErrorDetail!));
            else
            {
                loyaltyDiscount = redemption.LoyaltyDiscount;
                loyaltyInfo = new LoyaltyRedemptionInfo(
                    LoyaltyService.Goal, redemption.FlavorId, redemption.FlavorName, store.Id);
            }
        }
        else
        {
            discounts = await ComputeDiscountsAsync(userId, store.Id, promoInputs, subtotal, fee, req.CouponCode, ct);
            if (discounts.CouponReason is not null)
                blocked.Add(new CheckoutBlock("coupon_invalid",
                    $"Cupom inválido: {discounts.CouponReason}."));
        }
        fee = discounts.DeliveryFee;

        var minOrderMet = subtotal >= MinOrder;
        // Pedido mínimo dispensado no resgate (S6, US-903).
        if (!minOrderMet && !req.RedeemLoyalty)
            blocked.Add(new CheckoutBlock("below_min_order",
                $"Pedido mínimo de {MinOrder.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (subtotal sem frete)."));

        var discountTotal = discounts.DiscountTotal + loyaltyDiscount;
        var allDiscounts = new List<AppliedDiscount>(discounts.Discounts);
        if (loyaltyDiscount > 0)
            allDiscounts.Add(new AppliedDiscount("loyalty", "Pizza grátis (fidelidade)", null, loyaltyDiscount));
        var total = Math.Max(0m, subtotal - discountTotal + fee);
        var preview = new CheckoutPreview(
            store.Id, items, subtotal, fee, total, MinOrder, minOrderMet,
            etaMinutes, etaLabel, blocked, blocked.Count == 0,
            discounts.PromotionDiscount, discounts.CouponDiscount, discountTotal, allDiscounts,
            loyaltyDiscount, loyaltyInfo);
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

        // Loja fechada (S6, US-1004): erro no create (bloqueio no preview).
        if (!StoreHours.IsEffectivelyOpen(store, DateTimeOffset.UtcNow))
            return (null, new CheckoutError("store_closed", 400,
                "A loja está fechada no momento. Confira o horário de funcionamento e tente novamente."));

        var (items, blocked, promoInputs) = await BuildItemsAsync(cart, ct);
        var subtotal = items.Sum(i => i.Total);
        var (fee, etaMinutes, etaLabel, zoneBlocked) = await DeliveryForAsync(userId, req, store, ct);
        blocked.AddRange(zoneBlocked);
        // Pedido mínimo dispensado no resgate (S6, US-903).
        if (subtotal < MinOrder && !req.RedeemLoyalty)
            blocked.Add(new CheckoutBlock("below_min_order",
                $"Pedido mínimo de {MinOrder.ToString("C", CultureInfo.GetCultureInfo("pt-BR"))} (subtotal sem frete)."));

        // Cupom inválido/expirado/limite → bloqueio "coupon_invalid" (400),
        // antes do bloqueio genérico (o front mostra o motivo do cupom).
        // Resgate (S6, US-903) substitui promoção/cupom — nunca os dois juntos.
        decimal loyaltyDiscount = 0m;
        RedemptionCheck? redemption = null;
        DiscountComputation discounts;
        if (req.RedeemLoyalty)
        {
            if (!string.IsNullOrWhiteSpace(req.CouponCode))
                return (null, new CheckoutError("coupon_not_allowed_with_redemption", 400,
                    "Cupom não pode ser combinado com o resgate da pizza grátis (fidelidade)."));
            discounts = new DiscountComputation(0m, 0m, 0m, [], null, null, false, fee, null);
            redemption = await CheckRedemptionAsync(userId, store.Id, cart, items, ct);
            if (redemption.ErrorCode is not null)
                return (null, new CheckoutError(redemption.ErrorCode, 400, redemption.ErrorDetail!));
            loyaltyDiscount = redemption.LoyaltyDiscount;
        }
        else
        {
            discounts = await ComputeDiscountsAsync(userId, store.Id, promoInputs, subtotal, fee, req.CouponCode, ct);
            if (discounts.CouponReason is not null)
                return (null, new CheckoutError("coupon_invalid", 400,
                    $"Cupom inválido: {discounts.CouponReason}."));
        }
        fee = discounts.DeliveryFee;

        if (blocked.Count > 0)
            return (null, new CheckoutError("checkout_blocked", 400, "O checkout está bloqueado.", blocked));

        var discountTotal = discounts.DiscountTotal + loyaltyDiscount;
        var total = Math.Max(0m, subtotal - discountTotal + fee);

        // Resgate com total 0 (retirada — a pizza é grátis e não há frete):
        // confirma na hora, sem Mercado Pago, pagamento "approved" (S6, US-903).
        var redeemFree = req.RedeemLoyalty && total == 0m;

        // Validações específicas do método (depois dos bloqueios de negócio).
        // Sem pagamento a cobrar (total 0), o cartão não precisa de token.
        if (!redeemFree && req.PaymentMethod == PaymentMethods.Card && string.IsNullOrWhiteSpace(req.CardToken))
            return (null, new CheckoutError("missing_card_token", 400, "cardToken é obrigatório para pagamento com cartão online."));
        if (req.PaymentMethod == PaymentMethods.CashOnDelivery && req.ChangeFor is not null && req.ChangeFor.Value < total)
            return (null, new CheckoutError("invalid_change_for", 400, "O valor de troco deve ser maior ou igual ao total do pedido."));

        var fulfillment = req.Fulfillment!.ToLowerInvariant();
        var address = fulfillment == "delivery" ? await ResolveAddressAsync(userId, req.AddressId, ct) : null;

        var allDiscounts = new List<AppliedDiscount>(discounts.Discounts);
        if (loyaltyDiscount > 0)
            allDiscounts.Add(new AppliedDiscount("loyalty", "Pizza grátis (fidelidade)", null, loyaltyDiscount));

        var order = new Order
        {
            Number = await NextOrderNumberAsync(ct),
            UserId = userId,
            StoreId = store.Id,
            Fulfillment = fulfillment,
            Status = redeemFree || !PaymentMethods.IsOnline(req.PaymentMethod!)
                ? OrderStatuses.Confirmed
                : OrderStatuses.AwaitingPayment,
            Subtotal = subtotal,
            DeliveryFee = fee,
            Total = total,
            EtaMinutes = etaMinutes,
            EtaLabel = etaLabel,
            AddressId = address?.Id,
            AddressSnapshot = address is null ? null : FormatAddress(address),
            // Código de retirada (S4, US-603): só p/ pickup, gerado pelo servidor.
            PickupCode = fulfillment == "pickup" ? await NewPickupCodeAsync(ct) : null,
            // Descontos aplicados (S5, US-801/US-802; S6, US-903: fidelidade).
            PromotionDiscount = discounts.PromotionDiscount,
            CouponDiscount = discounts.CouponDiscount,
            CouponCode = discounts.Coupon?.Code,
            PromotionId = discounts.Promotion?.Promotion.Id,
            LoyaltyDiscount = loyaltyDiscount,
            DiscountsJson = JsonSerializer.Serialize(allDiscounts),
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
            // Resgate com total 0: aprovado sem provedor (nada a cobrar).
            Status = redeemFree ? PaymentStatuses.Approved : PaymentStatuses.Pending,
            ChangeFor = req.PaymentMethod == PaymentMethods.CashOnDelivery ? req.ChangeFor : null,
        };
        order.Payment = payment;

        // Pagamento online: cria no Mercado Pago ANTES de persistir (se o
        // provedor recusar, nada é gravado — o carrinho fica intacto).
        // Resgate com total 0 NÃO chama o provedor (nada a cobrar).
        // Pagador (S3 — a API real exige `payer`, sem ele o Pix é recusado
        // com `payer_cannot_be_nil`): e-mail do cadastro + CPF, se informado.
        var appUser = await db.AppUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, ct);
        var payer = new MercadoPagoPayer(appUser?.Email ?? string.Empty, appUser?.Cpf);
        if (req.PaymentMethod == PaymentMethods.Pix && !redeemFree)
        {
            MercadoPagoPaymentResult mp;
            try
            {
                mp = await mercadoPago.CreatePixPaymentAsync(total, $"Pedido {order.Number}", order.Number, payer, ct);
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
        else if (req.PaymentMethod == PaymentMethods.Card && !redeemFree)
        {
            MercadoPagoPaymentResult mp;
            try
            {
                mp = await mercadoPago.CreateCardPaymentAsync(req.CardToken!, total, $"Pedido {order.Number}", order.Number, payer, ct);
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
        // Resgate (S6, US-903): consome os 10 selos mais antigos e cria o
        // registro de resgate NA MESMA transação da criação do pedido — se
        // qualquer passo falhar, nada é gravado (nem pedido, nem resgate).
        if (redemption is not null)
        {
            var now = DateTimeOffset.UtcNow;
            var redemptionId = Guid.NewGuid();
            foreach (var stamp in redemption.Stamps)
            {
                stamp.RedeemedAt = now;
                stamp.RedemptionId = redemptionId;
            }
            db.LoyaltyRedemptions.Add(new LoyaltyRedemption
            {
                Id = redemptionId,
                UserId = userId,
                OrderId = order.Id,
                StampsUsed = LoyaltyService.Goal,
                FlavorId = redemption.FlavorId,
                FlavorName = redemption.FlavorName,
                StoreId = order.StoreId,
                RedeemedAt = now,
            });
            order.LoyaltyRedemptionId = redemptionId;
        }
        // Uso do cupom registrado na criação, na mesma transação (US-802).
        if (discounts.Coupon is not null)
            await coupons.RecordUseAsync(discounts.Coupon, order, ct);
        // Linha do tempo + (se confirmado na criação) notificação
        // order_confirmed (US-701/US-703/US-704) — mesma transação.
        await tracker.TrackAsync(order, order.Status == OrderStatuses.Confirmed ? "order_confirmed" : null, ct);
        // Carrinho consumido na criação do pedido (o pedido guarda snapshot).
        db.CartItems.RemoveRange(cart.Items);
        db.Carts.Remove(cart);
        await db.SaveChangesAsync(ct);
        await tracker.BroadcastAsync(ct);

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
        var confirmedNow = false;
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
                confirmedNow = true;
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
        // Linha do tempo + notificação order_confirmed (US-701/US-703/US-704),
        // na mesma transação da confirmação.
        if (confirmedNow)
            await tracker.TrackAsync(order, "order_confirmed", ct);
        await db.SaveChangesAsync(ct);
        if (confirmedNow)
            await tracker.BroadcastAsync(ct);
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
    /// Calcula os descontos do checkout (S5, US-801/US-802), sempre nesta
    /// ordem: promoção automática → cupom. O cupom percent/fixed incide
    /// sobre (subtotal − desconto da promoção); free_shipping zera o frete
    /// (o valor dispensado vai p/ o snapshot de descontos, NÃO p/
    /// discountTotal). Sem promoção/cupom, tudo é 0 e o frete não muda.
    /// </summary>
    private async Task<DiscountComputation> ComputeDiscountsAsync(
        Guid userId, string storeId, List<PromotionCartItem> promoInputs,
        decimal subtotal, decimal deliveryFee, string? couponCode, CancellationToken ct)
    {
        var promoEval = await promotions.BestForCartAsync(storeId, promoInputs, DateTimeOffset.UtcNow, ct);
        var promotionDiscount = promoEval?.Amount ?? 0m;

        Coupon? coupon = null;
        decimal couponDiscount = 0m;
        var freeShipping = false;
        decimal waivedFee = 0m;
        string? couponReason = null;
        var fee = deliveryFee;
        if (!string.IsNullOrWhiteSpace(couponCode))
        {
            var validation = await coupons.ValidateAsync(couponCode, userId, ct);
            if (validation.Coupon is null)
            {
                couponReason = validation.Reason;
            }
            else
            {
                coupon = validation.Coupon;
                (couponDiscount, freeShipping) = CouponService.Compute(coupon, subtotal - promotionDiscount, fee);
                if (freeShipping)
                {
                    waivedFee = fee;
                    fee = 0m;
                }
            }
        }

        var discounts = new List<AppliedDiscount>();
        if (promoEval is not null && promotionDiscount > 0)
            discounts.Add(new AppliedDiscount("promotion", promoEval.Promotion.Name, null, promotionDiscount));
        if (coupon is not null)
            discounts.Add(new AppliedDiscount("coupon", coupon.Code, coupon.Code,
                freeShipping ? waivedFee : couponDiscount));

        return new DiscountComputation(
            promotionDiscount, couponDiscount, promotionDiscount + couponDiscount,
            discounts, promoEval, coupon, freeShipping, fee, couponReason);
    }

    /// <summary>
    /// Validação + cálculo do resgate de fidelidade (S6, US-903 — D2).
    /// O carrinho precisa ter EXATAMENTE 1 pizza: tamanho G, borda de
    /// requeijão, 1 sabor (sem meio a meio), quantidade 1, e o sabor precisa
    /// ser elegível (promoção ativa p/ a categoria dele — ver
    /// LoyaltyService). O usuário precisa de 10 selos não resgatados.
    /// O desconto é o TOTAL da pizza (base G + borda — a pizza inteira é
    /// grátis; extras, se houver, entram no total do item). Os selos
    /// devolvidos são os 10 mais antigos, RASTREADOS (o create marca
    /// RedeemedAt/RedemptionId neles antes do SaveChanges).
    /// </summary>
    private sealed record RedemptionCheck(
        decimal LoyaltyDiscount,
        string FlavorId,
        string FlavorName,
        List<LoyaltyStamp> Stamps,
        string? ErrorCode,
        string? ErrorDetail)
    {
        public static RedemptionCheck Fail(string code, string detail) =>
            new(0m, "", "", [], code, detail);
    }

    private async Task<RedemptionCheck> CheckRedemptionAsync(
        Guid userId, string storeId, Carts.Cart cart, List<PreviewItem> items, CancellationToken ct)
    {
        if (cart.Items.Count != 1)
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "O resgate da pizza grátis exige exatamente 1 pizza no carrinho.");
        var item = cart.Items.First();
        if (item.Kind != "pizza")
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "O resgate da pizza grátis vale só para pizza (não para produto avulso).");
        if (item.Quantity != 1)
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "O resgate da pizza grátis vale para 1 pizza (quantidade 1).");
        if (item.Size != "G")
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "A pizza resgatada deve ser tamanho G.");
        if (item.Crust != "requeijao")
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "A pizza resgatada deve ter borda de requeijão (D2).");
        if (item.FlavorIds.Count != 1)
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "O resgate vale para pizza de 1 sabor (sem meio a meio).");
        var flavorId = item.FlavorIds[0];
        var flavor = await db.MenuItems.AsNoTracking()
            .FirstOrDefaultAsync(m => m.StoreId == storeId && m.Id == flavorId, ct);
        if (flavor is null)
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                "O sabor da pizza não foi encontrado nesta loja.");
        var now = DateTimeOffset.UtcNow;
        if (!await loyalty.IsFlavorRedeemableAsync(storeId, flavorId, now, ct))
            return RedemptionCheck.Fail("loyalty_cart_invalid",
                $"O sabor {flavor.Name} não está elegível para resgate nesta loja (é preciso uma promoção ativa para a categoria dele).");
        var stamps = await db.LoyaltyStamps
            .Where(s => s.UserId == userId && s.RedeemedAt == null)
            .OrderBy(s => s.EarnedAt)
            .Take(LoyaltyService.Goal)
            .ToListAsync(ct);
        if (stamps.Count < LoyaltyService.Goal)
            return RedemptionCheck.Fail("loyalty_not_enough_stamps",
                $"Você tem {stamps.Count} de {LoyaltyService.Goal} selos — faltam {LoyaltyService.Goal - stamps.Count} para resgatar a pizza grátis.");
        // Total da pizza (item único do preview; se ele estiver 86, o
        // bloqueio item_unavailable já impede o checkout — o desconto fica 0).
        var pizzaTotal = items.FirstOrDefault()?.Total ?? 0m;
        return new RedemptionCheck(pizzaTotal, flavorId, flavor.Name, stamps, null, null);
    }

    /// <summary>
    /// Revalida cada item do carrinho a partir do catálogo atual: item 86 →
    /// "item_unavailable"; preço fresco ≠ snapshot → "price_changed" (com o
    /// novo total no detalhe). O preço usado é sempre o fresco. Devolve
    /// também os insumos do motor de promoções (tamanho/categoria por item).
    /// </summary>
    private async Task<(List<PreviewItem> Items, List<CheckoutBlock> Blocked, List<PromotionCartItem> PromoInputs)> BuildItemsAsync(
        Carts.Cart cart, CancellationToken ct)
    {
        var items = new List<PreviewItem>();
        var blocked = new List<CheckoutBlock>();
        var promoInputs = new List<PromotionCartItem>();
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
            promoInputs.Add(await ToPromoInputAsync(cart.StoreId, item, fresh.Value, ct));
        }
        return (items, blocked, promoInputs);
    }

    /// <summary>
    /// Insumo do motor de promoções p/ um item do carrinho: tamanho e
    /// categorias resolvidos do catálogo atual (pizza: categoria de cada
    /// sabor; produto: [Kind do produto]).
    /// </summary>
    private async Task<PromotionCartItem> ToPromoInputAsync(
        string storeId, CartItem item, decimal unitPrice, CancellationToken ct)
    {
        if (item.Kind == "pizza")
        {
            var categories = await db.MenuItems.AsNoTracking()
                .Where(m => m.StoreId == storeId && item.FlavorIds.Contains(m.Id))
                .Select(m => m.Category)
                .ToListAsync(ct);
            return new PromotionCartItem("pizza", item.Size, categories, unitPrice, item.Quantity);
        }
        if (item.Kind == "product" && item.ProductId is not null)
        {
            var kind = await db.Products.AsNoTracking()
                .Where(p => p.StoreId == storeId && p.Id == item.ProductId)
                .Select(p => p.Kind)
                .FirstOrDefaultAsync(ct);
            return new PromotionCartItem("product", null, kind is null ? [] : [kind], unitPrice, item.Quantity);
        }
        return new PromotionCartItem(item.Kind, item.Size, [], unitPrice, item.Quantity);
    }

    /// <summary>
    /// Frete por zona da loja (S4, US-601) + ETA. Retirada: sem frete, sem endereço, ETA 25 min.
    /// Delivery: precisa de endereço (o informado ou o padrão); sem endereço →
    /// "address_required"; sem coordenadas → "address_without_coordinates"
    /// (nunca distância 0); sem zona ativa p/ a distância → "out_of_delivery_area".
    /// Pico (S6, US-1004): fila >= 5 pedidos ativos soma 15 min ao ETA
    /// (entrega 50 → 65 min, "55–75 min"; retirada 25 → 40 min) — limiar e
    /// acréscimo PROVISÓRIOS, a confirmar com a operação (ver StoreHours).
    /// </summary>
    private async Task<(decimal Fee, int EtaMinutes, string EtaLabel, List<CheckoutBlock> Blocked)> DeliveryForAsync(
        Guid userId, CheckoutRequest req, Catalog.Store store, CancellationToken ct)
    {
        var blocked = new List<CheckoutBlock>();
        var peak = StoreHours.IsPeak(await StoreHours.QueueLengthAsync(db, store.Id, ct));
        var deliveryEta = peak ? DeliveryEtaMinutes + StoreHours.PeakExtraMinutes : DeliveryEtaMinutes;
        var deliveryLabel = peak ? "55–75 min" : "40–60 min";
        var pickupEta = peak ? PickupEtaMinutes + StoreHours.PeakExtraMinutes : PickupEtaMinutes;
        var pickupLabel = peak ? "40 min" : "25 min";
        if (req.Fulfillment?.ToLowerInvariant() == "pickup")
            return (0m, pickupEta, pickupLabel, blocked);

        var address = await ResolveAddressAsync(userId, req.AddressId, ct);
        if (address is null)
        {
            blocked.Add(new CheckoutBlock("address_required",
                "Informe um endereço de entrega (addressId) ou cadastre um endereço padrão."));
            return (0m, deliveryEta, deliveryLabel, blocked);
        }
        if (address.Latitude is null || address.Longitude is null)
        {
            blocked.Add(new CheckoutBlock("address_without_coordinates",
                "O endereço de entrega não tem coordenadas — não é possível calcular o frete. Atualize o endereço com latitude/longitude."));
            return (0m, deliveryEta, deliveryLabel, blocked);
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
            return (0m, deliveryEta, deliveryLabel, blocked);
        }
        return (fee.Value, deliveryEta, deliveryLabel, blocked);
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
            // IsTerminal() não pode ir dentro da consulta: o EF Core não traduz
            // o método para SQL (Postgres) e a criação de pedido de retirada
            // quebrava com 500. Contains sobre o array estático vira IN no SQL.
            var clash = await db.Orders.AnyAsync(o => o.PickupCode == code
                && o.Fulfillment == "pickup"
                && !OrderStatuses.Terminal.Contains(o.Status), ct);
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

using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Delivery;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Loyalty;
using Pizzaria.Bff.Tracking;

namespace Pizzaria.Bff.Checkout;

/// <summary>Erro de operação sobre pedido (400/403/404/502) — o endpoint traduz p/ {error, detail}.</summary>
public sealed record OrderOperationError(string Code, int StatusCode, string Detail);

/// <summary>
/// Operações sobre pedidos depois de criados (S4 — US-505 cancelamento,
/// US-602 parceiro de entrega, US-603 retirada, US-1001 KDS;
/// S5 — US-701 linha do tempo, US-702 eventos do parceiro, US-901 selos).
///
/// REGRA DE CANCELAMENTO (US-505), decidida e documentada aqui:
/// - cliente dono pode cancelar: awaiting_payment e confirmed;
/// - admin (StoreAdmin da loja / NetworkAdmin) pode cancelar também:
///   preparing, e ready/out_for_delivery SOMENTE com justificativa (reason
///   obrigatório — 400 cancellation_reason_required sem ele);
/// - cliente NÃO pode cancelar preparing (403), nem ready/out_for_delivery (403);
/// - delivered / picked_up / cancelled / refunded nunca cancelam (400 order_not_cancellable).
/// ESTORNO: se o pedido foi pago online (Payment approved, pix ou cartão) o
/// cancelamento estorna o TOTAL pelo Mercado Pago (fake em dev) e o pedido
/// fica "refunded"; se o pagamento é na entrega/retirada (ainda pendente) ou
/// o Pix nunca foi pago, não há o que estornar e o pedido fica "cancelled".
/// O estorno é feito ANTES de persistir: se o provedor falhar, NADA muda
/// (502 payment_refund_failed) e o cancelamento pode ser tentado de novo.
/// Toda mudança de estado publica no outbox NA MESMA transação (OrderCancelled,
/// OrderPreparing, OrderReady, DeliveryDispatched, OrderPickedUp) E registra
/// o evento de timeline + SignalR (S5, US-701) via OrderStatusTracker.
///
/// KDS (US-1001): accept confirmed → preparing; reject confirmed → cancelled
/// (com motivo; se já pago, estorna — mesmo caminho do cancelamento);
/// advance preparing → ready (entrega: aciona o parceiro US-602; retirada:
/// fica pronto p/ retirar) e ready → out_for_delivery (só entrega, exige
/// acionamento registrado). Não existe impressora real: a comanda é só dados
/// (o endpoint de ticket devolve o conteúdo imprimível).
///
/// ENTREGA (S5, US-702): eventos do parceiro ("collected"/"delivered") —
/// ver RecordDeliveryEventAsync. A conclusão do pedido (delivered ou
/// picked_up) credita 1 selo de fidelidade na mesma transação (US-901, D2).
/// </summary>
public sealed class OrderOperationsService(
    AppDbContext db, IMercadoPagoClient mercadoPago, IDeliveryPartnerClient deliveryPartner,
    OrderStatusTracker tracker, LoyaltyService loyalty,
    ILogger<OrderOperationsService> logger)
{
    // --- Cancelamento (US-505) ---

    /// <summary>
    /// Cancela um pedido. actorUserId = quem cancela (null = demo-admin);
    /// isAdmin = papel admin já verificado pelo endpoint (AdminAuth).
    /// </summary>
    public async Task<(Order? Order, Refund? Refund, OrderOperationError? Error)> CancelAsync(
        Guid orderId, string? actorUserId, bool isAdmin, string? reason, CancellationToken ct)
    {
        var order = await LoadOrderAsync(orderId, ct);
        if (order is null)
            return (null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado."));

        var ruleError = CheckCancellable(order, isAdmin, reason);
        if (ruleError is not null) return (null, null, ruleError);

        return await ApplyCancellationAsync(order, actorUserId, reason, ct);
    }

    /// <summary>Recusa do KDS (US-1001): confirmed → cancelled, com motivo obrigatório.</summary>
    public async Task<(Order? Order, Refund? Refund, OrderOperationError? Error)> RejectAsync(
        Guid orderId, string storeId, string? actorUserId, string? reason, CancellationToken ct)
    {
        var order = await LoadOrderForStoreAsync(orderId, storeId, ct);
        if (order is null)
            return (null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado nesta loja."));
        if (order.Status != OrderStatuses.Confirmed)
            return (null, null, new OrderOperationError("invalid_order_transition", 400,
                $"Só é possível recusar um pedido confirmed (status atual: {order.Status})."));
        if (string.IsNullOrWhiteSpace(reason))
            return (null, null, new OrderOperationError("cancellation_reason_required", 400,
                "Informe o motivo da recusa (reason)."));
        return await ApplyCancellationAsync(order, actorUserId, reason, ct);
    }

    // --- KDS (US-1001) ---

    public Task<List<Order>> KdsQueueAsync(string storeId, CancellationToken ct) =>
        db.Orders
            .Include(o => o.Items)
            .Include(o => o.Payment)
            .Where(o => o.StoreId == storeId
                && (o.Status == OrderStatuses.Confirmed || o.Status == OrderStatuses.Preparing || o.Status == OrderStatuses.Ready))
            .OrderBy(o => o.CreatedAt)
            .ToListAsync(ct);

    public Task<Order?> GetOrderForStoreAsync(Guid orderId, string storeId, CancellationToken ct) =>
        db.Orders
            .Include(o => o.Items)
            .Include(o => o.Payment)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);

    public async Task<(Order? Order, OrderOperationError? Error)> AcceptAsync(
        Guid orderId, string storeId, CancellationToken ct)
    {
        var order = await LoadOrderForStoreAsync(orderId, storeId, ct);
        if (order is null)
            return (null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado nesta loja."));
        if (order.Status != OrderStatuses.Confirmed)
            return (null, new OrderOperationError("invalid_order_transition", 400,
                $"Só é possível aceitar um pedido confirmed (status atual: {order.Status})."));
        order.Status = OrderStatuses.Preparing;
        order.UpdatedAt = DateTimeOffset.UtcNow;
        AddOutbox("OrderPreparing", order, new { status = order.Status });
        await tracker.TrackAsync(order, null, ct);
        await db.SaveChangesAsync(ct);
        await tracker.BroadcastAsync(ct);
        logger.LogInformation("Pedido {OrderNumber} aceito pelo KDS (confirmed → preparing)", order.Number);
        return (order, null);
    }

    /// <summary>
    /// Avança o pedido: preparing → ready (aciona o parceiro se entrega) ou
    /// ready → out_for_delivery (só entrega, exige acionamento registrado).
    /// </summary>
    public async Task<(Order? Order, Dispatch? Dispatch, OrderOperationError? Error)> AdvanceAsync(
        Guid orderId, string storeId, CancellationToken ct)
    {
        var order = await LoadOrderForStoreAsync(orderId, storeId, ct);
        if (order is null)
            return (null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado nesta loja."));

        if (order.Status == OrderStatuses.Preparing)
        {
            order.Status = OrderStatuses.Ready;
            order.UpdatedAt = DateTimeOffset.UtcNow;
            AddOutbox("OrderReady", order, new { status = order.Status, fulfillment = order.Fulfillment });
            Dispatch? dispatch = null;
            if (order.Fulfillment == "delivery")
                dispatch = await DispatchAsync(order, ct);
            // Retirada pronta → gatilho pickup_ready (código no conteúdo, US-704).
            await tracker.TrackAsync(order, order.Fulfillment == "pickup" ? "pickup_ready" : null, ct);
            await db.SaveChangesAsync(ct);
            await tracker.BroadcastAsync(ct);
            logger.LogInformation("Pedido {OrderNumber} pronto (preparing → ready, {Fulfillment})", order.Number, order.Fulfillment);
            return (order, dispatch, null);
        }

        if (order.Status == OrderStatuses.Ready && order.Fulfillment == "delivery")
        {
            var dispatch = await db.Dispatches.FirstOrDefaultAsync(d => d.OrderId == order.Id, ct)
                ?? await DispatchAsync(order, ct);
            order.Status = OrderStatuses.OutForDelivery;
            order.UpdatedAt = DateTimeOffset.UtcNow;
            AddOutbox("OrderOutForDelivery", order, new { status = order.Status, trackingCode = dispatch.TrackingCode });
            await tracker.TrackAsync(order, "out_for_delivery", ct);
            await db.SaveChangesAsync(ct);
            await tracker.BroadcastAsync(ct);
            return (order, dispatch, null);
        }

        return (null, null, new OrderOperationError("invalid_order_transition", 400,
            $"Não é possível avançar um pedido {order.Status} ({order.Fulfillment}). Avanço válido: preparing → ready; ready (entrega) → out_for_delivery."));
    }

    // --- Retirada (US-603) ---

    /// <summary>Confirma a retirada no balcão: pedido ready + código de 4 dígitos correto → picked_up.</summary>
    public async Task<(Order? Order, OrderOperationError? Error)> ConfirmPickupAsync(
        Guid orderId, string storeId, string? code, CancellationToken ct)
    {
        var order = await LoadOrderForStoreAsync(orderId, storeId, ct);
        if (order is null)
            return (null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado nesta loja."));
        if (order.Fulfillment != "pickup")
            return (null, new OrderOperationError("invalid_fulfillment", 400, "A confirmação de retirada só vale para pedidos de retirada (pickup)."));
        if (order.Status != OrderStatuses.Ready)
            return (null, new OrderOperationError("invalid_order_transition", 400,
                $"Só é possível confirmar a retirada de um pedido ready (status atual: {order.Status})."));
        if (string.IsNullOrWhiteSpace(code) || !string.Equals(code.Trim(), order.PickupCode, StringComparison.Ordinal))
            return (null, new OrderOperationError("invalid_pickup_code", 400, "Código de retirada inválido."));
        order.Status = OrderStatuses.PickedUp;
        order.UpdatedAt = DateTimeOffset.UtcNow;
        AddOutbox("OrderPickedUp", order, new { status = order.Status });
        // Conclusão do pedido → 1 selo, na mesma transação (US-901, D2).
        await loyalty.CreditForOrderAsync(order, ct);
        await tracker.TrackAsync(order, null, ct);
        await db.SaveChangesAsync(ct);
        await tracker.BroadcastAsync(ct);
        logger.LogInformation("Pedido {OrderNumber} retirado no balcão (ready → picked_up)", order.Number);
        return (order, null);
    }

    // --- Entrega (US-602 / US-702) ---

    public Task<Dispatch?> GetDispatchAsync(Guid orderId, CancellationToken ct) =>
        db.Dispatches.AsNoTracking().FirstOrDefaultAsync(d => d.OrderId == orderId, ct);

    public Task<List<DeliveryEvent>> DeliveryEventsAsync(Guid orderId, CancellationToken ct) =>
        db.DeliveryEvents.AsNoTracking()
            .Where(e => e.OrderId == orderId)
            .OrderBy(e => e.At)
            .ToListAsync(ct);

    /// <summary>
    /// Evento do parceiro de entrega (S5, US-702). Só admin da loja (o
    /// endpoint já garantiu o papel).
    /// - "collected": Dispatch → in_transit; se o pedido está ready, vai
    ///   para out_for_delivery (outbox OrderOutForDelivery + gatilho
    ///   out_for_delivery) + outbox DeliveryCollected;
    /// - "delivered": pedido out_for_delivery → delivered; Dispatch →
    ///   delivered + DeliveredAt + prova; outbox OrderDelivered; 1 selo
    ///   (US-901) na mesma transação;
    /// - idempotente: evento repetido do mesmo tipo retorna o estado atual
    ///   sem duplicar nada (nem DeliveryEvent, nem selo, nem outbox);
    /// - transições inválidas → 400 invalid_order_transition.
    /// </summary>
    public async Task<(Order? Order, Dispatch? Dispatch, List<DeliveryEvent>? Events, OrderOperationError? Error)> RecordDeliveryEventAsync(
        Guid orderId, string storeId, string eventType, string? proofType, string? proofDetail, CancellationToken ct)
    {
        var order = await LoadOrderForStoreAsync(orderId, storeId, ct);
        if (order is null)
            return (null, null, null, new OrderOperationError("order_not_found", 404, $"Pedido {orderId} não encontrado nesta loja."));
        if (eventType is not ("collected" or "delivered"))
            return (null, null, null, new OrderOperationError("invalid_delivery_event", 400,
                "event deve ser \"collected\" ou \"delivered\"."));
        if (proofType is not null && proofType is not ("signature" or "photo" or "code"))
            return (null, null, null, new OrderOperationError("invalid_proof_type", 400,
                "proofType inválido (válidos: signature, photo, code)."));
        if (order.Fulfillment != "delivery")
            return (null, null, null, new OrderOperationError("invalid_fulfillment", 400,
                "Eventos de entrega só valem para pedidos de entrega (delivery)."));
        var dispatch = await db.Dispatches.FirstOrDefaultAsync(d => d.OrderId == order.Id, ct);
        if (dispatch is null)
            return (null, null, null, new OrderOperationError("delivery_not_found", 404,
                "Este pedido ainda não foi acionado para entrega (só após ficar ready)."));
        // Idempotência: o mesmo tipo de evento já registrado → estado atual.
        if (await db.DeliveryEvents.AnyAsync(e => e.OrderId == order.Id && e.Event == eventType, ct))
            return (order, dispatch, await DeliveryEventsAsync(order.Id, ct), null);

        if (eventType == "collected")
        {
            if (order.Status is not (OrderStatuses.Ready or OrderStatuses.OutForDelivery))
                return (null, null, null, new OrderOperationError("invalid_order_transition", 400,
                    $"Só é possível registrar a coleta de um pedido ready ou out_for_delivery (status atual: {order.Status})."));
            dispatch.Status = DispatchStatuses.InTransit;
            dispatch.UpdatedAt = DateTimeOffset.UtcNow;
            string? kind = null;
            if (order.Status == OrderStatuses.Ready)
            {
                order.Status = OrderStatuses.OutForDelivery;
                order.UpdatedAt = DateTimeOffset.UtcNow;
                AddOutbox("OrderOutForDelivery", order, new { status = order.Status, trackingCode = dispatch.TrackingCode });
                kind = "out_for_delivery";
            }
            db.DeliveryEvents.Add(new DeliveryEvent
            {
                DispatchId = dispatch.Id,
                OrderId = order.Id,
                Event = "collected",
                ProofType = proofType,
                ProofDetail = proofDetail,
            });
            AddOutbox("DeliveryCollected", order, new { trackingCode = dispatch.TrackingCode, status = dispatch.Status });
            await tracker.TrackAsync(order, kind, ct);
            await db.SaveChangesAsync(ct);
            await tracker.BroadcastAsync(ct);
            logger.LogInformation("Pedido {OrderNumber} coletado pelo parceiro ({Status})", order.Number, order.Status);
            return (order, dispatch, await DeliveryEventsAsync(order.Id, ct), null);
        }

        // delivered
        if (order.Status != OrderStatuses.OutForDelivery)
            return (null, null, null, new OrderOperationError("invalid_order_transition", 400,
                $"Só é possível registrar a entrega de um pedido out_for_delivery (status atual: {order.Status})."));
        order.Status = OrderStatuses.Delivered;
        order.UpdatedAt = DateTimeOffset.UtcNow;
        dispatch.Status = DispatchStatuses.Delivered;
        dispatch.DeliveredAt = DateTimeOffset.UtcNow;
        dispatch.ProofType = proofType;
        dispatch.ProofDetail = proofDetail;
        dispatch.UpdatedAt = DateTimeOffset.UtcNow;
        db.DeliveryEvents.Add(new DeliveryEvent
        {
            DispatchId = dispatch.Id,
            OrderId = order.Id,
            Event = "delivered",
            ProofType = proofType,
            ProofDetail = proofDetail,
        });
        AddOutbox("OrderDelivered", order, new { status = order.Status, trackingCode = dispatch.TrackingCode });
        // Conclusão do pedido → 1 selo, na mesma transação (US-901, D2).
        await loyalty.CreditForOrderAsync(order, ct);
        await tracker.TrackAsync(order, null, ct);
        await db.SaveChangesAsync(ct);
        await tracker.BroadcastAsync(ct);
        logger.LogInformation("Pedido {OrderNumber} entregue (out_for_delivery → delivered, prova {ProofType})",
            order.Number, proofType ?? "—");
        return (order, dispatch, await DeliveryEventsAsync(order.Id, ct), null);
    }

    // --- Internos ---

    private Task<Order?> LoadOrderAsync(Guid orderId, CancellationToken ct) =>
        db.Orders.Include(o => o.Items).Include(o => o.Payment)
            .FirstOrDefaultAsync(o => o.Id == orderId, ct);

    private Task<Order?> LoadOrderForStoreAsync(Guid orderId, string storeId, CancellationToken ct) =>
        db.Orders.Include(o => o.Items).Include(o => o.Payment)
            .FirstOrDefaultAsync(o => o.Id == orderId && o.StoreId == storeId, ct);

    private static OrderOperationError? CheckCancellable(Order order, bool isAdmin, string? reason)
    {
        if (OrderStatuses.IsTerminal(order.Status))
            return new OrderOperationError("order_not_cancellable", 400,
                $"O pedido já está {order.Status} e não pode ser cancelado.");
        if (order.Status is OrderStatuses.Ready or OrderStatuses.OutForDelivery)
        {
            if (!isAdmin)
                return new OrderOperationError("forbidden", 403,
                    $"Somente um administrador pode cancelar um pedido {order.Status}.");
            if (string.IsNullOrWhiteSpace(reason))
                return new OrderOperationError("cancellation_reason_required", 400,
                    $"Cancelar um pedido {order.Status} exige justificativa (reason).");
            return null;
        }
        if (order.Status == OrderStatuses.Preparing && !isAdmin)
            return new OrderOperationError("forbidden", 403,
                "Somente um administrador pode cancelar um pedido preparing. O cliente pode cancelar até confirmed.");
        return null;
    }

    /// <summary>
    /// Aplica o cancelamento: estorna se já pago online, muda o status e
    /// publica OrderCancelled — tudo no mesmo SaveChanges (mesma transação).
    /// Pré-condição: a regra de cancelamento já foi validada.
    /// </summary>
    private async Task<(Order? Order, Refund? Refund, OrderOperationError? Error)> ApplyCancellationAsync(
        Order order, string? actorUserId, string? reason, CancellationToken ct)
    {
        Refund? refund = null;
        var paidOnline = order.Payment is not null
            && order.Payment.Status == PaymentStatuses.Approved
            && PaymentMethods.IsOnline(order.Payment.Method)
            && !string.IsNullOrWhiteSpace(order.Payment.MercadoPagoPaymentId);
        if (paidOnline)
        {
            MercadoPagoRefundResult result;
            try
            {
                result = await mercadoPago.RefundPaymentAsync(
                    order.Payment!.MercadoPagoPaymentId!, order.Total, ct);
            }
            catch (MercadoPagoException ex)
            {
                logger.LogWarning(ex, "Estorno falhou p/ pedido {OrderNumber}; cancelamento abortado", order.Number);
                return (null, null, new OrderOperationError("payment_refund_failed", 502,
                    "Não foi possível estornar o pagamento. O pedido não foi cancelado — tente novamente."));
            }
            refund = new Refund
            {
                OrderId = order.Id,
                MercadoPagoPaymentId = order.Payment.MercadoPagoPaymentId,
                Method = order.Payment.Method,
                Amount = order.Total,
                Status = result.Status == "approved" ? RefundStatuses.Approved : RefundStatuses.Failed,
                ProviderRefundId = result.RefundId,
            };
            db.Refunds.Add(refund);
            if (refund.Status != RefundStatuses.Approved)
            {
                logger.LogWarning("Estorno recusado pelo provedor p/ pedido {OrderNumber} (status {Status}); cancelamento abortado",
                    order.Number, result.Status);
                return (null, null, new OrderOperationError("payment_refund_failed", 502,
                    "O provedor recusou o estorno. O pedido não foi cancelado — tente novamente."));
            }
        }

        order.Status = refund is not null ? OrderStatuses.Refunded : OrderStatuses.Cancelled;
        order.CancellationReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        order.CancelledAt = DateTimeOffset.UtcNow;
        order.CancelledByUserId = actorUserId;
        order.UpdatedAt = DateTimeOffset.UtcNow;
        // Fidelidade (S6, US-904): o cancelamento desfaz o que o pedido
        // gerou/consumiu, NA MESMA transação do cancelamento.
        // - selo ganho por este pedido: removido (defensivo — normalmente
        //   impossível, pois selos só existem em pedidos terminais, que não
        //   cancelam; mas um selo inserido por outro caminho não pode ficar
        //   órfão num pedido cancelado);
        // - resgate neste pedido: os 10 selos voltam (limpa RedeemedAt/
        //   RedemptionId) e o registro de resgate é apagado — o cliente pode
        //   resgatar de novo com os selos restaurados.
        var earnedStamp = await db.LoyaltyStamps.FirstOrDefaultAsync(s => s.OrderId == order.Id, ct);
        if (earnedStamp is not null) db.LoyaltyStamps.Remove(earnedStamp);
        var redemption = await db.LoyaltyRedemptions.FirstOrDefaultAsync(r => r.OrderId == order.Id, ct);
        if (redemption is not null)
        {
            var redeemedStamps = await db.LoyaltyStamps
                .Where(s => s.RedemptionId == redemption.Id).ToListAsync(ct);
            foreach (var stamp in redeemedStamps)
            {
                stamp.RedeemedAt = null;
                stamp.RedemptionId = null;
            }
            db.LoyaltyRedemptions.Remove(redemption);
            logger.LogInformation("Resgate {RedemptionId} desfeito no cancelamento do pedido {OrderNumber}: {Count} selos restaurados",
                redemption.Id, order.Number, redeemedStamps.Count);
        }
        AddOutbox("OrderCancelled", order, new
        {
            status = order.Status,
            refunded = refund is not null,
            refundId = refund?.Id,
            reason = order.CancellationReason,
        });
        await tracker.TrackAsync(order, null, ct);
        await db.SaveChangesAsync(ct);
        await tracker.BroadcastAsync(ct);
        logger.LogInformation("Pedido {OrderNumber} cancelado ({Status}){Refund}",
            order.Number, order.Status, refund is null ? "" : " com estorno aprovado");
        return (order, refund, null);
    }

    /// <summary>Aciona o parceiro de entrega (US-602) e registra o Dispatch. Idempotente por pedido.</summary>
    private async Task<Dispatch> DispatchAsync(Order order, CancellationToken ct)
    {
        var existing = await db.Dispatches.FirstOrDefaultAsync(d => d.OrderId == order.Id, ct);
        if (existing is not null) return existing;
        var result = await deliveryPartner.DispatchAsync(order.Id, order.StoreId, order.AddressSnapshot, ct);
        var dispatch = new Dispatch
        {
            OrderId = order.Id,
            Partner = result.Partner,
            TrackingCode = result.TrackingCode,
            Status = result.Status,
        };
        db.Dispatches.Add(dispatch);
        AddOutbox("DeliveryDispatched", order, new
        {
            partner = dispatch.Partner,
            trackingCode = dispatch.TrackingCode,
            status = dispatch.Status,
        });
        return dispatch;
    }

    private void AddOutbox(string type, Order order, object extra)
    {
        var payload = new Dictionary<string, object?>
        {
            ["orderId"] = order.Id,
            ["number"] = order.Number,
            ["storeId"] = order.StoreId,
            ["fulfillment"] = order.Fulfillment,
        };
        foreach (var prop in extra.GetType().GetProperties())
            payload[prop.Name] = prop.GetValue(extra);
        db.OutboxMessages.Add(new OutboxMessage
        {
            Type = type,
            Payload = JsonSerializer.Serialize(payload),
        });
    }
}

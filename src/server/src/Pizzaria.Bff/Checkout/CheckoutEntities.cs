namespace Pizzaria.Bff.Checkout;

/// <summary>
/// Status do pedido (S3, US-402/US-501–US-504; S4, US-505/US-601–US-603/US-1001).
/// Fluxo S3: awaiting_payment → confirmed (via webhook do Mercado Pago, ou
/// direto no pagamento na entrega/retirada). Fluxo S4 (KDS): confirmed →
/// preparing → ready → out_for_delivery (entrega) ou picked_up (retirada).
/// Cancelamento (US-505): cancelled (+ refunded quando houve estorno aprovado).
/// </summary>
public static class OrderStatuses
{
    public const string AwaitingPayment = "awaiting_payment";
    public const string Confirmed = "confirmed";
    public const string Preparing = "preparing";
    public const string Ready = "ready";
    public const string OutForDelivery = "out_for_delivery";
    public const string Delivered = "delivered";
    /// <summary>Cancelado (US-505). Sem estorno, ou estorno não aplicável.</summary>
    public const string Cancelled = "cancelled";
    /// <summary>Cancelado COM estorno aprovado (US-505). Status final do pedido.</summary>
    public const string Refunded = "refunded";
    /// <summary>Retirado no balcão (US-603). Status final do pedido de retirada.</summary>
    public const string PickedUp = "picked_up";

    /// <summary>Status finais: o pedido não muda mais de estado.</summary>
    public static readonly string[] Terminal = [Cancelled, Refunded, Delivered, PickedUp];
    public static bool IsTerminal(string status) =>
        Terminal.Contains(status, StringComparer.Ordinal);
}

/// <summary>
/// Métodos de pagamento (S3). "pix" e "card" são online via Mercado Pago;
/// "cash_on_delivery" e "card_on_delivery" são pagos na entrega/retirada
/// (US-504) e confirmam o pedido na hora, sem passar pelo Mercado Pago.
/// </summary>
public static class PaymentMethods
{
    public const string Pix = "pix";
    public const string Card = "card";
    public const string CashOnDelivery = "cash_on_delivery";
    public const string CardOnDelivery = "card_on_delivery";

    public static readonly string[] All = [Pix, Card, CashOnDelivery, CardOnDelivery];
    public static bool IsValid(string? method) =>
        method is not null && All.Contains(method, StringComparer.Ordinal);
    /// <summary>Online (via Mercado Pago) ou na entrega/retirada.</summary>
    public static bool IsOnline(string method) => method is Pix or Card;
}

/// <summary>
/// Status do pagamento. "pending" = aguardando (Pix gerado aguardando
/// pagamento, cartão aguardando confirmação via webhook, ou pagamento na
/// entrega ainda não realizado). "approved" = aprovado pelo Mercado Pago
/// (ou, no caso de pagamento na entrega, NUNCA é marcado aqui — a
/// confirmação da entrega é trabalho de S4). "rejected" = recusado pelo
/// Mercado Pago (pedido segue awaiting_payment; o cliente pode tentar de novo).
/// </summary>
public static class PaymentStatuses
{
    public const string Pending = "pending";
    public const string Approved = "approved";
    public const string Rejected = "rejected";
}

/// <summary>
/// Pedido (S3, US-402). Guarda snapshot dos itens no momento da criação
/// (OrderItem) — o carrinho é consumido/esvaziado na criação, e mudanças
/// posteriores de preço/catálogo não alteram o pedido.
/// Number é legível ("20261205-0001"): prefixo AAAAMMDD + sequencial do dia
/// (contagem de pedidos do dia + 1). PROVISÓRIO: sem lock/sequence, dois
/// pedidos simultâneos no mesmo dia podem colidir no número — em produção
/// usar sequence do banco ou lock; o Number NÃO é chave (a chave é o Id).
/// </summary>
public sealed class Order
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Número legível do pedido (ex.: "20261205-0001"). Não é chave.</summary>
    public required string Number { get; set; }
    public required Guid UserId { get; set; }
    public required string StoreId { get; set; }
    /// <summary>"delivery" | "pickup".</summary>
    public required string Fulfillment { get; set; }
    /// <summary>Status — ver <see cref="OrderStatuses"/>.</summary>
    public required string Status { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DeliveryFee { get; set; }
    public decimal Total { get; set; }
    /// <summary>ETA em minutos (valor central; o rótulo vai em EtaLabel).</summary>
    public int EtaMinutes { get; set; }
    /// <summary>Rótulo exibido ao cliente, ex.: "40–60 min" ou "25 min".</summary>
    public required string EtaLabel { get; set; }
    /// <summary>Endereço de entrega (só p/ delivery). Null p/ retirada.</summary>
    public Guid? AddressId { get; set; }
    /// <summary>Snapshot do endereço no momento do pedido (p/ exibição).</summary>
    public string? AddressSnapshot { get; set; }
    /// <summary>
    /// Código de retirada de 4 dígitos (US-603, S4). Só p/ fulfillment "pickup",
    /// gerado na criação do pedido; único entre pedidos de retirada ativos
    /// (ver CheckoutService). Exposto SÓ ao cliente dono (GET /api/orders/{id})
    /// e ao atendente/KDS (fila/detalhe/comanda). Nunca vai na lista de pedidos.
    /// </summary>
    public string? PickupCode { get; set; }
    /// <summary>Motivo do cancelamento (US-505), quando cancelado.</summary>
    public string? CancellationReason { get; set; }
    public DateTimeOffset? CancelledAt { get; set; }
    /// <summary>Quem cancelou (Guid do usuário ou "demo-admin"). Null se não cancelado.</summary>
    public string? CancelledByUserId { get; set; }
    /// <summary>
    /// Desconto da promoção automática aplicada no checkout (S5, US-801).
    /// 0 quando nenhuma promoção se aplicou. O total do pedido já o reflete.
    /// </summary>
    public decimal PromotionDiscount { get; set; }
    /// <summary>
    /// Desconto do cupom aplicado no checkout (S5, US-802). Só percent/fixed
    /// entram aqui: frete grátis zera o DeliveryFee e NÃO soma neste campo
    /// (o valor da taxa dispensada aparece no snapshot de descontos).
    /// </summary>
    public decimal CouponDiscount { get; set; }
    /// <summary>Código do cupom usado (normalizado, maiúsculas) — null sem cupom.</summary>
    public string? CouponCode { get; set; }
    /// <summary>Promoção automática aplicada — null sem promoção.</summary>
    public Guid? PromotionId { get; set; }
    /// <summary>
    /// Desconto da fidelidade aplicado no checkout (S6, US-903 — D2).
    /// Total da pizza resgatada (base G + borda de requeijão). 0 sem resgate.
    /// O total do pedido já o reflete.
    /// </summary>
    public decimal LoyaltyDiscount { get; set; }
    /// <summary>Resgate que gerou o desconto (S6, US-903) — null sem resgate.</summary>
    public Guid? LoyaltyRedemptionId { get; set; }
    /// <summary>
    /// Snapshot JSON da lista de descontos aplicados (S5, US-801/US-802):
    /// [{kind:"promotion"|"coupon", name, code?, amount}]. Congela o que foi
    /// aplicado na criação (nome da promoção, taxa dispensada pelo frete
    /// grátis), como o snapshot de itens — o DTO do pedido lê daqui.
    /// S6 (US-903): o resgate entra como {kind:"loyalty",
    /// name:"Pizza grátis (fidelidade)", amount}.
    /// </summary>
    public string? DiscountsJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<OrderItem> Items { get; set; } = [];
    public Payment? Payment { get; set; }
}

/// <summary>Item do pedido — snapshot congelado na criação (S3, US-402).</summary>
public sealed class OrderItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid OrderId { get; set; }
    /// <summary>Id do CartItem de origem (p/ rastreabilidade; o carrinho é apagado).</summary>
    public required Guid CartItemId { get; set; }
    /// <summary>Descrição legível, ex.: "Pizza G meio a meio Margherita + Calabresa, borda Catupiry".</summary>
    public required string Description { get; set; }
    public int Quantity { get; set; } = 1;
    /// <summary>Preço unitário RECALCULADO pelo servidor no checkout (nunca o do cliente).</summary>
    public decimal UnitPrice { get; set; }
    public Order? Order { get; set; }
}

/// <summary>
/// Pagamento do pedido (S3, US-501–US-504).
/// NUNCA guarda dados completos de cartão: o BFF só recebe o token
/// (MercadoPago.js tokeniza no front); CardLastFour guarda no máximo os
/// últimos 4 dígitos, e só se o provedor os devolver.
/// </summary>
public sealed class Payment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid OrderId { get; set; }
    /// <summary>Método — ver <see cref="PaymentMethods"/>.</summary>
    public required string Method { get; set; }
    /// <summary>Status — ver <see cref="PaymentStatuses"/>.</summary>
    public required string Status { get; set; }
    /// <summary>Id do pagamento no Mercado Pago (só p/ pix/card online).</summary>
    public string? MercadoPagoPaymentId { get; set; }
    /// <summary>QR Code Pix em base64 (só pix online).</summary>
    public string? PixQrCode { get; set; }
    /// <summary>Pix copia e cola (só pix online).</summary>
    public string? PixCopyPaste { get; set; }
    /// <summary>Expiração do Pix (só pix online; fake: 30 min).</summary>
    public DateTimeOffset? PixExpiresAt { get; set; }
    /// <summary>"Troco para quanto?" (só dinheiro na entrega — US-504).</summary>
    public decimal? ChangeFor { get; set; }
    /// <summary>Últimos 4 dígitos do cartão, se o provedor devolver. Nunca número/CVV.</summary>
    public string? CardLastFour { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Order? Order { get; set; }
}

/// <summary>
/// Estorno de um pagamento (S4, US-505). Registrado quando o cancelamento
/// de um pedido JÁ PAGO exige devolver o valor ao cliente (Pix ou cartão
/// online via Mercado Pago). Pedido pago na entrega/retirada (dinheiro ou
/// maquininha, Payment pendente) NÃO gera Refund — não há valor a devolver.
/// O estorno é feito ANTES de persistir o cancelamento: se o provedor falhar,
/// o pedido NÃO é cancelado (o cliente/admin pode tentar de novo).
/// Status: "approved" (estornado) | "failed" (tentativa recusada pelo provedor).
/// </summary>
public sealed class Refund
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid OrderId { get; set; }
    /// <summary>Id do pagamento no Mercado Pago estornado (null se não houver).</summary>
    public string? MercadoPagoPaymentId { get; set; }
    /// <summary>Método estornado: "pix" | "card" (ver <see cref="PaymentMethods"/>).</summary>
    public required string Method { get; set; }
    /// <summary>Valor estornado — sempre o total do pedido (estorno integral).</summary>
    public decimal Amount { get; set; }
    /// <summary>Status — ver <see cref="RefundStatuses"/>.</summary>
    public required string Status { get; set; }
    /// <summary>Id do estorno no provedor (fake: "fake-refund-...").</summary>
    public string? ProviderRefundId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Order? Order { get; set; }
}

/// <summary>Status do estorno (S4, US-505).</summary>
public static class RefundStatuses
{
    public const string Approved = "approved";
    public const string Failed = "failed";
}

/// <summary>
/// Evento da linha do tempo do pedido (S5, US-701). Um registro por mudança
/// de status (criação, webhook confirm, KDS accept/advance, pickup confirm,
/// cancel, eventos de entrega), gravado NA MESMA transação da mudança (mesmo
/// SaveChanges) — ver OrderStatusTracker. A ordem do fluxo é a ordem
/// cronológica (At); empates preservam a ordem de inserção.
/// </summary>
public sealed class OrderEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid OrderId { get; set; }
    /// <summary>Status após a mudança — ver <see cref="OrderStatuses"/>.</summary>
    public required string Status { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public Order? Order { get; set; }
}

/// <summary>Rótulos em português da linha do tempo (S5, US-701).</summary>
public static class OrderStatusLabels
{
    public static string LabelFor(string status) => status switch
    {
        OrderStatuses.AwaitingPayment => "Pagamento pendente",
        OrderStatuses.Confirmed => "Pedido confirmado",
        OrderStatuses.Preparing => "Em preparo",
        OrderStatuses.Ready => "Pronto",
        OrderStatuses.OutForDelivery => "Saiu para entrega",
        OrderStatuses.Delivered => "Entregue",
        OrderStatuses.PickedUp => "Retirado no balcão",
        OrderStatuses.Cancelled => "Cancelado",
        OrderStatuses.Refunded => "Cancelado e estornado",
        _ => status,
    };
}

/// <summary>
/// Notificação de webhook do Mercado Pago já processada (S3, US-503).
/// A unicidade de MercadoPagoPaymentId garante a idempotência: reprocessar
/// o mesmo payment id retorna 200 sem mudar nada.
/// </summary>
public sealed class ProcessedWebhook
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Id do pagamento no Mercado Pago (data.id do payload). Único.</summary>
    public required string MercadoPagoPaymentId { get; set; }
    public Guid? OrderId { get; set; }
    /// <summary>Resultado: "confirmed" | "already_processed" | "already_confirmed" | "rejected" | "payment_not_found" | "unknown_payment" | "ignored".</summary>
    public required string Result { get; set; }
    public DateTimeOffset ReceivedAt { get; set; } = DateTimeOffset.UtcNow;
}

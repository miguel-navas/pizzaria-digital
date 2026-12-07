namespace Pizzaria.Bff.Delivery;

/// <summary>
/// Zona de entrega de uma loja (S4, US-601). Uma loja tem N zonas, cada uma
/// um intervalo de distância [MinKm, MaxKm] (km, haversine loja→endereço)
/// com uma taxa fixa. Zonas da mesma loja NÃO podem se sobrepor (só se tocar
/// no limite, ex.: 0–3 e 3–6); a validação vive em DeliveryZoneService.
/// Seed: reaproveita EXATAMENTE as regras provisórias da S3 (0–3 km R$ 5,00;
/// 3–6 km R$ 8,00; acima de 6 km fora da área) — nenhum outro valor foi
/// inventado; tudo continua PROVISÓRIO, a confirmar com a operação.
/// </summary>
public sealed class DeliveryZone
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string StoreId { get; set; }
    /// <summary>Km mínimo (inclusivo) do intervalo.</summary>
    public double MinKm { get; set; }
    /// <summary>Km máximo (inclusivo) do intervalo.</summary>
    public double MaxKm { get; set; }
    public decimal Fee { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Seed das zonas (S4, US-601): as regras provisórias da S3, por loja.</summary>
public static class DeliveryZoneSeed
{
    public static readonly DeliveryZone[] Zones =
    [
        new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111101"), StoreId = "centro", MinKm = 0, MaxKm = 3, Fee = 5.00m, Active = true },
        new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111102"), StoreId = "centro", MinKm = 3, MaxKm = 6, Fee = 8.00m, Active = true },
        new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111103"), StoreId = "jardins", MinKm = 0, MaxKm = 3, Fee = 5.00m, Active = true },
        new() { Id = Guid.Parse("11111111-1111-1111-1111-111111111104"), StoreId = "jardins", MinKm = 3, MaxKm = 6, Fee = 8.00m, Active = true },
    ];
}

/// <summary>Status do acionamento do parceiro de entrega (S4, US-602).</summary>
public static class DispatchStatuses
{
    public const string Dispatched = "dispatched";
    public const string InTransit = "in_transit";
    public const string Delivered = "delivered";
    public const string Failed = "failed";
}

/// <summary>
/// Acionamento do parceiro de entrega (S4, US-602). Um por pedido de entrega
/// (OrderId único): criado automaticamente quando o pedido fica "ready"
/// (KDS → advance). Guarda o parceiro, o código de rastreio (fake em dev) e
/// o status do acionamento. O rastreamento detalhado (posição do entregador,
/// ETA ao vivo) é S5 — aqui só o acionamento e o status.
/// </summary>
public sealed class Dispatch
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid OrderId { get; set; }
    /// <summary>Nome do parceiro (fake: "EntregaFake"). Nenhum parceiro real.</summary>
    public required string Partner { get; set; }
    /// <summary>Código de rastreio devolvido pelo parceiro (fake em dev).</summary>
    public required string TrackingCode { get; set; }
    /// <summary>Status — ver <see cref="DispatchStatuses"/>.</summary>
    public required string Status { get; set; }
    /// <summary>Tipo da prova de entrega (S5, US-702): "signature"|"photo"|"code".</summary>
    public string? ProofType { get; set; }
    /// <summary>Detalhe da prova (ex.: nome de quem assinou, URL da foto, código).</summary>
    public string? ProofDetail { get; set; }
    /// <summary>Quando a entrega foi confirmada (evento "delivered").</summary>
    public DateTimeOffset? DeliveredAt { get; set; }
    public DateTimeOffset RequestedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public Checkout.Order? Order { get; set; }
}

/// <summary>
/// Evento do parceiro de entrega (S5, US-702). Um por tipo por pedido
/// (idempotente: um segundo "delivered" não cria outro registro nem muda
/// nada). "collected" = o entregador retirou o pedido na loja;
/// "delivered" = entregue ao cliente, com prova (ProofType/ProofDetail).
/// </summary>
public sealed class DeliveryEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid DispatchId { get; set; }
    public required Guid OrderId { get; set; }
    /// <summary>"collected" | "delivered".</summary>
    public required string Event { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Tipo da prova de entrega ("signature"|"photo"|"code") — só em "delivered" na prática.</summary>
    public string? ProofType { get; set; }
    /// <summary>Detalhe da prova.</summary>
    public string? ProofDetail { get; set; }
    public Dispatch? Dispatch { get; set; }
}

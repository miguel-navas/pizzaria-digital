namespace Pizzaria.Bff.Delivery;

/// <summary>Resultado do acionamento do parceiro de entrega.</summary>
public sealed record DeliveryDispatchResult(string Partner, string TrackingCode, string Status);

/// <summary>
/// Cliente do parceiro de entrega terceirizado (S4, US-602 — D5).
/// NENHUM parceiro real existe: não há credencial, URL nem contrato real.
/// Em dev o DI registra o fake; o cliente real é trabalho futuro (quando
/// houver parceiro e credenciais, implementar esta interface).
/// </summary>
public interface IDeliveryPartnerClient
{
    /// <summary>Aciona a coleta/entrega de um pedido pronto. Nunca lança em dev (o fake sempre responde).</summary>
    Task<DeliveryDispatchResult> DispatchAsync(Guid orderId, string storeId, string? addressSnapshot, CancellationToken ct);
}

/// <summary>
/// Parceiro de entrega fake (dev, S4 US-602). Não chama ninguém: registra o
/// acionamento (log) e devolve parceiro "EntregaFake", código de rastreio
/// "FAKE-&lt;8 caracteres&gt;" e status "dispatched". Nenhum entregador real
/// é acionado e nenhum dinheiro se move.
/// </summary>
public sealed class FakeDeliveryPartnerClient(ILogger<FakeDeliveryPartnerClient> logger) : IDeliveryPartnerClient
{
    public const string PartnerName = "EntregaFake";

    public Task<DeliveryDispatchResult> DispatchAsync(Guid orderId, string storeId, string? addressSnapshot, CancellationToken ct)
    {
        var tracking = "FAKE-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        logger.LogInformation("Parceiro de entrega (FAKE) acionado: pedido {OrderId}, loja {StoreId}, rastreio {TrackingCode}",
            orderId, storeId, tracking);
        return Task.FromResult(new DeliveryDispatchResult(PartnerName, tracking, DispatchStatuses.Dispatched));
    }
}

using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Loyalty;

/// <summary>
/// Selo de fidelidade (S5, US-901 — D2). 1 selo por pedido concluído
/// (delivered ou picked_up), NUNCA 2: OrderId é único e o crédito checa
/// antes de inserir. Resgate NÃO existe nesta sprint (S6/US-903).
/// </summary>
public sealed class LoyaltyStamp
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    /// <summary>Pedido que gerou o selo. Único (1 selo por pedido — D2).</summary>
    public required Guid OrderId { get; set; }
    public DateTimeOffset EarnedAt { get; set; } = DateTimeOffset.UtcNow;
    /// <summary>Origem: "order_completed".</summary>
    public string Source { get; set; } = "order_completed";
}

/// <summary>
/// Fidelidade (S5, US-901/US-902). Meta: 10 selos = 1 pizza grátis (o
/// RESGATE é S6/US-903 e NÃO existe aqui — só acúmulo e consulta).
/// O crédito acontece NA MESMA transação da conclusão do pedido (o método
/// só adiciona a linha; quem chama faz o SaveChanges junto com a mudança
/// de status). Não depende de consumidor de outbox (não existe).
/// </summary>
public sealed class LoyaltyService(AppDbContext db, ILogger<LoyaltyService> logger)
{
    /// <summary>Selos para a cortesia (D2).</summary>
    public const int Goal = 10;

    /// <summary>
    /// Credita 1 selo se o pedido está delivered ou picked_up e ainda não
    /// tem selo. Idempotente: a segunda chamada não duplica (checa antes;
    /// o índice único em OrderId é o backstop no Postgres). NÃO salva —
    /// o chamador persiste junto com a mudança de status.
    /// </summary>
    public async Task<bool> CreditForOrderAsync(Order order, CancellationToken ct)
    {
        if (order.Status is not (OrderStatuses.Delivered or OrderStatuses.PickedUp))
            return false;
        if (await db.LoyaltyStamps.AnyAsync(s => s.OrderId == order.Id, ct))
            return false;
        db.LoyaltyStamps.Add(new LoyaltyStamp
        {
            UserId = order.UserId,
            OrderId = order.Id,
            EarnedAt = DateTimeOffset.UtcNow,
            Source = "order_completed",
        });
        logger.LogInformation("Selo de fidelidade creditado: pedido {OrderNumber} ({Status})",
            order.Number, order.Status);
        return true;
    }

    public Task<int> CountAsync(Guid userId, CancellationToken ct) =>
        db.LoyaltyStamps.CountAsync(s => s.UserId == userId, ct);

    public Task<List<LoyaltyStamp>> ListAsync(Guid userId, CancellationToken ct) =>
        db.LoyaltyStamps.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.EarnedAt)
            .ToListAsync(ct);
}

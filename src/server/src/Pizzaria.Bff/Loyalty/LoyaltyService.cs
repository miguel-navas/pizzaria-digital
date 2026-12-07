using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Loyalty;

/// <summary>
/// Selo de fidelidade (S5, US-901 — D2). 1 selo por pedido concluído
/// (delivered ou picked_up), NUNCA 2: OrderId é único e o crédito checa
/// antes de inserir.
/// Resgate (S6, US-903): o selo consumido ganha RedeemedAt + RedemptionId.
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
    /// <summary>
    /// Quando o selo foi consumido por um resgate (S6, US-903). Null = selo
    /// disponível p/ resgate. O cancelamento do pedido resgatado restaura
    /// (limpa RedeemedAt/RedemptionId — ver OrderOperationsService).
    /// </summary>
    public DateTimeOffset? RedeemedAt { get; set; }
    /// <summary>Resgate que consumiu o selo (S6, US-903). Null = não resgatado.</summary>
    public Guid? RedemptionId { get; set; }
}

/// <summary>
/// Resgate da pizza grátis (S6, US-903 — D2). 1 registro por pedido
/// resgatado: 10 selos consumidos, 1 pizza G de 1 sabor com borda de
/// requeijão, frete pago (D2). OrderId é único (1 resgate por pedido).
/// O registro é apagado se o pedido for cancelado (e os selos, restaurados).
/// </summary>
public sealed class LoyaltyRedemption
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    /// <summary>Pedido do resgate. Único (1 resgate por pedido).</summary>
    public required Guid OrderId { get; set; }
    /// <summary>Selos consumidos — sempre 10 (meta D2).</summary>
    public int StampsUsed { get; set; } = 10;
    /// <summary>Id do sabor resgatado (MenuItem.Id).</summary>
    public required string FlavorId { get; set; }
    /// <summary>Nome do sabor resgatado (snapshot).</summary>
    public required string FlavorName { get; set; }
    public required string StoreId { get; set; }
    public DateTimeOffset RedeemedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Fidelidade (S5, US-901/US-902; S6, US-903/US-904). Meta: 10 selos =
/// 1 pizza grátis (o RESGATE é S6/US-903).
/// O crédito acontece NA MESMA transação da conclusão do pedido (o método
/// só adiciona a linha; quem chama faz o SaveChanges junto com a mudança
/// de status). Não depende de consumidor de outbox (não existe).
///
/// TRANSFERÊNCIA: NÃO EXISTE transferência de selos entre contas (US-904)
/// — não há endpoint de transferência, e o resgate usa SOMENTE os selos do
/// usuário autenticado (CheckoutService valida os 10 selos do próprio
/// usuário). Selos não podem ser emprestados, doados ou movidos.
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
    ///
    /// Antifraude (S6, US-904): guarda de CPF cruzado entre contas — se o
    /// CPF do dono do pedido já tem um selo DE OUTRA CONTA p/ este mesmo
    /// pedido, não credita (return false). O índice único em OrderId já
    /// impediria o segundo selo no banco; a guarda evita a exceção e deixa
    /// o comportamento explícito. Sem CPF no perfil, a guarda não se aplica.
    /// </summary>
    public async Task<bool> CreditForOrderAsync(Order order, CancellationToken ct)
    {
        if (order.Status is not (OrderStatuses.Delivered or OrderStatuses.PickedUp))
            return false;
        if (await db.LoyaltyStamps.AnyAsync(s => s.OrderId == order.Id, ct))
            return false;
        if (await HasCrossAccountStampAsync(order, ct))
        {
            logger.LogWarning("Selo NÃO creditado: pedido {OrderNumber} já tem selo de outra conta com o mesmo CPF", order.Number);
            return false;
        }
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

    /// <summary>
    /// Antifraude (US-904): true quando outra conta com o mesmo CPF do dono
    /// do pedido já tem selo p/ este pedido. Sem CPF, false.
    /// </summary>
    private async Task<bool> HasCrossAccountStampAsync(Order order, CancellationToken ct)
    {
        var cpf = await db.AppUsers.AsNoTracking()
            .Where(u => u.Id == order.UserId)
            .Select(u => u.Cpf)
            .FirstOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(cpf)) return false;
        var otherUserIds = await db.AppUsers.AsNoTracking()
            .Where(u => u.Cpf == cpf && u.Id != order.UserId)
            .Select(u => u.Id)
            .ToListAsync(ct);
        if (otherUserIds.Count == 0) return false;
        return await db.LoyaltyStamps.AnyAsync(
            s => s.OrderId == order.Id && otherUserIds.Contains(s.UserId), ct);
    }

    public Task<int> CountAsync(Guid userId, CancellationToken ct) =>
        db.LoyaltyStamps.CountAsync(s => s.UserId == userId, ct);

    /// <summary>Selos ainda disponíveis p/ resgate (não consumidos — S6, US-903).</summary>
    public Task<int> CountAvailableAsync(Guid userId, CancellationToken ct) =>
        db.LoyaltyStamps.CountAsync(s => s.UserId == userId && s.RedeemedAt == null, ct);

    public Task<List<LoyaltyStamp>> ListAsync(Guid userId, CancellationToken ct) =>
        db.LoyaltyStamps.AsNoTracking()
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.EarnedAt)
            .ToListAsync(ct);

    // --- Resgate (S6, US-903) ---

    /// <summary>
    /// Sabores resgatáveis da loja: itens disponíveis do cardápio p/ os quais
    /// existe uma promoção ativa que casa com a regra do resgate (ver
    /// MatchesRedemption). O preço devolvido é o preço base do cardápio (M);
    /// o resgate em si é sempre pizza G + borda de requeijão (o desconto é
    /// o total da pizza — ver CheckoutService).
    /// </summary>
    public async Task<List<MenuItem>> RedeemableFlavorsAsync(string storeId, DateTimeOffset now, CancellationToken ct)
    {
        var flavors = await db.MenuItems.AsNoTracking()
            .Where(m => m.StoreId == storeId && m.Available)
            .OrderBy(m => m.Name)
            .ToListAsync(ct);
        var promos = await LoadActivePromotionsAsync(storeId, now, ct);
        return flavors.Where(f => promos.Any(p => MatchesRedemption(p, f, now))).ToList();
    }

    /// <summary>Um sabor é resgatável quando existe promoção ativa que casa com a regra do resgate.</summary>
    public async Task<bool> IsFlavorRedeemableAsync(string storeId, string flavorId, DateTimeOffset now, CancellationToken ct)
    {
        var flavor = await db.MenuItems.AsNoTracking()
            .FirstOrDefaultAsync(m => m.StoreId == storeId && m.Id == flavorId, ct);
        if (flavor is null) return false;
        var promos = await LoadActivePromotionsAsync(storeId, now, ct);
        return promos.Any(p => MatchesRedemption(p, flavor, now));
    }

    private Task<List<Promotion>> LoadActivePromotionsAsync(string storeId, DateTimeOffset now, CancellationToken ct) =>
        db.Promotions.AsNoTracking()
            .Where(p => p.StoreId == storeId && p.Active && p.ValidFrom <= now && now <= p.ValidTo)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Regra de elegibilidade do resgate (S6, US-903): a promoção precisa ter
    /// Category IGUAL à categoria do sabor (null NÃO casa — o resgate exige
    /// uma promoção escopada p/ a categoria do sabor), Size null ou "G", e
    /// Weekdays null ou contendo o dia de hoje (0=domingo, em UTC — igual ao
    /// motor de promoções, PromotionEngine).
    /// </summary>
    private static bool MatchesRedemption(Promotion promo, MenuItem flavor, DateTimeOffset now)
    {
        if (promo.Category is null
            || !string.Equals(promo.Category, flavor.Category, StringComparison.OrdinalIgnoreCase))
            return false;
        if (promo.Size is not null && !string.Equals(promo.Size, "G", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!string.IsNullOrWhiteSpace(promo.Weekdays))
        {
            var today = (int)now.DayOfWeek; // 0 = domingo
            var days = promo.Weekdays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (!days.Any(d => int.TryParse(d, out var day) && day == today)) return false;
        }
        return true;
    }
}

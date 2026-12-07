using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Promotions;

/// <summary>Um item do carrinho (ou do cardápio) avaliado pelo motor de promoções.</summary>
public sealed record PromotionCartItem(
    /// <summary>"pizza" | "product".</summary>
    string Kind,
    /// <summary>Tamanho da pizza ("P"|"M"|"G"); null p/ produto avulso.</summary>
    string? Size,
    /// <summary>
    /// Categorias do item: pizza → categoria de cada sabor (meio a meio tem
    /// 2); produto avulso → [Kind do produto] ("bebida"|"entrada"|"sobremesa").
    /// </summary>
    List<string> Categories,
    decimal UnitPrice,
    int Quantity)
{
    public decimal Total => UnitPrice * Quantity;
}

/// <summary>Melhor promoção aplicável + o desconto que ela dá.</summary>
public sealed record PromotionEvaluation(Promotion Promotion, decimal Amount, decimal EligibleSubtotal);

/// <summary>
/// Motor de promoções automáticas (S5, US-801).
///
/// Regras (decididas e documentadas aqui):
/// - a promoção vale quando: ativa + dentro de [ValidFrom, ValidTo] +
///   weekday bate (Weekdays null = qualquer dia; 0=domingo) + existe ao
///   menos 1 item elegível no carrinho;
/// - item elegível: Size da promoção null ou igual ao Size da pizza
///   (produto avulso NUNCA entra em promoção por Size — não tem tamanho) E
///   Category da promoção null ou presente nas categorias do item (pizza:
///   categoria de QUALQUER sabor — meio a meio com um sabor da categoria
///   já é elegível; produto: Category casa com o Kind do produto);
/// - desconto: "percent" sobre o subtotal dos itens elegíveis; "fixed"
///   sobre o subtotal total (limitado ao subtotal);
/// - melhor promoção = maior desconto; desempate: a mais antiga (CreatedAt).
/// - o motor NÃO cria seed nem muda preços: sem promoção aplicável, o
///   desconto é 0 e os totais ficam idênticos aos atuais.
/// </summary>
public sealed class PromotionEngine(AppDbContext db)
{
    /// <summary>Melhor promoção aplicável ao carrinho (null = nenhuma).</summary>
    public async Task<PromotionEvaluation?> BestForCartAsync(
        string storeId, List<PromotionCartItem> items, DateTimeOffset at, CancellationToken ct)
    {
        var promos = await LoadActiveAsync(storeId, at, ct);
        PromotionEvaluation? best = null;
        foreach (var promo in promos)
        {
            var eval = Evaluate(promo, items);
            if (eval is null) continue;
            // Desempate pela mais antiga: promos já vêm ordenadas por
            // CreatedAt, e só troca quando o desconto é MAIOR.
            if (best is null || eval.Amount > best.Amount) best = eval;
        }
        return best;
    }

    /// <summary>
    /// Melhor promoção aplicável a UM item do cardápio (p/ o preço riscado
    /// do menu). O preço exibido no cardápio é o preço base (tamanho M),
    /// então a avaliação usa Size "M": promoções por Size P/G não afetam
    /// o preço riscado do menu (afetam o checkout, com o tamanho escolhido).
    /// </summary>
    public async Task<PromotionEvaluation?> BestForMenuItemAsync(
        string storeId, MenuItem item, DateTimeOffset at, CancellationToken ct)
    {
        var input = new PromotionCartItem("pizza", "M", [item.Category], item.Price, 1);
        return await BestForCartAsync(storeId, [input], at, ct);
    }

    private async Task<List<Promotion>> LoadActiveAsync(string storeId, DateTimeOffset at, CancellationToken ct)
    {
        var promos = await db.Promotions.AsNoTracking()
            .Where(p => p.StoreId == storeId && p.Active && p.ValidFrom <= at && at <= p.ValidTo)
            .OrderBy(p => p.CreatedAt)
            .ToListAsync(ct);
        // Weekdays é texto ("1,2,3"); o filtro roda em memória p/ valer
        // igual no InMemory e no Postgres.
        return promos.Where(p => WeekdayMatches(p.Weekdays, at)).ToList();
    }

    private static bool WeekdayMatches(string? weekdays, DateTimeOffset at)
    {
        if (string.IsNullOrWhiteSpace(weekdays)) return true;
        var today = (int)at.DayOfWeek; // 0 = domingo
        return weekdays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(part => int.TryParse(part, out var day) && day == today);
    }

    private static PromotionEvaluation? Evaluate(Promotion promo, List<PromotionCartItem> items)
    {
        var subtotal = items.Sum(i => i.Total);
        var eligible = items.Where(i => IsEligible(promo, i)).ToList();
        if (eligible.Count == 0) return null;
        var eligibleSubtotal = eligible.Sum(i => i.Total);
        decimal amount = promo.DiscountType switch
        {
            PromotionTypes.Percent =>
                decimal.Round(eligibleSubtotal * promo.DiscountValue / 100m, 2, MidpointRounding.AwayFromZero),
            PromotionTypes.Fixed => Math.Min(promo.DiscountValue, subtotal),
            _ => 0m,
        };
        if (amount <= 0) return null;
        return new PromotionEvaluation(promo, amount, eligibleSubtotal);
    }

    private static bool IsEligible(Promotion promo, PromotionCartItem item)
    {
        // Promoção por Size só vale p/ pizza (produto avulso não tem tamanho).
        if (promo.Size is not null)
        {
            if (item.Kind != "pizza") return false;
            if (!string.Equals(promo.Size, item.Size, StringComparison.OrdinalIgnoreCase)) return false;
        }
        if (promo.Category is not null
            && !item.Categories.Contains(promo.Category, StringComparer.OrdinalIgnoreCase)) return false;
        return true;
    }
}

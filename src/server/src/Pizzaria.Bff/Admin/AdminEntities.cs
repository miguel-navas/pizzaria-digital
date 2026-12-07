namespace Pizzaria.Bff.Admin;

/// <summary>
/// Promoção de uma loja (S4, US-1002; escopo por item/categoria/tamanho e
/// motor de aplicação no checkout em S5, US-801). Desenho:
/// - tipo "percent": desconto percentual (0 &lt; valor &le; 100) sobre o
///   subtotal dos itens elegíveis;
/// - tipo "fixed": desconto fixo em R$ (&gt; 0) sobre o subtotal total
///   (limitado ao subtotal), desde que haja ao menos 1 item elegível;
/// - validade: [ValidFrom, ValidTo] + flag Active. Só vale quando ativa E
///   dentro da validade;
/// - escopo (US-801): Weekdays (0=domingo, null = qualquer dia), Size
///   ("P"|"M"|"G", null = qualquer — só pizzas entram em promoção por Size)
///   e Category (categoria do sabor, ou Kind do produto avulso; null =
///   qualquer). O motor (PromotionEngine) escolhe a melhor promoção
///   aplicável (maior desconto; desempate: a mais antiga) e o checkout a
///   aplica — ver CheckoutService.
/// </summary>
public sealed class Promotion
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string StoreId { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    /// <summary>"percent" | "fixed".</summary>
    public required string DiscountType { get; set; }
    /// <summary>Percentual (0–100) ou valor fixo em R$ (&gt; 0), conforme o tipo.</summary>
    public decimal DiscountValue { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidTo { get; set; }
    public bool Active { get; set; } = true;
    /// <summary>
    /// Dias da semana em que a promoção vale (S5, US-801): "1,2,3,4,5,6,0"
    /// com 0=domingo; null = qualquer dia. O motor (PromotionEngine) casa
    /// com o DayOfWeek da data do checkout (UTC).
    /// </summary>
    public string? Weekdays { get; set; }
    /// <summary>Tamanho da pizza ("P"|"M"|"G"); null = qualquer tamanho.</summary>
    public string? Size { get; set; }
    /// <summary>
    /// Categoria do item ("salgada"|"doce"|"vegetariana"); null = qualquer.
    /// Em pizza, casa com a categoria do sabor (meio a meio: qualquer sabor);
    /// em produto avulso, casa com o Kind ("bebida"|"entrada"|"sobremesa").
    /// </summary>
    public string? Category { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Tipos de desconto da promoção (S4, US-1002).</summary>
public static class PromotionTypes
{
    public const string Percent = "percent";
    public const string Fixed = "fixed";
    public static readonly string[] All = [Percent, Fixed];
}

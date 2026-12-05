namespace Pizzaria.Bff.Admin;

/// <summary>
/// Promoção de uma loja (S4, US-1002). Desenho mínimo, documentado:
/// - tipo "percent": desconto percentual (0 &lt; valor &le; 100) sobre o pedido;
/// - tipo "fixed": desconto fixo em R$ (&gt; 0) sobre o pedido;
/// - validade: [ValidFrom, ValidTo] + flag Active. Só vale quando ativa E
///   dentro da validade (o GET público já filtra).
/// - SEM escopo por item/categoria nesta sprint (aplica-se ao pedido todo
///   quando o motor de promoções chegar, em S5/US-801). O campo não existe
///   para não fingir um recorte que o checkout não aplica.
/// NESTA SPRINT a promoção é SÓ cadastro e consulta: o checkout NÃO aplica
/// desconto (o motor de promoções é S5). Criar a promoção não muda nenhum
/// preço — documentado para não gerar expectativa no front.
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

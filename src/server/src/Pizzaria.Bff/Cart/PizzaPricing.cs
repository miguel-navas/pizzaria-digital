namespace Pizzaria.Bff.Carts;

/// <summary>
/// Precificação do montador de pizza (S2 — US-301–US-304).
/// SERVIÇO DE DOMÍNIO: todo cálculo de preço de pizza vive aqui, NUNCA no
/// controller/endpoint. O preço do cliente é sempre ignorado — o servidor é
/// a única fonte de preço; a divergência é bloqueada só no checkout (S3).
///
/// CONTRATO DE PREÇO (decisão do coordenador — valores provisórios/demo a
/// confirmar com a operação, Fase 0 do PRD; nem o plano técnico nem o PRD
/// v1.2 trazem valores, só regras):
/// - Preço base do sabor = MenuItem.Price (preço M). Tamanho: P = base × 0,8;
///   M = base × 1,0 (exato — o Price É o preço M, nunca arredondado);
///   G = base × 1,25; P e G arredondados para o múltiplo de R$ 0,50 mais próximo.
/// - Meio a meio (D1): mesmo tamanho, preço = MAIOR valor entre os dois
///   sabores naquele tamanho (nunca média/soma).
/// - Borda recheada (requeijão, catupiry, cheddar, chocolate): adicional por
///   tamanho — P R$ 6,00; M R$ 8,00; G R$ 10,00; igual para todos os sabores.
///   Sem borda = R$ 0.
/// - Massa (tradicional/fina/integral): sem diferença de preço.
/// - Adicionais (extras): preço unitário por pizza, somado uma vez por
///   unidade. Remoções de ingredientes: grátis, sem desconto.
/// - Exemplo de RF03 (G R$ 60 + R$ 70 + catupiry R$ 12 = R$ 82) é ILUSTRATIVO
///   do PRD — NÃO são valores usados aqui.
/// </summary>
public static class PizzaPricing
{
    public sealed record SizeInfo(string Id, int Slices, string Serves, decimal Factor);
    public sealed record CrustInfo(string Id, string Name, decimal SurchargeP, decimal SurchargeM, decimal SurchargeG)
    {
        public decimal SurchargeFor(string size) => size switch
        {
            "P" => SurchargeP,
            "M" => SurchargeM,
            "G" => SurchargeG,
            _ => throw new ArgumentException($"Tamanho inválido: {size}", nameof(size)),
        };
    }
    public sealed record ExtraInfo(string Id, string Name, decimal Price);

    /// <summary>Tamanhos (PRD §5): P 4 fatias (1–2 pessoas), M 6 (2–3), G 8 (3–5).</summary>
    public static readonly SizeInfo[] Sizes =
    [
        new("P", 4, "1–2 pessoas", 0.8m),
        new("M", 6, "2–3 pessoas", 1.0m),
        new("G", 8, "3–5 pessoas", 1.25m),
    ];

    public static readonly string[] Doughs = ["tradicional", "fina", "integral"];

    /// <summary>Bordas recheadas: mesmo adicional por tamanho p/ todos os sabores de borda.</summary>
    public static readonly CrustInfo[] Crusts =
    [
        new("requeijao", "Requeijão", 6.00m, 8.00m, 10.00m),
        new("catupiry", "Catupiry", 6.00m, 8.00m, 10.00m),
        new("cheddar", "Cheddar", 6.00m, 8.00m, 10.00m),
        new("chocolate", "Chocolate", 6.00m, 8.00m, 10.00m),
    ];

    /// <summary>Adicionais da pizza: preço unitário por pizza, somado uma vez por unidade.</summary>
    public static readonly ExtraInfo[] Extras =
    [
        new("mussarela-extra", "Mussarela extra", 8.00m),
        new("calabresa-extra", "Calabresa extra", 8.00m),
        new("bacon", "Bacon", 9.00m),
        new("cebola", "Cebola", 3.00m),
        new("milho", "Milho", 4.00m),
        new("azeitona", "Azeitona", 5.00m),
    ];

    public static bool IsValidSize(string? size) =>
        size is not null && Sizes.Any(s => s.Id == size);

    public static decimal SizeFactor(string size) =>
        Sizes.First(s => s.Id == size).Factor;

    public static CrustInfo? FindCrust(string? id) =>
        id is null ? null : Crusts.FirstOrDefault(c => c.Id == id);

    public static ExtraInfo? FindExtra(string id) =>
        Extras.FirstOrDefault(e => e.Id == id);

    /// <summary>Arredonda para o múltiplo de R$ 0,50 mais próximo (meio vai p/ cima).</summary>
    public static decimal RoundToNearestHalf(decimal value) =>
        Math.Round(value * 2, MidpointRounding.AwayFromZero) / 2;

    /// <summary>
    /// Preço de UM sabor em um tamanho: base (preço M) × fator.
    /// O preço base É o preço M por definição — M nunca é arredondado (49,90
    /// continua 49,90). O arredondamento p/ o múltiplo de R$ 0,50 mais próximo
    /// existe p/ P e G, cuja escala produz valores quebrados (ex.: 49,90 × 0,8
    /// = 39,92 → 40,00; 49,90 × 1,25 = 62,375 → 62,50). Arredondar o M
    /// mudaria o preço do cardápio — por isso o fator 1,0 é exato.
    /// </summary>
    public static decimal FlavorPriceAtSize(decimal basePrice, string size)
    {
        var factor = SizeFactor(size);
        return factor == 1.0m ? basePrice : RoundToNearestHalf(basePrice * factor);
    }

    /// <summary>
    /// Preço unitário da pizza: MAIOR valor entre os sabores naquele tamanho
    /// (meio a meio = maior, D1; pizza inteira = o único sabor) + borda (se houver)
    /// + soma dos adicionais. Massa e remoções não alteram o preço.
    /// </summary>
    public static decimal UnitPrice(
        IEnumerable<decimal> flavorBasePrices, string size, string? crustId,
        IEnumerable<string>? extraIds = null)
    {
        var basePrice = flavorBasePrices.Select(p => FlavorPriceAtSize(p, size)).Max();
        var crust = crustId is null ? 0m : FindCrust(crustId)!.SurchargeFor(size);
        var extras = (extraIds ?? []).Select(id => FindExtra(id)?.Price ?? 0m).Sum();
        return basePrice + crust + extras;
    }
}

namespace Pizzaria.Bff.Checkout;

/// <summary>
/// Cupom de desconto (S5, US-802). Código único, normalizado (maiúsculas,
/// sem espaços). Tipos:
/// - "percent": desconto percentual (0 &lt; valor &le; 100) sobre
///   (subtotal − desconto da promoção automática);
/// - "fixed": desconto fixo em R$ (&gt; 0) sobre o mesmo valor, limitado a ele;
/// - "free_shipping": zera o DeliveryFee (DiscountValue é ignorado e
///   gravado como 0).
/// Limites: MaxUses (total, null = ilimitado) e MaxUsesPerCpf (por CPF do
/// perfil; sem CPF no perfil, o limite é aplicado por UserId — ver
/// CouponService). O uso é registrado em CouponUse na criação do pedido,
/// na mesma transação.
/// </summary>
public sealed class Coupon
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Código normalizado (maiúsculas, sem espaços). Único.</summary>
    public required string Code { get; set; }
    /// <summary>"percent" | "fixed" | "free_shipping" — ver <see cref="CouponTypes"/>.</summary>
    public required string DiscountType { get; set; }
    /// <summary>Percentual (0–100), valor fixo em R$ (&gt; 0) ou 0 (free_shipping).</summary>
    public decimal DiscountValue { get; set; }
    public DateTimeOffset ValidFrom { get; set; }
    public DateTimeOffset ValidTo { get; set; }
    /// <summary>Usos totais máximos (null = ilimitado).</summary>
    public int? MaxUses { get; set; }
    /// <summary>Usos máximos por CPF (null = ilimitado).</summary>
    public int? MaxUsesPerCpf { get; set; }
    public bool Active { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Tipos de desconto do cupom (S5, US-802).</summary>
public static class CouponTypes
{
    public const string Percent = "percent";
    public const string Fixed = "fixed";
    public const string FreeShipping = "free_shipping";
    public static readonly string[] All = [Percent, Fixed, FreeShipping];
}

/// <summary>
/// Uso de um cupom em um pedido (S5, US-802). (CouponId, OrderId) é único:
/// um pedido usa cada cupom no máximo 1 vez, e o registro é a fonte de
/// verdade dos limites (total e por CPF). Cpf é o CPF do perfil no momento
/// do uso (null quando o usuário não tem CPF — o limite por CPF cai p/
/// UserId, por decisão documentada em CouponService).
/// </summary>
public sealed class CouponUse
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid CouponId { get; set; }
    /// <summary>Pedido em que o cupom foi usado.</summary>
    public required Guid OrderId { get; set; }
    public required Guid UserId { get; set; }
    /// <summary>CPF do perfil no momento do uso (só dígitos, ou null sem CPF).</summary>
    public string? Cpf { get; set; }
    public DateTimeOffset UsedAt { get; set; } = DateTimeOffset.UtcNow;
    public Coupon? Coupon { get; set; }
}

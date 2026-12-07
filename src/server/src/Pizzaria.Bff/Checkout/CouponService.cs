using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Checkout;

/// <summary>Resultado da validação de um cupom: cupom válido ou o motivo da recusa.</summary>
public sealed record CouponValidation(Coupon? Coupon, string? Reason);

/// <summary>
/// Cupons (S5, US-802).
///
/// Ordem de aplicação (documentada): promoção automática → cupom →
/// fidelidade (fidelidade = 0 nesta sprint; o resgate é S6/US-903 e NÃO
/// existe aqui). O cupom percent/fixed incide sobre
/// (subtotal − desconto da promoção); free_shipping zera o DeliveryFee.
///
/// CPF (decisão documentada): AppUser.Cpf é opcional; na validação, o CPF
/// usado é o do perfil. Se o usuário não tem CPF, o limite por CPF
/// (MaxUsesPerCpf) é aplicado por UserId — o mesmo usuário sem CPF não
/// consegue burlar o limite criando outra conta com o mesmo CPF porque o
/// limite cai p/ conta; e dois usuários SEM CPF nunca compartilham o limite
/// (cada UserId tem o seu).
/// </summary>
public sealed class CouponService(AppDbContext db)
{
    /// <summary>Normalização do código: maiúsculas, sem espaços nas pontas.</summary>
    public static string NormalizeCode(string code) => code.Trim().ToUpperInvariant();

    /// <summary>
    /// Valida um cupom p/ o usuário. Motivos (contrato US-802):
    /// "coupon_not_found" | "coupon_expired" | "coupon_inactive" |
    /// "coupon_limit_reached" | "coupon_cpf_limit_reached".
    /// </summary>
    public async Task<CouponValidation> ValidateAsync(string code, Guid userId, CancellationToken ct)
    {
        var normalized = NormalizeCode(code);
        var coupon = await db.Coupons.FirstOrDefaultAsync(c => c.Code == normalized, ct);
        if (coupon is null) return new(null, "coupon_not_found");
        if (!coupon.Active) return new(null, "coupon_inactive");
        var now = DateTimeOffset.UtcNow;
        if (now < coupon.ValidFrom || now > coupon.ValidTo) return new(null, "coupon_expired");
        if (coupon.MaxUses is not null)
        {
            var uses = await db.CouponUses.CountAsync(u => u.CouponId == coupon.Id, ct);
            if (uses >= coupon.MaxUses.Value) return new(null, "coupon_limit_reached");
        }
        if (coupon.MaxUsesPerCpf is not null)
        {
            var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            var cpf = user?.Cpf;
            int used;
            if (string.IsNullOrWhiteSpace(cpf))
                used = await db.CouponUses.CountAsync(u => u.CouponId == coupon.Id && u.UserId == userId, ct);
            else
                used = await db.CouponUses.CountAsync(u => u.CouponId == coupon.Id && u.Cpf == cpf, ct);
            if (used >= coupon.MaxUsesPerCpf.Value) return new(null, "coupon_cpf_limit_reached");
        }
        return new(coupon, null);
    }

    /// <summary>
    /// Desconto do cupom sobre (subtotal − desconto da promoção).
    /// Retorna (desconto em R$, frete grátis?): percent/fixed devolvem o
    /// valor (fixed limitado à base); free_shipping devolve (0, true) — o
    /// chamador zera o DeliveryFee (o valor da taxa dispensada NÃO entra
    /// no discountTotal; aparece no snapshot de descontos do pedido).
    /// </summary>
    public static (decimal Discount, bool FreeShipping) Compute(Coupon coupon, decimal baseAmount, decimal deliveryFee) =>
        coupon.DiscountType switch
        {
            CouponTypes.Percent => (
                decimal.Round(baseAmount * coupon.DiscountValue / 100m, 2, MidpointRounding.AwayFromZero), false),
            CouponTypes.Fixed => (Math.Min(coupon.DiscountValue, baseAmount), false),
            CouponTypes.FreeShipping => (0m, true),
            _ => (0m, false),
        };

    /// <summary>
    /// Registra o uso do cupom no pedido. NÃO salva — o chamador persiste
    /// na mesma transação da criação do pedido.
    /// </summary>
    public async Task RecordUseAsync(Coupon coupon, Order order, CancellationToken ct)
    {
        var user = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == order.UserId, ct);
        db.CouponUses.Add(new CouponUse
        {
            CouponId = coupon.Id,
            OrderId = order.Id,
            UserId = order.UserId,
            Cpf = user?.Cpf,
            UsedAt = DateTimeOffset.UtcNow,
        });
    }
}

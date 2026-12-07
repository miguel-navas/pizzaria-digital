using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Admin;

/// <summary>Erro de admin (400/404) — o endpoint traduz p/ {error, detail}.</summary>
public sealed record AdminError(string Code, int StatusCode, string Detail);

/// <summary>
/// Administração por loja (S4, US-1002): cardápio, preços, produtos e
/// promoções; e atribuição de papéis. Toda escrita é validada no servidor
/// (preço, categoria e desconto nunca vêm do cliente sem validação) e o
/// endpoint já garantiu o papel (AdminAuth): NetworkAdmin em qualquer loja,
/// StoreAdmin só na própria. O preço do pedido NÃO muda: o pedido guarda
/// snapshot (S3) e o checkout reprecifica o carrinho a partir do catálogo
/// atual — mudar o preço aqui afeta só os próximos carrinhos/checkouts.
/// </summary>
public sealed class AdminService(AppDbContext db)
{
    /// <summary>Kinds de produto avulso — também são categorias válidas de promoção (S5, US-801).</summary>
    private static readonly string[] ProductKinds = ["bebida", "entrada", "sobremesa"];

    // --- Cardápio (MenuItem) ---

    public Task<List<MenuItem>> ListMenuAsync(string storeId, CancellationToken ct) =>
        db.MenuItems.AsNoTracking()
            .Where(m => m.StoreId == storeId)
            .OrderBy(m => m.Name)
            .ToListAsync(ct);

    public async Task<(MenuItem? Item, AdminError? Error)> CreateMenuItemAsync(
        string storeId, string? id, string name, string description, decimal price,
        string category, List<string>? ingredients, CancellationToken ct)
    {
        var storeError = await StoreExistsAsync(storeId, ct);
        if (storeError is not null) return (null, storeError);
        var shape = ValidateMenuItem(name, description, price, category);
        if (shape is not null) return (null, shape);
        var slug = string.IsNullOrWhiteSpace(id) ? Slugify(name) : Slugify(id);
        if (string.IsNullOrWhiteSpace(slug))
            return (null, new AdminError("invalid_request", 400, "id inválido: use letras minúsculas, números e hífens."));
        if (await db.MenuItems.AnyAsync(m => m.StoreId == storeId && m.Id == slug, ct))
            return (null, new AdminError("menu_item_already_exists", 400, $"Já existe um item '{slug}' nesta loja."));
        var item = new MenuItem
        {
            StoreId = storeId,
            Id = slug,
            Name = name.Trim(),
            Description = description.Trim(),
            Price = price,
            Category = category.ToLowerInvariant(),
            Available = true,
            Ingredients = ingredients?.Select(i => i.Trim()).Where(i => i.Length > 0).ToList() ?? [],
        };
        db.MenuItems.Add(item);
        await db.SaveChangesAsync(ct);
        return (item, null);
    }

    public async Task<(MenuItem? Item, AdminError? Error)> UpdateMenuItemAsync(
        string storeId, string itemId, string? name, string? description, decimal? price,
        string? category, List<string>? ingredients, bool? available, CancellationToken ct)
    {
        var item = await db.MenuItems.FirstOrDefaultAsync(
            m => m.StoreId == storeId && m.Id.ToLower() == itemId.ToLowerInvariant(), ct);
        if (item is null)
            return (null, new AdminError("menu_item_not_found", 404, $"Item '{itemId}' não encontrado nesta loja."));
        if (name is not null && name.Trim().Length < 2)
            return (null, new AdminError("invalid_request", 400, "name deve ter ao menos 2 caracteres."));
        if (price is not null && price.Value < 0)
            return (null, new AdminError("invalid_request", 400, "price não pode ser negativo."));
        if (category is not null && !CatalogEndpoints.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
            return (null, new AdminError("invalid_category", 400,
                $"category inválida: {category} (válidas: {string.Join(", ", CatalogEndpoints.Categories)})."));
        if (name is not null) item.Name = name.Trim();
        if (description is not null) item.Description = description.Trim();
        if (price is not null) item.Price = price.Value;
        if (category is not null) item.Category = category.ToLowerInvariant();
        if (ingredients is not null) item.Ingredients = ingredients.Select(i => i.Trim()).Where(i => i.Length > 0).ToList();
        if (available is not null) item.Available = available.Value;
        await db.SaveChangesAsync(ct);
        return (item, null);
    }

    public async Task<bool> DeleteMenuItemAsync(string storeId, string itemId, CancellationToken ct)
    {
        var item = await db.MenuItems.FirstOrDefaultAsync(
            m => m.StoreId == storeId && m.Id.ToLower() == itemId.ToLowerInvariant(), ct);
        if (item is null) return false;
        db.MenuItems.Remove(item);
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Pausar/reativar em 1 clique (US-1003): inverte Available e devolve o item.</summary>
    public async Task<(MenuItem? Item, AdminError? Error)> ToggleMenuItemAvailabilityAsync(
        string storeId, string itemId, CancellationToken ct)
    {
        var item = await db.MenuItems.FirstOrDefaultAsync(
            m => m.StoreId == storeId && m.Id.ToLower() == itemId.ToLowerInvariant(), ct);
        if (item is null)
            return (null, new AdminError("menu_item_not_found", 404, $"Item '{itemId}' não encontrado nesta loja."));
        item.Available = !item.Available;
        await db.SaveChangesAsync(ct);
        return (item, null);
    }

    // --- Produtos avulsos (bebida/entrada/sobremesa) ---

    public Task<List<Product>> ListProductsAsync(string storeId, CancellationToken ct) =>
        db.Products.AsNoTracking()
            .Where(p => p.StoreId == storeId)
            .OrderBy(p => p.Name)
            .ToListAsync(ct);

    public async Task<(Product? Product, AdminError? Error)> CreateProductAsync(
        string storeId, string? id, string name, string description, decimal price, string kind, CancellationToken ct)
    {
        var storeError = await StoreExistsAsync(storeId, ct);
        if (storeError is not null) return (null, storeError);
        if (name.Trim().Length < 2)
            return (null, new AdminError("invalid_request", 400, "name deve ter ao menos 2 caracteres."));
        if (price < 0)
            return (null, new AdminError("invalid_request", 400, "price não pode ser negativo."));
        if (!ProductKinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return (null, new AdminError("invalid_kind", 400, "kind inválido (válidos: bebida, entrada, sobremesa)."));
        var slug = string.IsNullOrWhiteSpace(id) ? Slugify(name) : Slugify(id);
        if (await db.Products.AnyAsync(p => p.StoreId == storeId && p.Id == slug, ct))
            return (null, new AdminError("product_already_exists", 400, $"Já existe um produto '{slug}' nesta loja."));
        var product = new Product
        {
            StoreId = storeId,
            Id = slug,
            Name = name.Trim(),
            Description = description.Trim(),
            Price = price,
            Kind = kind.ToLowerInvariant(),
            Available = true,
        };
        db.Products.Add(product);
        await db.SaveChangesAsync(ct);
        return (product, null);
    }

    public async Task<(Product? Product, AdminError? Error)> UpdateProductAsync(
        string storeId, string productId, string? name, string? description, decimal? price,
        string? kind, bool? available, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(
            p => p.StoreId == storeId && p.Id.ToLower() == productId.ToLowerInvariant(), ct);
        if (product is null)
            return (null, new AdminError("product_not_found", 404, $"Produto '{productId}' não encontrado nesta loja."));
        if (price is not null && price.Value < 0)
            return (null, new AdminError("invalid_request", 400, "price não pode ser negativo."));
        if (kind is not null && !ProductKinds.Contains(kind, StringComparer.OrdinalIgnoreCase))
            return (null, new AdminError("invalid_kind", 400, "kind inválido (válidos: bebida, entrada, sobremesa)."));
        if (name is not null) product.Name = name.Trim();
        if (description is not null) product.Description = description.Trim();
        if (price is not null) product.Price = price.Value;
        if (kind is not null) product.Kind = kind.ToLowerInvariant();
        if (available is not null) product.Available = available.Value;
        await db.SaveChangesAsync(ct);
        return (product, null);
    }

    public async Task<bool> DeleteProductAsync(string storeId, string productId, CancellationToken ct)
    {
        var product = await db.Products.FirstOrDefaultAsync(
            p => p.StoreId == storeId && p.Id.ToLower() == productId.ToLowerInvariant(), ct);
        if (product is null) return false;
        db.Products.Remove(product);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // --- Promoções (US-1002) ---

    /// <summary>Promoções da loja. Públicas: só ativas e dentro da validade.</summary>
    public async Task<List<Promotion>> ListPromotionsAsync(string storeId, bool onlyValid, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var query = db.Promotions.AsNoTracking().Where(p => p.StoreId == storeId);
        if (onlyValid) query = query.Where(p => p.Active && p.ValidFrom <= now && now <= p.ValidTo);
        return await query.OrderBy(p => p.ValidFrom).ToListAsync(ct);
    }

    public async Task<(Promotion? Promotion, AdminError? Error)> CreatePromotionAsync(
        string storeId, string name, string? description, string discountType, decimal discountValue,
        DateTimeOffset validFrom, DateTimeOffset validTo, bool active,
        string? weekdays, string? size, string? category, CancellationToken ct)
    {
        var storeError = await StoreExistsAsync(storeId, ct);
        if (storeError is not null) return (null, storeError);
        var shape = ValidatePromotion(name, discountType, discountValue, validFrom, validTo);
        if (shape is not null) return (null, shape);
        var scope = ValidatePromotionScope(weekdays, size, category);
        if (scope is not null) return (null, scope);
        var promo = new Promotion
        {
            StoreId = storeId,
            Name = name.Trim(),
            Description = description?.Trim(),
            DiscountType = discountType.ToLowerInvariant(),
            DiscountValue = discountValue,
            ValidFrom = validFrom,
            ValidTo = validTo,
            Active = active,
            Weekdays = NormalizeWeekdays(weekdays),
            Size = string.IsNullOrWhiteSpace(size) ? null : size.Trim().ToUpperInvariant(),
            Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim().ToLowerInvariant(),
        };
        db.Promotions.Add(promo);
        await db.SaveChangesAsync(ct);
        return (promo, null);
    }

    public async Task<(Promotion? Promotion, AdminError? Error)> UpdatePromotionAsync(
        string storeId, Guid promotionId, string? name, string? description, string? discountType,
        decimal? discountValue, DateTimeOffset? validFrom, DateTimeOffset? validTo, bool? active,
        string? weekdays, string? size, string? category, CancellationToken ct)
    {
        var promo = await db.Promotions.FirstOrDefaultAsync(p => p.Id == promotionId && p.StoreId == storeId, ct);
        if (promo is null)
            return (null, new AdminError("promotion_not_found", 404, $"Promoção {promotionId} não encontrada nesta loja."));
        var shape = ValidatePromotion(
            name ?? promo.Name, discountType ?? promo.DiscountType, discountValue ?? promo.DiscountValue,
            validFrom ?? promo.ValidFrom, validTo ?? promo.ValidTo);
        if (shape is not null) return (null, shape);
        var scope = ValidatePromotionScope(weekdays ?? promo.Weekdays, size ?? promo.Size, category ?? promo.Category);
        if (scope is not null) return (null, scope);
        if (name is not null) promo.Name = name.Trim();
        if (description is not null) promo.Description = description.Trim();
        if (discountType is not null) promo.DiscountType = discountType.ToLowerInvariant();
        if (discountValue is not null) promo.DiscountValue = discountValue.Value;
        if (validFrom is not null) promo.ValidFrom = validFrom.Value;
        if (validTo is not null) promo.ValidTo = validTo.Value;
        if (active is not null) promo.Active = active.Value;
        if (weekdays is not null) promo.Weekdays = NormalizeWeekdays(weekdays);
        if (size is not null) promo.Size = string.IsNullOrWhiteSpace(size) ? null : size.Trim().ToUpperInvariant();
        if (category is not null) promo.Category = string.IsNullOrWhiteSpace(category) ? null : category.Trim().ToLowerInvariant();
        promo.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (promo, null);
    }

    public async Task<bool> DeletePromotionAsync(string storeId, Guid promotionId, CancellationToken ct)
    {
        var promo = await db.Promotions.FirstOrDefaultAsync(p => p.Id == promotionId && p.StoreId == storeId, ct);
        if (promo is null) return false;
        db.Promotions.Remove(promo);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // --- Cupons (US-802) ---

    /// <summary>Cupons (rede toda — sem loja). Mais recentes primeiro.</summary>
    public Task<List<Coupon>> ListCouponsAsync(CancellationToken ct) =>
        db.Coupons.AsNoTracking().OrderByDescending(c => c.CreatedAt).ToListAsync(ct);

    public async Task<(Coupon? Coupon, AdminError? Error)> CreateCouponAsync(
        string code, string discountType, decimal discountValue,
        DateTimeOffset validFrom, DateTimeOffset validTo,
        int? maxUses, int? maxUsesPerCpf, CancellationToken ct)
    {
        var normalized = CouponService.NormalizeCode(code);
        if (string.IsNullOrWhiteSpace(normalized))
            return (null, new AdminError("invalid_request", 400, "code é obrigatório."));
        if (!CouponTypes.All.Contains(discountType, StringComparer.OrdinalIgnoreCase))
            return (null, new AdminError("invalid_discount_type", 400,
                "discountType inválido (válidos: percent, fixed, free_shipping)."));
        var type = discountType.ToLowerInvariant();
        if (type == CouponTypes.Percent && (discountValue <= 0 || discountValue > 100))
            return (null, new AdminError("invalid_discount_value", 400, "Desconto percentual deve estar entre 0 e 100."));
        if (type == CouponTypes.Fixed && discountValue <= 0)
            return (null, new AdminError("invalid_discount_value", 400, "Desconto fixo deve ser maior que zero."));
        if (validTo <= validFrom)
            return (null, new AdminError("invalid_validity", 400, "validTo deve ser maior que validFrom."));
        if (maxUses is not null && maxUses.Value < 1)
            return (null, new AdminError("invalid_request", 400, "maxUses deve ser maior que zero (ou null = ilimitado)."));
        if (maxUsesPerCpf is not null && maxUsesPerCpf.Value < 1)
            return (null, new AdminError("invalid_request", 400, "maxUsesPerCpf deve ser maior que zero (ou null = ilimitado)."));
        if (await db.Coupons.AnyAsync(c => c.Code == normalized, ct))
            return (null, new AdminError("coupon_already_exists", 400, $"Já existe um cupom '{normalized}'."));
        var coupon = new Coupon
        {
            Code = normalized,
            DiscountType = type,
            // free_shipping ignora o valor (grava 0).
            DiscountValue = type == CouponTypes.FreeShipping ? 0m : discountValue,
            ValidFrom = validFrom,
            ValidTo = validTo,
            MaxUses = maxUses,
            MaxUsesPerCpf = maxUsesPerCpf,
            Active = true,
        };
        db.Coupons.Add(coupon);
        await db.SaveChangesAsync(ct);
        return (coupon, null);
    }

    public async Task<(Coupon? Coupon, AdminError? Error)> DeactivateCouponAsync(Guid couponId, CancellationToken ct)
    {
        var coupon = await db.Coupons.FirstOrDefaultAsync(c => c.Id == couponId, ct);
        if (coupon is null)
            return (null, new AdminError("coupon_not_found", 404, $"Cupom {couponId} não encontrado."));
        coupon.Active = false;
        await db.SaveChangesAsync(ct);
        return (coupon, null);
    }

    // --- Horário de funcionamento (S6, US-1004) ---

    /// <summary>
    /// Atualiza o horário de funcionamento da loja. Campos null = sem mudança
    /// (hoursJson vazio limpa as janelas por dia). hoursJson inválido →
    /// 400 invalid_hours (formato {"0":{"open":"18:00","close":"23:00"},...},
    /// dias 0–6, HH:mm, open &lt; close — ver StoreHours).
    /// </summary>
    public async Task<(Store? Store, AdminError? Error)> UpdateStoreHoursAsync(
        string storeId, bool? isOpen, bool? isPaused, string? hours, string? hoursJson, CancellationToken ct)
    {
        var store = await db.Stores.FirstOrDefaultAsync(
            s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct);
        if (store is null)
            return (null, new AdminError("store_not_found", 404, $"Loja {storeId} não encontrada."));
        if (hoursJson is not null)
        {
            var invalid = StoreHours.ValidateHoursJson(hoursJson);
            if (invalid is not null)
                return (null, new AdminError("invalid_hours", 400, invalid));
        }
        if (isOpen is not null) store.IsOpen = isOpen.Value;
        if (isPaused is not null) store.IsPaused = isPaused.Value;
        if (hours is not null) store.Hours = hours.Trim();
        if (hoursJson is not null)
            store.HoursJson = string.IsNullOrWhiteSpace(hoursJson) ? null : hoursJson.Trim();
        await db.SaveChangesAsync(ct);
        return (store, null);
    }

    // --- Papéis (US-1002) ---

    /// <summary>Atribui um papel a um usuário. Só chamado por NetworkAdmin (endpoint).</summary>
    public async Task<(AppUser? User, AdminError? Error)> SetRoleAsync(
        Guid targetUserId, string role, string? storeId, CancellationToken ct)
    {
        if (!UserRoles.IsValid(role))
            return (null, new AdminError("invalid_role", 400,
                $"role inválido: {role} (válidos: {string.Join(", ", UserRoles.All)})."));
        var user = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == targetUserId, ct);
        if (user is null)
            return (null, new AdminError("user_not_found", 404, $"Usuário {targetUserId} não encontrado."));
        string? resolvedStore = null;
        if (role == UserRoles.StoreAdmin)
        {
            if (string.IsNullOrWhiteSpace(storeId))
                return (null, new AdminError("invalid_request", 400, "store_admin exige storeId."));
            var storeError = await StoreExistsAsync(storeId, ct);
            if (storeError is not null) return (null, storeError);
            resolvedStore = storeId;
        }
        user.Role = role;
        user.StoreId = resolvedStore;
        user.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (user, null);
    }

    // --- Internos ---

    private async Task<AdminError?> StoreExistsAsync(string storeId, CancellationToken ct) =>
        await db.Stores.AsNoTracking().AnyAsync(s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct)
            ? null
            : new AdminError("store_not_found", 404, $"Loja {storeId} não encontrada.");

    private static AdminError? ValidateMenuItem(string name, string description, decimal price, string category)
    {
        if (name.Trim().Length < 2)
            return new AdminError("invalid_request", 400, "name deve ter ao menos 2 caracteres.");
        if (description.Trim().Length < 2)
            return new AdminError("invalid_request", 400, "description deve ter ao menos 2 caracteres.");
        if (price < 0)
            return new AdminError("invalid_request", 400, "price não pode ser negativo.");
        if (!CatalogEndpoints.Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
            return new AdminError("invalid_category", 400,
                $"category inválida: {category} (válidas: {string.Join(", ", CatalogEndpoints.Categories)}).");
        return null;
    }

    private static AdminError? ValidatePromotion(
        string name, string discountType, decimal discountValue, DateTimeOffset validFrom, DateTimeOffset validTo)
    {
        if (name.Trim().Length < 2)
            return new AdminError("invalid_request", 400, "name deve ter ao menos 2 caracteres.");
        if (!PromotionTypes.All.Contains(discountType, StringComparer.OrdinalIgnoreCase))
            return new AdminError("invalid_discount_type", 400, "discountType inválido (válidos: percent, fixed).");
        if (discountType.Equals(PromotionTypes.Percent, StringComparison.OrdinalIgnoreCase)
            && (discountValue <= 0 || discountValue > 100))
            return new AdminError("invalid_discount_value", 400, "Desconto percentual deve estar entre 0 e 100.");
        if (discountType.Equals(PromotionTypes.Fixed, StringComparison.OrdinalIgnoreCase) && discountValue <= 0)
            return new AdminError("invalid_discount_value", 400, "Desconto fixo deve ser maior que zero.");
        if (validTo <= validFrom)
            return new AdminError("invalid_validity", 400, "validTo deve ser maior que validFrom.");
        return null;
    }

    /// <summary>
    /// Valida o escopo da promoção automática (S5, US-801): Size só P/M/G; Weekdays só 0–6;
    /// Category aceita categoria de pizza (salgada/doce/vegetariana) ou kind de produto
    /// (bebida/entrada/sobremesa) — o motor casa Category com o Kind do produto avulso.
    /// </summary>
    private static AdminError? ValidatePromotionScope(string? weekdays, string? size, string? category)
    {
        if (!string.IsNullOrWhiteSpace(size)
            && size.Trim().ToUpperInvariant() is not ("P" or "M" or "G"))
            return new AdminError("invalid_size", 400, "size inválido (válidos: P, M, G).");
        if (!string.IsNullOrWhiteSpace(weekdays))
        {
            var parts = weekdays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 0
                || parts.Any(p => !int.TryParse(p, out var day) || day < 0 || day > 6))
                return new AdminError("invalid_weekdays", 400,
                    "weekdays inválido: use dias 0–6 separados por vírgula (0=domingo).");
        }
        if (!string.IsNullOrWhiteSpace(category)
            && !CatalogEndpoints.Categories.Contains(category.Trim(), StringComparer.OrdinalIgnoreCase)
            && !ProductKinds.Contains(category.Trim(), StringComparer.OrdinalIgnoreCase))
            return new AdminError("invalid_category", 400,
                $"category inválida: {category} (válidas: {string.Join(", ", CatalogEndpoints.Categories.Concat(ProductKinds))}).");
        return null;
    }

    /// <summary>Normaliza Weekdays p/ "0,1,2" (sem espaços, sem duplicatas, ordenado).</summary>
    private static string? NormalizeWeekdays(string? weekdays)
    {
        if (string.IsNullOrWhiteSpace(weekdays)) return null;
        var days = weekdays.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(int.Parse).Distinct().OrderBy(d => d);
        return string.Join(",", days);
    }

    /// <summary>Slug simples p/ id de item/produto: minúsculas, sem acento, espaços → hífen.</summary>
    private static string Slugify(string value)
    {
        var normalized = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var ch in normalized)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            else if (ch is ' ' or '-' or '_') sb.Append('-');
        }
        var slug = sb.ToString();
        while (slug.Contains("--", StringComparison.Ordinal)) slug = slug.Replace("--", "-", StringComparison.Ordinal);
        return slug.Trim('-');
    }
}

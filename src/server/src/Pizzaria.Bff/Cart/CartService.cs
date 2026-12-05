using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Carts;

/// <summary>
/// Erro de domínio do carrinho: código estável p/ o front + status HTTP.
/// O endpoint traduz p/ {error, detail?} no padrão do BFF.
/// </summary>
public sealed record CartError(string Code, int StatusCode, string? Detail = null);

/// <summary>Item ignorado pelo sync (POST /api/cart/sync), com o índice original do body.</summary>
public sealed record SkippedItem(int Index, string Reason);

/// <summary>
/// Entrada de item (add e sync). O MESMO formato nos dois endpoints e SEM
/// preços: qualquer preço enviado pelo cliente é ignorado — o servidor
/// recalcula tudo a partir do catálogo (PizzaPricing / Product.Price).
/// </summary>
public sealed record AddItemInput(
    string StoreId,
    string Kind,
    List<string>? FlavorIds,
    string? Size,
    string? Dough,
    string? Crust,
    List<string>? ExtraIds,
    List<string>? RemovedIngredients,
    string? ProductId,
    string? Notes,
    int Quantity);

/// <summary>
/// Serviço de domínio do carrinho (S2 — US-301–US-304).
/// Regras que vivem aqui (nunca no endpoint):
/// - um carrinho ativo por usuário+loja; o carrinho só é criado no primeiro add;
/// - add em loja diferente da do carrinho ativo → store_mismatch;
/// - preço SEMPRE calculado no servidor (PizzaPricing p/ pizza, Product.Price
///   p/ produto); preço do cliente é ignorado, nunca bloqueia aqui — o
///   bloqueio por divergência é do checkout (S3);
/// - totais sempre recalculados a cada leitura/mutação; total == subtotal
///   nesta sprint (sem taxa de entrega nem desconto — S3/S5);
/// - carrinho vazio é apagado (o último item removido apaga o carrinho junto).
///
/// Reprice: na leitura, cada item é reprecificado a partir do catálogo atual.
/// Se um sabor/produto não puder ser reprecificado (sumiu do catálogo ou foi
/// pausado/"86" depois de entrar no carrinho), o UnitPrice snapshot é mantido
/// — o bloqueio de item indisponível no fechamento é do checkout (S3).
/// </summary>
public sealed class CartService(AppDbContext db)
{
    public const int MaxQuantity = 20;

    /// <summary>
    /// Preço fresco de um item a partir do catálogo atual, SEM mutar o carrinho.
    /// Null = não pode ser reprecificado (sabor/produto sumiu ou foi pausado/"86").
    /// Usado pelo checkout (S3) para detectar item indisponível e divergência
    /// de preço ANTES de reprecificar — o GetActiveCartAsync muta o snapshot.
    /// </summary>
    public Task<decimal?> TryComputeFreshUnitPriceAsync(string storeId, CartItem item, CancellationToken ct) =>
        item.Kind switch
        {
            "pizza" => RepricePizzaAsync(storeId, item, ct),
            "product" => RepriceProductAsync(storeId, item, ct),
            _ => Task.FromResult<decimal?>(null),
        };

    /// <summary>Carrinho ativo do usuário (o mais recentemente atualizado), com itens, reprecificado.</summary>
    public async Task<Cart?> GetActiveCartAsync(Guid userId, CancellationToken ct)
    {
        var cart = await db.Carts
            .Include(c => c.Items)
            .Where(c => c.UserId == userId)
            .OrderByDescending(c => c.UpdatedAt)
            .FirstOrDefaultAsync(ct);
        if (cart is null) return null;
        await RepriceAsync(cart, ct);
        return cart;
    }

    /// <summary>Adiciona um item ao carrinho (cria o carrinho no primeiro add).</summary>
    public async Task<(CartItem? Item, Cart? Cart, CartError? Error)> AddItemAsync(Guid userId, AddItemInput input, CancellationToken ct)
    {
        var store = await FindStoreAsync(input.StoreId, ct);
        if (store is null) return (null, null, new CartError("store_not_found", 404));

        var existing = await db.Carts.Where(c => c.UserId == userId).ToListAsync(ct);
        if (existing.Any(c => !string.Equals(c.StoreId, store.Id, StringComparison.OrdinalIgnoreCase)))
            return (null, null, new CartError("store_mismatch", 400,
                "O carrinho ativo é de outra loja. Limpe o carrinho antes de adicionar itens desta loja."));

        var validation = await ValidateItemAsync(store.Id, input, ct);
        if (validation is not null) return (null, null, validation);

        var cart = existing.FirstOrDefault(c => string.Equals(c.StoreId, store.Id, StringComparison.OrdinalIgnoreCase))
            ?? new Cart { UserId = userId, StoreId = store.Id };
        // Cart novo (não rastreado ainda) precisa existir antes do item.
        if (db.Entry(cart).State == EntityState.Detached) db.Carts.Add(cart);

        var item = await BuildItemAsync(cart.Id, store.Id, input, ct);
        db.CartItems.Add(item);
        cart.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (item, await GetCartByIdAsync(cart.Id, ct), null);
    }

    /// <summary>
    /// Altera a quantidade de um item. quantity == 0 → remove o item
    /// (decisão S2: 0 = remover, em vez de 400 — documentado no relatório).
    /// </summary>
    public async Task<(Cart? Cart, CartError? Error)> UpdateQuantityAsync(
        Guid userId, Guid itemId, int quantity, CancellationToken ct)
    {
        var item = await FindOwnItemAsync(userId, itemId, ct);
        if (item is null) return (null, new CartError("cart_item_not_found", 404));
        if (quantity < 0 || quantity > MaxQuantity)
            return (null, new CartError("invalid_quantity", 400, $"quantity deve estar entre 0 e {MaxQuantity}"));

        var cartId = item.CartId;
        if (quantity == 0)
        {
            db.CartItems.Remove(item);
        }
        else
        {
            item.Quantity = quantity;
        }
        await db.SaveChangesAsync(ct);
        await DeleteCartIfEmptyAsync(cartId, ct);
        return (await GetCartByIdAsync(cartId, ct), null);
    }

    /// <summary>Remove um item do carrinho do usuário.</summary>
    public async Task<(Cart? Cart, CartError? Error)> RemoveItemAsync(Guid userId, Guid itemId, CancellationToken ct)
    {
        var item = await FindOwnItemAsync(userId, itemId, ct);
        if (item is null) return (null, new CartError("cart_item_not_found", 404));
        var cartId = item.CartId;
        db.CartItems.Remove(item);
        await db.SaveChangesAsync(ct);
        await DeleteCartIfEmptyAsync(cartId, ct);
        return (await GetCartByIdAsync(cartId, ct), null);
    }

    /// <summary>
    /// Sync do carrinho de convidado (localStorage): reprecifica tudo no
    /// servidor, substitui o carrinho da loja informada e ignora itens
    /// inválidos, listando-os em skipped. Loja diferente da do carrinho
    /// ativo → store_mismatch (mesma regra do add — o front limpa antes).
    /// </summary>
    public async Task<(Cart? Cart, CartError? Error, List<SkippedItem> Skipped)> SyncAsync(
        Guid userId, string storeId, List<AddItemInput> items, CancellationToken ct)
    {
        var store = await FindStoreAsync(storeId, ct);
        if (store is null) return (null, new CartError("store_not_found", 404), []);

        var existing = await db.Carts.Where(c => c.UserId == userId).ToListAsync(ct);
        if (existing.Any(c => !string.Equals(c.StoreId, store.Id, StringComparison.OrdinalIgnoreCase)))
            return (null, new CartError("store_mismatch", 400,
                "O carrinho ativo é de outra loja. Limpe o carrinho antes de sincronizar itens desta loja."), []);

        var cart = existing.FirstOrDefault(c => string.Equals(c.StoreId, store.Id, StringComparison.OrdinalIgnoreCase))
            ?? new Cart { UserId = userId, StoreId = store.Id };
        if (db.Entry(cart).State == EntityState.Detached) db.Carts.Add(cart);
        await db.SaveChangesAsync(ct); // garante o Id do carrinho novo

        // Substitui o conteúdo: apaga os itens atuais e reinsere só os válidos.
        var current = await db.CartItems.Where(i => i.CartId == cart.Id).ToListAsync(ct);
        db.CartItems.RemoveRange(current);

        var skipped = new List<SkippedItem>();
        for (var i = 0; i < items.Count; i++)
        {
            var input = items[i] with { StoreId = store.Id };
            var validation = await ValidateItemAsync(store.Id, input, ct);
            if (validation is not null)
            {
                skipped.Add(new SkippedItem(i, validation.Code));
                continue;
            }
            db.CartItems.Add(await BuildItemAsync(cart.Id, store.Id, input, ct));
        }
        cart.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        await DeleteCartIfEmptyAsync(cart.Id, ct);
        return (await GetCartByIdAsync(cart.Id, ct), null, skipped);
    }

    /// <summary>Limpa o carrinho ativo do usuário (idempotente: sem carrinho, nada a fazer).</summary>
    public async Task ClearAsync(Guid userId, CancellationToken ct)
    {
        var carts = await db.Carts
            .Include(c => c.Items)
            .Where(c => c.UserId == userId)
            .ToListAsync(ct);
        db.Carts.RemoveRange(carts);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Subtotal e total do carrinho (total == subtotal nesta sprint).</summary>
    public static (decimal Subtotal, decimal Total) Totals(Cart cart)
    {
        var subtotal = cart.Items.Sum(i => i.UnitPrice * i.Quantity);
        return (subtotal, subtotal);
    }

    // --- Internos ---

    private Task<Catalog.Store?> FindStoreAsync(string storeId, CancellationToken ct) =>
        db.Stores.AsNoTracking().FirstOrDefaultAsync(
            s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct);

    private async Task<Cart?> GetCartByIdAsync(Guid cartId, CancellationToken ct)
    {
        var cart = await db.Carts.Include(c => c.Items).FirstOrDefaultAsync(c => c.Id == cartId, ct);
        if (cart is not null) await RepriceAsync(cart, ct);
        return cart;
    }

    private async Task<CartItem?> FindOwnItemAsync(Guid userId, Guid itemId, CancellationToken ct) =>
        await db.CartItems
            .Include(i => i.Cart)
            .FirstOrDefaultAsync(i => i.Id == itemId && i.Cart != null && i.Cart.UserId == userId, ct);

    private async Task DeleteCartIfEmptyAsync(Guid cartId, CancellationToken ct)
    {
        var remaining = await db.CartItems.AnyAsync(i => i.CartId == cartId, ct);
        if (remaining) return;
        var cart = await db.Carts.FirstOrDefaultAsync(c => c.Id == cartId, ct);
        if (cart is not null)
        {
            db.Carts.Remove(cart);
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>
    /// Reprice: recalcula o UnitPrice de cada item a partir do catálogo atual.
    /// Item que não pode ser reprecificado (sabor/produto sumiu ou foi pausado)
    /// mantém o snapshot — o checkout (S3) bloqueia o fechamento nesses casos.
    /// </summary>
    private async Task RepriceAsync(Cart cart, CancellationToken ct)
    {
        var changed = false;
        foreach (var item in cart.Items)
        {
            decimal? fresh = item.Kind switch
            {
                "pizza" => await RepricePizzaAsync(cart.StoreId, item, ct),
                "product" => await RepriceProductAsync(cart.StoreId, item, ct),
                _ => null,
            };
            if (fresh is not null && fresh.Value != item.UnitPrice)
            {
                item.UnitPrice = fresh.Value;
                changed = true;
            }
        }
        if (changed)
        {
            cart.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
    }

    private async Task<decimal?> RepricePizzaAsync(string storeId, CartItem item, CancellationToken ct)
    {
        if (item.Size is null || item.FlavorIds.Count == 0) return null;
        var flavors = await db.MenuItems.AsNoTracking()
            .Where(m => m.StoreId == storeId && item.FlavorIds.Contains(m.Id))
            .ToListAsync(ct);
        if (flavors.Count != item.FlavorIds.Count) return null;
        if (flavors.Any(f => !f.Available)) return null;
        return PizzaPricing.UnitPrice(flavors.Select(f => f.Price), item.Size, item.Crust, item.ExtraIds);
    }

    private async Task<decimal?> RepriceProductAsync(string storeId, CartItem item, CancellationToken ct)
    {
        if (item.ProductId is null) return null;
        var product = await db.Products.AsNoTracking()
            .FirstOrDefaultAsync(p => p.StoreId == storeId && p.Id == item.ProductId, ct);
        if (product is null || !product.Available) return null;
        return product.Price;
    }

    /// <summary>Validação de um item (add e sync). Null = válido.</summary>
    private async Task<CartError?> ValidateItemAsync(string storeId, AddItemInput input, CancellationToken ct)
    {
        if (input.Quantity < 1 || input.Quantity > MaxQuantity)
            return new CartError("invalid_quantity", 400, $"quantity deve estar entre 1 e {MaxQuantity}");

        if (input.Kind == "pizza")
        {
            var flavorIds = (input.FlavorIds ?? []).Select(f => f.ToLowerInvariant()).ToList();
            if (flavorIds.Count is < 1 or > 2)
                return new CartError("invalid_flavor_count", 400, "A pizza precisa de 1 sabor ou 2 (meio a meio)");
            if (flavorIds.Distinct().Count() != flavorIds.Count)
                return new CartError("duplicate_flavors", 400, "Os dois sabores do meio a meio devem ser diferentes");
            if (!PizzaPricing.IsValidSize(input.Size))
                return new CartError("invalid_size", 400, $"size inválido: {input.Size ?? "null"} (válidos: P, M, G)");
            var dough = string.IsNullOrWhiteSpace(input.Dough) ? "tradicional" : input.Dough!.ToLowerInvariant();
            if (!PizzaPricing.Doughs.Contains(dough))
                return new CartError("invalid_dough", 400, $"dough inválida: {input.Dough}");
            if (input.Crust is not null && PizzaPricing.FindCrust(input.Crust.ToLowerInvariant()) is null)
                return new CartError("invalid_crust", 400, $"crust inválida: {input.Crust}");
            foreach (var extra in input.ExtraIds ?? [])
            {
                if (PizzaPricing.FindExtra(extra.ToLowerInvariant()) is null)
                    return new CartError("invalid_extra", 400, $"extra inválido: {extra}");
            }
            var flavors = await db.MenuItems.AsNoTracking()
                .Where(m => m.StoreId == storeId && flavorIds.Contains(m.Id.ToLower()))
                .ToListAsync(ct);
            if (flavors.Count != flavorIds.Count || flavors.Any(f => !f.Available))
                return new CartError("item_unavailable", 400, "Um dos sabores não existe ou está indisponível (86) nesta loja");
            return null;
        }

        if (input.Kind == "product")
        {
            if (string.IsNullOrWhiteSpace(input.ProductId))
                return new CartError("invalid_request", 400, "productId é obrigatório para kind=product");
            var product = await db.Products.AsNoTracking()
                .FirstOrDefaultAsync(p => p.StoreId == storeId && p.Id.ToLower() == input.ProductId!.ToLowerInvariant(), ct);
            if (product is null || !product.Available)
                return new CartError("item_unavailable", 400, "Produto não existe ou está indisponível nesta loja");
            return null;
        }

        return new CartError("invalid_kind", 400, $"kind inválido: {input.Kind} (válidos: pizza, product)");
    }

    /// <summary>Constrói o CartItem com o preço calculado pelo servidor (nunca do cliente).</summary>
    private async Task<CartItem> BuildItemAsync(Guid cartId, string storeId, AddItemInput input, CancellationToken ct)
    {
        if (input.Kind == "product")
        {
            var product = await db.Products.AsNoTracking()
                .FirstAsync(p => p.StoreId == storeId && p.Id.ToLower() == input.ProductId!.ToLowerInvariant(), ct);
            return new CartItem
            {
                CartId = cartId,
                Kind = "product",
                Quantity = input.Quantity,
                UnitPrice = product.Price,
                Notes = input.Notes,
                ProductId = product.Id,
                ProductName = product.Name,
            };
        }

        var flavorIds = input.FlavorIds!.Select(f => f.ToLowerInvariant()).ToList();
        var flavors = await db.MenuItems.AsNoTracking()
            .Where(m => m.StoreId == storeId && flavorIds.Contains(m.Id.ToLower()))
            .ToListAsync(ct);
        var byId = flavors.ToDictionary(f => f.Id.ToLowerInvariant());
        var dough = string.IsNullOrWhiteSpace(input.Dough) ? "tradicional" : input.Dough!.ToLowerInvariant();
        var crustId = input.Crust?.ToLowerInvariant();
        var crust = crustId is null ? null : PizzaPricing.FindCrust(crustId);
        var extraIds = (input.ExtraIds ?? []).Select(e => e.ToLowerInvariant()).ToList();
        return new CartItem
        {
            CartId = cartId,
            Kind = "pizza",
            Quantity = input.Quantity,
            UnitPrice = PizzaPricing.UnitPrice(
                flavorIds.Select(id => byId[id].Price), input.Size!, crustId, extraIds),
            Notes = input.Notes,
            FlavorIds = flavorIds,
            FlavorNames = flavorIds.Select(id => byId[id].Name).ToList(),
            Size = input.Size,
            Dough = dough,
            Crust = crustId,
            CrustName = crust?.Name,
            ExtraIds = extraIds,
            RemovedIngredients = (input.RemovedIngredients ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).ToList(),
        };
    }
}

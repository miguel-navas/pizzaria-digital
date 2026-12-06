using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Montador e carrinho (S2 — US-301–US-304).
/// - GET /api/stores/{storeId}/builder — PÚBLICO (opções do montador + produtos da loja).
/// - GET/POST/PUT/DELETE /api/cart(/items) — JWT; o servidor é a única fonte
///   de preço (PizzaPricing / Product.Price); preço do cliente é ignorado.
/// - POST /api/cart/sync — JWT; reprecifica o carrinho de convidado e substitui
///   o carrinho ativo, pulando itens inválidos.
/// - POST /api/cart/validate — JWT; recalcula tudo. divergences é sempre []
///   nesta sprint: o cliente nunca envia preços, então não há o que divergir —
///   o bloqueio por divergência é do checkout (S3).
/// - DELETE /api/cart — JWT; limpa o carrinho ativo (204).
///
/// Identidade: só usuário real (Guid na claim NameIdentifier). A identidade
/// demo S0 ("demo-...") não é Guid e recebe 404 user_not_found — mesmo
/// comportamento de /api/account/me.
/// </summary>
public static class CartEndpoints
{
    // --- DTOs de resposta ---
    public record CartItemDto(
        Guid Id, string Kind, int Quantity, decimal UnitPrice, decimal LineTotal, string? Notes,
        List<string>? FlavorIds, List<string>? FlavorNames, string? Size, string? Dough,
        string? Crust, string? CrustName, List<string>? ExtraIds, List<string>? RemovedIngredients,
        string? ProductId, string? ProductName);

    public record CartDto(
        Guid? Id, string? StoreId, List<CartItemDto> Items, decimal Subtotal, decimal Total,
        DateTimeOffset? CreatedAt, DateTimeOffset? UpdatedAt);

    // --- Requests (sem preço em nenhum campo: o cliente nunca envia preço) ---
    public record AddItemRequest(
        string? StoreId, string? Kind,
        List<string>? FlavorIds, string? Size, string? Dough, string? Crust,
        List<string>? ExtraIds, List<string>? RemovedIngredients,
        string? ProductId, string? Notes, int? Quantity);

    public record UpdateQuantityRequest(int? Quantity);

    public record SyncRequest(string? StoreId, List<AddItemRequest>? Items);

    /// <summary>Id do usuário real a partir da claim. Null p/ identidades sem conta (ex.: demo S0).</summary>
    private static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private static CartItemDto ToDto(CartItem i) => new(
        i.Id, i.Kind, i.Quantity, i.UnitPrice, i.UnitPrice * i.Quantity, i.Notes,
        i.Kind == "pizza" ? i.FlavorIds : null,
        i.Kind == "pizza" ? i.FlavorNames : null,
        i.Size, i.Dough, i.Crust, i.CrustName,
        i.Kind == "pizza" ? i.ExtraIds : null,
        i.Kind == "pizza" ? i.RemovedIngredients : null,
        i.Kind == "product" ? i.ProductId : null,
        i.Kind == "product" ? i.ProductName : null);

    private static CartDto ToDto(Cart cart)
    {
        var (subtotal, total) = CartService.Totals(cart);
        return new(cart.Id, cart.StoreId,
            cart.Items.OrderBy(i => i.CreatedAt).Select(ToDto).ToList(),
            subtotal, total, cart.CreatedAt, cart.UpdatedAt);
    }

    private static IResult EmptyCart() => Results.Ok(new
    {
        storeId = (string?)null,
        items = Array.Empty<CartItemDto>(),
        subtotal = 0m,
        total = 0m,
    });

    private static IResult CartResult(Cart? cart) => cart is null ? EmptyCart() : Results.Ok(ToDto(cart));

    private static IResult Error(CartError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };

    private static AddItemInput ToInput(string storeId, AddItemRequest r) => new(
        storeId,
        r.Kind ?? "",
        r.FlavorIds, r.Size, r.Dough, r.Crust, r.ExtraIds, r.RemovedIngredients,
        r.ProductId, r.Notes,
        r.Quantity ?? 1);

    public static void MapCartEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // --- Builder (público): opções do montador + produtos da loja ---
        // Os preços dos SABORES vêm do menu da loja (GET /api/stores/{id}/menu) —
        // não duplicados aqui; o front usa o menu p/ os sabores.
        api.MapGet("/stores/{storeId}/builder", async (string storeId, AppDbContext db, CancellationToken ct) =>
        {
            var store = await db.Stores.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            var products = await db.Products.AsNoTracking()
                .Where(p => p.StoreId == store.Id)
                .OrderBy(p => p.Kind).ThenBy(p => p.Name)
                .Select(p => new { id = p.Id, name = p.Name, description = p.Description, price = p.Price, kind = p.Kind, available = p.Available })
                .ToListAsync(ct);
            return Results.Ok(new
            {
                storeId = store.Id,
                sizes = PizzaPricing.Sizes.Select(s => new
                { id = s.Id, slices = s.Slices, serves = s.Serves, factor = s.Factor }),
                doughs = PizzaPricing.Doughs,
                crusts = PizzaPricing.Crusts.Select(c => new
                {
                    id = c.Id,
                    name = c.Name,
                    surchargeBySize = new Dictionary<string, decimal>
                    {
                        ["P"] = c.SurchargeP,
                        ["M"] = c.SurchargeM,
                        ["G"] = c.SurchargeG,
                    },
                }),
                extras = PizzaPricing.Extras.Select(e => new { id = e.Id, name = e.Name, price = e.Price }),
                products,
            });
        });

        var cart = api.MapGroup("/cart").RequireAuthorization();

        // GET /api/cart — carrinho ativo (NÃO cria vazio à toa).
        cart.MapGet("/", async (ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var found = await svc.GetActiveCartAsync(userId.Value, ct);
            return CartResult(found);
        });

        // POST /api/cart/items — adiciona pizza ou produto (preço calculado no servidor).
        cart.MapPost("/items", async (AddItemRequest req, ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(req.StoreId))
                return Results.BadRequest(new { error = "invalid_request", detail = "storeId é obrigatório" });
            var (item, added, error) = await svc.AddItemAsync(userId.Value, ToInput(req.StoreId, req), ct);
            if (error is not null) return Error(error);
            var cartDto = ToDto(added!);
            // 201 com o item criado + o carrinho recalculado.
            return Results.Created($"/api/cart/items/{item!.Id}", new { item = ToDto(item), cart = cartDto });
        });

        // PUT /api/cart/items/{itemId} — quantidade (0 = remover, decisão S2).
        cart.MapPut("/items/{itemId:guid}", async (Guid itemId, UpdateQuantityRequest req, ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (req.Quantity is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "quantity é obrigatório" });
            var (updated, error) = await svc.UpdateQuantityAsync(userId.Value, itemId, req.Quantity.Value, ct);
            if (error is not null) return Error(error);
            return CartResult(updated);
        });

        // DELETE /api/cart/items/{itemId} — remove o item.
        cart.MapDelete("/items/{itemId:guid}", async (Guid itemId, ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var (updated, error) = await svc.RemoveItemAsync(userId.Value, itemId, ct);
            if (error is not null) return Error(error);
            return CartResult(updated);
        });

        // POST /api/cart/sync — carrinho de convidado: reprecifica, substitui, pula inválidos.
        cart.MapPost("/sync", async (SyncRequest req, ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(req.StoreId))
                return Results.BadRequest(new { error = "invalid_request", detail = "storeId é obrigatório" });
            var inputs = (req.Items ?? []).Select(i => ToInput(req.StoreId, i)).ToList();
            var (synced, error, skipped) = await svc.SyncAsync(userId.Value, req.StoreId, inputs, ct);
            if (error is not null) return Error(error);
            // Carrinho recalculado + itens ignorados (índice original do body + motivo).
            var cartDto = synced is null
                ? new CartDto(null, null, [], 0m, 0m, null, null)
                : ToDto(synced);
            return Results.Ok(new
            {
                cartDto.Id,
                cartDto.StoreId,
                cartDto.Items,
                cartDto.Subtotal,
                cartDto.Total,
                cartDto.CreatedAt,
                cartDto.UpdatedAt,
                skipped = skipped.Select(s => new { index = s.Index, reason = s.Reason }),
            });
        });

        // POST /api/cart/validate — recalcula tudo; divergences sempre [] nesta
        // sprint (o cliente nunca envia preços — ver comentário no topo do arquivo).
        cart.MapPost("/validate", async (ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var found = await svc.GetActiveCartAsync(userId.Value, ct);
            if (found is null)
                return Results.Ok(new { subtotal = 0m, total = 0m, items = Array.Empty<object>(), divergences = Array.Empty<object>() });
            var (subtotal, total) = CartService.Totals(found);
            return Results.Ok(new
            {
                subtotal,
                total,
                items = found.Items.OrderBy(i => i.CreatedAt).Select(i => new
                {
                    itemId = i.Id,
                    unitPrice = i.UnitPrice,
                    lineTotal = i.UnitPrice * i.Quantity,
                }),
                divergences = Array.Empty<object>(),
            });
        });

        // DELETE /api/cart — limpa o carrinho ativo (204, idempotente).
        cart.MapDelete("/", async (ClaimsPrincipal user, CartService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            await svc.ClearAsync(userId.Value, ct);
            return Results.NoContent();
        });
    }
}

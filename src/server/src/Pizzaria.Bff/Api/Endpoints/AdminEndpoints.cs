using System.Security.Claims;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Carts;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Admin de cardápio/preços/promoções por loja + papéis (S4, US-1002) e
/// pausa em 1 clique (US-1003).
/// - /api/admin/stores/{id}/menu — CRUD de item de cardápio (lista inclui os
///   pausados, ao contrário do menu público). Preço é validado no servidor.
/// - /api/admin/stores/{id}/products — CRUD de produto avulso (bebidas etc.).
/// - /api/stores/{id}/promotions — PÚBLICO (só ativas e dentro da validade);
///   /api/admin/stores/{id}/promotions — CRUD admin. A promoção é só cadastro
///   e consulta nesta sprint: o checkout NÃO aplica desconto (motor é S5).
/// - POST /api/admin/users/{userId}/role — SÓ NetworkAdmin.
/// - POST /api/stores/{id}/menu/{itemId}/toggle-availability — admin/KDS da
///   loja; inverte Available (mesmo mecanismo "86" da S1). A pausa é imediata:
///   o menu público só lista Available=true.
/// </summary>
public static class AdminEndpoints
{
    public record MenuItemRequest(
        string? Id, string? Name, string? Description, decimal? Price, string? Category,
        List<string>? Ingredients, bool? Available);
    public record ProductRequest(
        string? Id, string? Name, string? Description, decimal? Price, string? Kind, bool? Available);
    public record ProductDto(string Id, string Name, string Description, decimal Price, string Kind, bool Available);
    public record PromotionRequest(
        string? Name, string? Description, string? DiscountType, decimal? DiscountValue,
        DateTimeOffset? ValidFrom, DateTimeOffset? ValidTo, bool? Active,
        string? Weekdays = null, string? Size = null, string? Category = null);
    public record PromotionDto(
        Guid Id, string StoreId, string Name, string? Description, string DiscountType,
        decimal DiscountValue, DateTimeOffset ValidFrom, DateTimeOffset ValidTo, bool Active,
        string? Weekdays = null, string? Size = null, string? Category = null);
    public record SetRoleRequest(string? Role, string? StoreId);

    private static PromotionDto ToDto(Promotion p) => new(
        p.Id, p.StoreId, p.Name, p.Description, p.DiscountType, p.DiscountValue,
        p.ValidFrom, p.ValidTo, p.Active, p.Weekdays, p.Size, p.Category);

    private static ProductDto ToDto(Product p) => new(p.Id, p.Name, p.Description, p.Price, p.Kind, p.Available);

    public static void MapAdminEndpoints(this WebApplication app)
    {
        // --- Menu público de promoções (só válidas) ---
        app.MapGet("/api/stores/{id}/promotions", async (string id, AdminService svc, CancellationToken ct) =>
        {
            var promos = await svc.ListPromotionsAsync(id, onlyValid: true, ct);
            return Results.Ok(promos.Select(ToDto).ToList());
        });

        var admin = app.MapGroup("/api/admin").RequireAuthorization();

        // --- Papéis: só NetworkAdmin ---
        admin.MapPost("/users/{userId:guid}/role", async (Guid userId, SetRoleRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireNetworkAdminAsync(user, db, ct);
            if (error is not null) return error;
            if (string.IsNullOrWhiteSpace(req.Role))
                return Results.BadRequest(new { error = "invalid_request", detail = "role é obrigatório." });
            var (updated, adminError) = await svc.SetRoleAsync(userId, req.Role, req.StoreId, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Ok(new { id = updated!.Id, role = updated.Role, storeId = updated.StoreId });
        });

        // --- Cardápio por loja ---
        var menu = app.MapGroup("/api/admin/stores/{id}/menu").RequireAuthorization();

        menu.MapGet("/", async (string id, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var items = await svc.ListMenuAsync(id, ct);
            return Results.Ok(items.Select(CatalogEndpoints.ToDto).ToList());
        });

        menu.MapPost("/", async (string id, MenuItemRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            if (req.Name is null || req.Description is null || req.Price is null || req.Category is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "name, description, price e category são obrigatórios." });
            var (item, adminError) = await svc.CreateMenuItemAsync(id, req.Id, req.Name, req.Description, req.Price.Value, req.Category, req.Ingredients, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Created($"/api/admin/stores/{id}/menu/{item!.Id}", CatalogEndpoints.ToDto(item));
        });

        menu.MapPut("/{itemId}", async (string id, string itemId, MenuItemRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (item, adminError) = await svc.UpdateMenuItemAsync(id, itemId, req.Name, req.Description, req.Price, req.Category, req.Ingredients, req.Available, ct);
            return adminError is not null ? AdminAuth.AdminError(adminError) : Results.Ok(CatalogEndpoints.ToDto(item!));
        });

        menu.MapDelete("/{itemId}", async (string id, string itemId, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            return await svc.DeleteMenuItemAsync(id, itemId, ct)
                ? Results.NoContent()
                : Results.NotFound(new { error = "menu_item_not_found" });
        });

        // --- Produtos avulsos por loja ---
        var products = app.MapGroup("/api/admin/stores/{id}/products").RequireAuthorization();

        products.MapGet("/", async (string id, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var list = await svc.ListProductsAsync(id, ct);
            return Results.Ok(list.Select(ToDto).ToList());
        });

        products.MapPost("/", async (string id, ProductRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            if (req.Name is null || req.Description is null || req.Price is null || req.Kind is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "name, description, price e kind são obrigatórios." });
            var (product, adminError) = await svc.CreateProductAsync(id, req.Id, req.Name, req.Description, req.Price.Value, req.Kind, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Created($"/api/admin/stores/{id}/products/{product!.Id}", ToDto(product));
        });

        products.MapPut("/{productId}", async (string id, string productId, ProductRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (product, adminError) = await svc.UpdateProductAsync(id, productId, req.Name, req.Description, req.Price, req.Kind, req.Available, ct);
            return adminError is not null ? AdminAuth.AdminError(adminError) : Results.Ok(ToDto(product!));
        });

        products.MapDelete("/{productId}", async (string id, string productId, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            return await svc.DeleteProductAsync(id, productId, ct)
                ? Results.NoContent()
                : Results.NotFound(new { error = "product_not_found" });
        });

        // --- Promoções por loja (admin: todas; público: só válidas, acima) ---
        var promos = app.MapGroup("/api/admin/stores/{id}/promotions").RequireAuthorization();

        promos.MapGet("/", async (string id, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var list = await svc.ListPromotionsAsync(id, onlyValid: false, ct);
            return Results.Ok(list.Select(ToDto).ToList());
        });

        promos.MapPost("/", async (string id, PromotionRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            if (req.Name is null || req.DiscountType is null || req.DiscountValue is null || req.ValidFrom is null || req.ValidTo is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "name, discountType, discountValue, validFrom e validTo são obrigatórios." });
            var (promo, adminError) = await svc.CreatePromotionAsync(id, req.Name, req.Description, req.DiscountType, req.DiscountValue.Value, req.ValidFrom.Value, req.ValidTo.Value, req.Active ?? true, req.Weekdays, req.Size, req.Category, ct);
            return adminError is not null
                ? AdminAuth.AdminError(adminError)
                : Results.Created($"/api/admin/stores/{id}/promotions/{promo!.Id}", ToDto(promo));
        });

        promos.MapPut("/{promotionId:guid}", async (string id, Guid promotionId, PromotionRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (promo, adminError) = await svc.UpdatePromotionAsync(id, promotionId, req.Name, req.Description, req.DiscountType, req.DiscountValue, req.ValidFrom, req.ValidTo, req.Active, req.Weekdays, req.Size, req.Category, ct);
            return adminError is not null ? AdminAuth.AdminError(adminError) : Results.Ok(ToDto(promo!));
        });

        promos.MapDelete("/{promotionId:guid}", async (string id, Guid promotionId, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            return await svc.DeletePromotionAsync(id, promotionId, ct)
                ? Results.NoContent()
                : Results.NotFound(new { error = "promotion_not_found" });
        });

        // --- Pausa em 1 clique (US-1003): admin/KDS da loja ---
        app.MapPost("/api/stores/{id}/menu/{itemId}/toggle-availability", async (
            string id, string itemId, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (item, adminError) = await svc.ToggleMenuItemAvailabilityAsync(id, itemId, ct);
            return adminError is not null ? AdminAuth.AdminError(adminError) : Results.Ok(CatalogEndpoints.ToDto(item!));
        }).RequireAuthorization();
    }
}

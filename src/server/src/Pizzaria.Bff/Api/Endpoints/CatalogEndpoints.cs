using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Promotions;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Catálogo público + disponibilidade (S1, primeira parte — SÓ loja e catálogo):
/// US-201 / PIZ-24 (seleção de loja), US-202 / PIZ-25 (home da loja),
/// US-203 / PIZ-26 (cardápio por categoria + busca), US-204 / PIZ-27 ("86").
/// Rotas sob /api (o nginx já faz proxy de /api/ para o BFF). As rotas S0
/// (/stores, /auth, /session, /health) NÃO foram alteradas.
/// </summary>
public static class CatalogEndpoints
{
    /// <summary>Categorias válidas do cardápio (PRD v1.2).</summary>
    public static readonly string[] Categories = ["salgada", "doce", "vegetariana"];

    /// <summary>
    /// Loja. Status ("Aberta"/"Fechada") é derivado de IsOpen (S1) — o
    /// status EFETIVO é openNow (S6, US-1004): IsOpen && !IsPaused && dentro
    /// da janela de hoje (HoursJson, fuso America/Sao_Paulo). queueLength =
    /// pedidos ativos da loja; peak = fila >= 5 (limiar provisório).
    /// </summary>
    public record StoreDto(string Id, string Name, string Address, string Hours, string Status,
        double Latitude, double Longitude, double? DistanceKm,
        bool IsPaused = false, string? HoursJson = null, bool OpenNow = false,
        int QueueLength = 0, bool Peak = false);

    /// <summary>
    /// Item do cardápio. originalPrice é sempre o preço base; promotionalPrice
    /// é o preço com a melhor promoção automática aplicável (S5, US-801) e
    /// promotionName o nome dela — null quando não há promoção p/ o item.
    /// O preço riscado usa o preço base (tamanho M): promoções por Size P/G
    /// não afetam o menu (afetam o checkout, com o tamanho escolhido).
    /// </summary>
    public record MenuItemDto(string Id, string Name, string Description, decimal Price,
        string Category, bool Available, List<string> Ingredients,
        decimal OriginalPrice, decimal? PromotionalPrice, string? PromotionName);

    public record StampsDto(int Current, int Goal);

    public record HomeDto(StoreDto Store, string[] Promotions, string[] Categories, StampsDto Stamps, object? LastOrder);

    public record SetAvailabilityRequest(bool? Available);

    /// <summary>
    /// DTO da loja com os campos calculados (S6, US-1004): openNow
    /// (efetivamente aberta agora), queueLength (pedidos ativos) e peak.
    /// </summary>
    public static async Task<StoreDto> ToDtoAsync(
        AppDbContext db, Store s, CancellationToken ct, double? distanceKm = null, DateTimeOffset? now = null)
    {
        var moment = now ?? DateTimeOffset.UtcNow;
        var queueLength = await StoreHours.QueueLengthAsync(db, s.Id, ct);
        return new(
            s.Id, s.Name, s.Address, s.Hours, s.IsOpen ? "Aberta" : "Fechada",
            s.Latitude, s.Longitude, distanceKm,
            s.IsPaused, s.HoursJson, StoreHours.IsEffectivelyOpen(s, moment),
            queueLength, StoreHours.IsPeak(queueLength));
    }

    public static MenuItemDto ToDto(MenuItem m) => new(
        m.Id, m.Name, m.Description, m.Price, m.Category, m.Available, m.Ingredients,
        OriginalPrice: m.Price, PromotionalPrice: null, PromotionName: null);

    /// <summary>Item do cardápio com o preço riscado da melhor promoção (S5, US-801).</summary>
    public static MenuItemDto ToDto(MenuItem m, PromotionEvaluation? promo)
    {
        if (promo is null) return ToDto(m);
        var promotionalPrice = Math.Max(0m,
            decimal.Round(m.Price - promo.Amount, 2, MidpointRounding.AwayFromZero));
        return new(
            m.Id, m.Name, m.Description, m.Price, m.Category, m.Available, m.Ingredients,
            OriginalPrice: m.Price, PromotionalPrice: promotionalPrice, PromotionName: promo.Promotion.Name);
    }

    /// <summary>Distância geodésica em km (fórmula de haversine, raio terrestre 6371 km).</summary>
    public static double HaversineKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double earthRadiusKm = 6371.0;
        var dLat = DegreesToRadians(lat2 - lat1);
        var dLon = DegreesToRadians(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(DegreesToRadians(lat1)) * Math.Cos(DegreesToRadians(lat2))
            * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return 2 * earthRadiusKm * Math.Asin(Math.Sqrt(a));
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180.0;

    /// <summary>
    /// Normalização simples para a busca (US-203): minúsculas + remoção de acentos
    /// (decomposição NFD, descarta marcas de combinação). Ex.: "orégano" → "oregano",
    /// então q=oregano casa com o ingrediente "orégano".
    /// </summary>
    public static string Normalize(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(ch);
        }
        return sb.ToString().ToLowerInvariant();
    }

    public static void MapCatalogEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        // US-201 / PIZ-24 — lista pública de lojas. Com lat/lng: ordena pela
        // distância (haversine, km, 1 casa decimal); sem: ordena por nome.
        // Se só um dos dois vier, trata como ausente (distanceKm null, ordem por nome).
        api.MapGet("/stores", async (double? lat, double? lng, AppDbContext db, CancellationToken ct) =>
        {
            var stores = await db.Stores.AsNoTracking().ToListAsync(ct);
            var hasLocation = lat is not null && lng is not null;
            var withDistance = stores
                .Select(s => (Store: s, Distance: hasLocation
                    ? HaversineKm(lat!.Value, lng!.Value, s.Latitude, s.Longitude)
                    : (double?)null))
                .ToList();
            var ordered = hasLocation
                ? withDistance.OrderBy(x => x.Distance).ThenBy(x => x.Store.Name, StringComparer.Ordinal)
                : withDistance.OrderBy(x => x.Store.Name, StringComparer.Ordinal);
            var dtos = new List<StoreDto>();
            foreach (var x in ordered)
                dtos.Add(await ToDtoAsync(db, x.Store, ct,
                    x.Distance is null ? null : Math.Round(x.Distance.Value, 1)));
            return Results.Ok(dtos);
        });

        // US-201 / PIZ-24 — detalhe de uma loja.
        api.MapGet("/stores/{id}", async (string id, AppDbContext db, CancellationToken ct) =>
        {
            var store = await FindStoreAsync(db, id, ct);
            return store is null
                ? Results.NotFound(new { error = "store_not_found" })
                : Results.Ok(await ToDtoAsync(db, store, ct));
        });

        // US-202 / PIZ-25 — home da loja em uma chamada: loja, promoções,
        // categorias, selos de fidelidade e último pedido.
        // HONESTIDADE S1: promotions é [] porque o motor de promoções é S5
        // (US-801) — não inventar promoções. stamps 0/10 e lastOrder null são
        // honestos sem conta logada: US-101 (cadastro/login) foi adiada, então
        // não há usuário para acumular selos nem histórico de pedidos. Quando
        // US-101/US-501 chegarem, estes campos passam a vir do usuário/pedidos.
        api.MapGet("/stores/{id}/home", async (string id, AppDbContext db, CancellationToken ct) =>
        {
            var store = await FindStoreAsync(db, id, ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            return Results.Ok(new HomeDto(
                await ToDtoAsync(db, store, ct),
                Promotions: [],
                Categories: Categories,
                Stamps: new StampsDto(Current: 0, Goal: 10),
                LastOrder: null));
        });

        // US-203 / PIZ-26 + US-204 / PIZ-27 — cardápio da loja. Retorna SOMENTE
        // itens disponíveis (available=true): item pausado ("86") some do
        // cardápio sem republicar. category inválida → 400; loja inexistente → 404.
        // q casa nome/descrição/ingredientes, case-insensitive, com normalização
        // simples (sem acentos). O filtro de q roda em memória após o filtro
        // traduzível (loja/categoria/disponível) para funcionar igual no
        // InMemory e no Postgres. S5 (US-801): cada item traz o preço riscado
        // da melhor promoção automática aplicável (originalPrice /
        // promotionalPrice / promotionName).
        api.MapGet("/stores/{id}/menu", async (string id, string? category, string? q, AppDbContext db, PromotionEngine engine, CancellationToken ct) =>
        {
            var store = await FindStoreAsync(db, id, ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            if (category is not null && !Categories.Contains(category, StringComparer.OrdinalIgnoreCase))
                return Results.BadRequest(new { error = "invalid_category", category, validCategories = Categories });

            var query = db.MenuItems.AsNoTracking()
                .Where(m => m.StoreId == store.Id && m.Available);
            if (category is not null)
            {
                var normalizedCategory = category.ToLowerInvariant();
                query = query.Where(m => m.Category == normalizedCategory);
            }
            var items = await query.OrderBy(m => m.Name).ToListAsync(ct);
            if (!string.IsNullOrWhiteSpace(q))
            {
                var needle = Normalize(q);
                items = items.Where(m =>
                    Normalize(m.Name).Contains(needle, StringComparison.Ordinal)
                    || Normalize(m.Description).Contains(needle, StringComparison.Ordinal)
                    || m.Ingredients.Any(i => Normalize(i).Contains(needle, StringComparison.Ordinal))).ToList();
            }
            var now = DateTimeOffset.UtcNow;
            var dtos = new List<MenuItemDto>();
            foreach (var item in items)
            {
                var promo = await engine.BestForMenuItemAsync(store.Id, item, now, ct);
                dtos.Add(ToDto(item, promo));
            }
            return Results.Ok(dtos);
        });

        // US-204 / PIZ-27 — pausar/reativar um item do cardápio ("86").
        // S4 (US-1002/US-1003): exige admin da loja (StoreAdmin da própria loja
        // ou NetworkAdmin) — a liberação p/ qualquer usuário autenticado era
        // provisória na S1 e foi fechada aqui. O toggle de 1 clique vive em
        // AdminEndpoints (POST .../toggle-availability) e usa o mesmo mecanismo.
        api.MapPost("/stores/{id}/menu/{itemId}/availability", async (
            string id, string itemId, SetAvailabilityRequest req, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var (_, authError) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (authError is not null) return authError;
            if (req.Available is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "available é obrigatório (bool)" });
            var store = await FindStoreAsync(db, id, ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            var item = await db.MenuItems.FirstOrDefaultAsync(
                m => m.StoreId == store.Id && m.Id.ToLower() == itemId.ToLowerInvariant(), ct);
            if (item is null) return Results.NotFound(new { error = "menu_item_not_found" });
            item.Available = req.Available.Value;
            await db.SaveChangesAsync(ct);
            return Results.Ok(ToDto(item));
        }).RequireAuthorization();
    }

    // Busca case-insensitive (consistente com StoreCatalog.Find da S0).
    private static Task<Store?> FindStoreAsync(AppDbContext db, string id, CancellationToken ct) =>
        db.Stores.AsNoTracking().FirstOrDefaultAsync(s => s.Id.ToLower() == id.ToLowerInvariant(), ct);
}

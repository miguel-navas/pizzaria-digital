using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Catalog;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Loyalty;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Endpoints da Sprint S6 (US-104/US-903/US-904/US-1004/US-1005).
/// - GET /api/loyalty/redeemable?storeId= — US-903; sabores resgatáveis.
/// - GET /api/loyalty/redemptions — US-903; meus resgates.
/// - GET /api/account/me/export — US-104 (LGPD); meus dados.
/// - DELETE /api/account/me — US-104 (LGPD); anonimiza a conta.
/// - GET /api/admin/stores/{id}/hours e PUT /api/admin/stores/{id}/hours — US-1004; horário de funcionamento.
///   O PUT aceita hoursText (alias de hours) e hoursJson como string canônica
///   OU objeto com chaves por nome (formato do front) — ver StoreHours.NormalizeHoursJson;
///   o GET devolve hoursJson no formato por nome do front.
/// - GET /api/admin/reports/sales e /summary — US-1005; relatórios da rede.
///
/// Identidade: só usuário real (Guid na claim NameIdentifier). A identidade
/// demo S0 ("demo-...") não é Guid e recebe 404 user_not_found nos endpoints
/// de dono — exceto nos de admin, onde vale como NetworkAdmin (AdminAuth).
/// </summary>
public static class Sprint6Endpoints
{
    public record DeleteAccountRequest(string? Password);
    /// <summary>
    /// Corpo do PUT /api/admin/stores/{id}/hours. HoursText é o alias de Hours
    /// usado pelo front; HoursJson aceita string canônica ou objeto com chaves
    /// por nome (JsonElement — string em HoursJson quebraria a desserialização
    /// do objeto do front; ver StoreHours.NormalizeHoursJson).
    /// </summary>
    public record StoreHoursRequest(bool? IsOpen, bool? IsPaused, string? Hours, string? HoursText, JsonElement? HoursJson);
    public record RedeemableFlavorDto(string MenuItemId, string Name, string Category, decimal Price);
    public record RedemptionDto(Guid Id, string OrderNumber, string FlavorName, string StoreId, DateTimeOffset RedeemedAt);

    private static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>
    /// Escopo do relatório (US-1005): store_admin é forçado à própria loja
    /// (o storeId da query é ignorado); network_admin usa o storeId informado
    /// (null = rede toda; loja inexistente → 404 store_not_found).
    /// </summary>
    private static async Task<(string? StoreId, IResult? Error)> ResolveReportStoreAsync(
        Actor actor, string? storeId, AppDbContext db, CancellationToken ct)
    {
        if (actor.IsNetworkAdmin)
        {
            if (string.IsNullOrWhiteSpace(storeId)) return (null, null);
            var exists = await db.Stores.AsNoTracking()
                .AnyAsync(s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct);
            if (!exists) return (null, Results.NotFound(new { error = "store_not_found" }));
            return (storeId, null);
        }
        return (actor.StoreId, null);
    }

    public static void MapSprint6Endpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api").RequireAuthorization();

        // --- US-903: sabores resgatáveis ---
        api.MapGet("/loyalty/redeemable", async (
            string? storeId, ClaimsPrincipal user, AppDbContext db, LoyaltyService loyalty, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(storeId))
                return Results.BadRequest(new { error = "invalid_request", detail = "storeId é obrigatório (query ?storeId=...)." });
            var store = await db.Stores.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            var flavors = await loyalty.RedeemableFlavorsAsync(store.Id, DateTimeOffset.UtcNow, ct);
            return Results.Ok(new
            {
                storeId = store.Id,
                flavors = flavors.Select(f => new RedeemableFlavorDto(f.Id, f.Name, f.Category, f.Price)).ToList(),
            });
        });

        // --- US-903: meus resgates ---
        api.MapGet("/loyalty/redemptions", async (ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var redemptions = await db.LoyaltyRedemptions.AsNoTracking()
                .Where(r => r.UserId == userId.Value)
                .OrderByDescending(r => r.RedeemedAt)
                .ToListAsync(ct);
            var numbers = await db.Orders.AsNoTracking()
                .Where(o => redemptions.Select(r => r.OrderId).Contains(o.Id))
                .ToDictionaryAsync(o => o.Id, o => o.Number, ct);
            return Results.Ok(redemptions.Select(r => new RedemptionDto(
                r.Id,
                numbers.TryGetValue(r.OrderId, out var n) ? n : "?",
                r.FlavorName, r.StoreId, r.RedeemedAt)).ToList());
        });

        // --- US-104 (LGPD): exportação dos meus dados ---
        api.MapGet("/account/me/export", async (ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            var export = await svc.ExportAsync(userId.Value, ct);
            if (export is null) return Results.NotFound(new { error = "user_not_found" });
            return Results.Ok(new
            {
                profile = export.Profile,
                addresses = export.Addresses.Select(AccountEndpoints.ToDto).ToList(),
                orders = export.Orders,
                loyaltyStamps = export.LoyaltyStamps,
                loyaltyRedemptions = export.LoyaltyRedemptions,
                couponUses = export.CouponUses,
                pushSubscriptions = export.PushSubscriptionEndpoints.Select(e => new { endpoint = e }).ToList(),
                notificationLogs = export.NotificationLogs,
            });
        });

        // --- US-104 (LGPD): exclusão (anonimização) da conta ---
        // DELETE com corpo explícito ([FromBody]): o minimal API não infere
        // corpo no DELETE — ver o mesmo padrão no Sprint5Endpoints (que usa
        // query string p/ DELETE sem corpo).
        api.MapDelete("/account/me", async (
            [FromBody] DeleteAccountRequest req, ClaimsPrincipal user, AccountService svc, CancellationToken ct) =>
        {
            var userId = CurrentUserId(user);
            if (userId is null) return Results.NotFound(new { error = "user_not_found" });
            if (string.IsNullOrWhiteSpace(req.Password))
                return Results.BadRequest(new { error = "invalid_request", detail = "password é obrigatório." });
            var result = await svc.DeleteAccountAsync(userId.Value, req.Password, ct);
            return result switch
            {
                DeleteAccountResult.Deleted => Results.NoContent(),
                DeleteAccountResult.WrongPassword => Results.Json(
                    new { error = "wrong_password", detail = "Senha incorreta." }, statusCode: 403),
                DeleteAccountResult.AdminCannotDelete => Results.Json(
                    new { error = "admin_account_cannot_delete", detail = "Contas de administrador não podem ser excluídas por aqui." },
                    statusCode: 403),
                _ => Results.NotFound(new { error = "user_not_found" }),
            };
        });

        // --- US-1004: horário de funcionamento da loja ---
        var adminStores = app.MapGroup("/api/admin/stores/{id}").RequireAuthorization();
        adminStores.MapGet("/hours", async (
            string id, ClaimsPrincipal user, AppDbContext db, CancellationToken ct) =>
        {
            var (_, authError) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (authError is not null) return authError;
            var store = await db.Stores.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id.ToLower() == id.ToLowerInvariant(), ct);
            if (store is null) return Results.NotFound(new { error = "store_not_found" });
            return Results.Ok(new
            {
                storeId = store.Id,
                isOpen = store.IsOpen,
                isPaused = store.IsPaused,
                hoursText = store.Hours,
                hoursJson = StoreHours.ToNamedHoursJson(store.HoursJson),
            });
        });
        adminStores.MapPut("/hours", async (
            string id, StoreHoursRequest req, ClaimsPrincipal user, AppDbContext db, AdminService svc, CancellationToken ct) =>
        {
            var (_, authError) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (authError is not null) return authError;
            var (normalizedHoursJson, normalizeError) = StoreHours.NormalizeHoursJson(req.HoursJson);
            if (normalizeError is not null)
                return Results.BadRequest(new { error = "invalid_hours", detail = normalizeError });
            var (store, adminError) = await svc.UpdateStoreHoursAsync(
                id, req.IsOpen, req.IsPaused, req.Hours ?? req.HoursText, normalizedHoursJson, ct);
            if (adminError is not null) return AdminAuth.AdminError(adminError);
            return Results.Ok(await CatalogEndpoints.ToDtoAsync(db, store!, ct));
        });

        // --- US-1005: relatórios da rede ---
        var reports = app.MapGroup("/api/admin/reports").RequireAuthorization();

        reports.MapGet("/sales", async (
            string? storeId, string? from, string? to, ClaimsPrincipal user, AppDbContext db, ReportsService svc, CancellationToken ct) =>
        {
            var (actor, authError) = await AdminAuth.RequireAdminAsync(user, db, ct);
            if (authError is not null || actor is null) return authError!;
            var (effectiveStore, scopeError) = await ResolveReportStoreAsync(actor, storeId, db, ct);
            if (scopeError is not null) return scopeError;
            var (range, rangeError) = ReportsService.ResolveRange(from, to);
            if (rangeError is not null)
                return Results.BadRequest(new { error = "invalid_date_range", detail = rangeError });
            var report = await svc.SalesAsync(effectiveStore, range!.From, range.To, ct);
            return Results.Ok(report);
        });

        reports.MapGet("/summary", async (
            string? storeId, string? from, string? to, ClaimsPrincipal user, AppDbContext db, ReportsService svc, CancellationToken ct) =>
        {
            var (actor, authError) = await AdminAuth.RequireAdminAsync(user, db, ct);
            if (authError is not null || actor is null) return authError!;
            var (effectiveStore, scopeError) = await ResolveReportStoreAsync(actor, storeId, db, ct);
            if (scopeError is not null) return scopeError;
            var (range, rangeError) = ReportsService.ResolveRange(from, to);
            if (rangeError is not null)
                return Results.BadRequest(new { error = "invalid_date_range", detail = rangeError });
            var report = await svc.SummaryAsync(effectiveStore, range!.From, range.To, ct);
            return Results.Ok(new
            {
                report.Orders,
                report.Revenue,
                report.AverageTicket,
                report.AvgPrepMinutes,
                report.AvgDeliveryMinutes,
                period = new { from = report.Period.From, to = report.Period.To },
            });
        });
    }
}

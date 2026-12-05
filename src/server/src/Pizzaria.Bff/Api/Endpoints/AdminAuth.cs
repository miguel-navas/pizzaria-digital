using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Admin;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Ator autenticado p/ os endpoints admin/KDS (S4, US-1002/US-1003/US-1001).
/// O papel é lido DO BANCO (AppUser.Role/StoreId) a cada requisição — fonte
/// de verdade; a claim "role" do JWT é só informativa. Em Development, a
/// identidade demo S0 ("demo-...") vale como NetworkAdmin (conta admin demo).
/// </summary>
public sealed record Actor(string UserId, string Role, string? StoreId, bool IsDemoAdmin)
{
    public bool IsAdmin => UserRoles.IsAdmin(Role);
    public bool IsNetworkAdmin => Role == UserRoles.NetworkAdmin;
    public bool CanManageStore(string storeId) =>
        IsNetworkAdmin || (Role == UserRoles.StoreAdmin
            && StoreId is not null
            && string.Equals(StoreId, storeId, StringComparison.OrdinalIgnoreCase));
}

public static class AdminAuth
{
    public static Guid? CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    /// <summary>Resolve o ator a partir da claim. Null = identidade sem conta (ex.: demo fora do padrão).</summary>
    public static async Task<Actor?> ResolveActorAsync(ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var rawId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (rawId is null) return null;
        if (Guid.TryParse(rawId, out var id))
        {
            var appUser = await db.AppUsers.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);
            if (appUser is null) return null;
            return new Actor(appUser.Id.ToString(), appUser.Role, appUser.StoreId, false);
        }
        // Demo S0 (só existe em Development): conta admin demo histórica.
        if (rawId.StartsWith("demo-", StringComparison.Ordinal))
            return new Actor(rawId, UserRoles.NetworkAdmin, null, true);
        return null;
    }

    /// <summary>
    /// Exige admin (qualquer loja) — p/ endpoints de rede. Retorna (ator, erro):
    /// erro 404 user_not_found quando não há conta; 403 forbidden quando o
    /// papel é customer. O endpoint retorna o erro quando não-null.
    /// </summary>
    public static async Task<(Actor? Actor, IResult? Error)> RequireAdminAsync(
        ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var actor = await ResolveActorAsync(user, db, ct);
        if (actor is null)
            return (null, Results.NotFound(new { error = "user_not_found" }));
        if (!actor.IsAdmin)
            return (null, Results.Json(
                new { error = "forbidden", detail = "Esta operação exige papel de administrador (store_admin ou network_admin)." },
                statusCode: 403));
        return (actor, null);
    }

    /// <summary>
    /// Exige admin DA LOJA informada: NetworkAdmin passa em qualquer loja;
    /// StoreAdmin só na própria (403 caso contrário).
    /// </summary>
    public static async Task<(Actor? Actor, IResult? Error)> RequireStoreAdminAsync(
        ClaimsPrincipal user, AppDbContext db, string storeId, CancellationToken ct)
    {
        var (actor, error) = await RequireAdminAsync(user, db, ct);
        if (error is not null || actor is null) return (actor, error);
        if (!actor.CanManageStore(storeId))
            return (null, Results.Json(
                new { error = "forbidden", detail = $"O administrador desta conta só gerencia a loja {actor.StoreId}." },
                statusCode: 403));
        return (actor, null);
    }

    /// <summary>Exige NetworkAdmin (só p/ atribuição de papéis).</summary>
    public static async Task<(Actor? Actor, IResult? Error)> RequireNetworkAdminAsync(
        ClaimsPrincipal user, AppDbContext db, CancellationToken ct)
    {
        var actor = await ResolveActorAsync(user, db, ct);
        if (actor is null)
            return (null, Results.NotFound(new { error = "user_not_found" }));
        if (!actor.IsNetworkAdmin)
            return (null, Results.Json(
                new { error = "forbidden", detail = "Esta operação exige papel network_admin." },
                statusCode: 403));
        return (actor, null);
    }

    public static IResult AdminError(AdminError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };
}

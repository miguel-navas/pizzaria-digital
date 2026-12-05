using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Auth;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Stores;

namespace Pizzaria.Bff.Api.Endpoints;

public static class Endpoints
{
    public record LoginRequest(string Email, string Password);
    public record RefreshRequest(string RefreshToken);
    public record LoginResponse(string AccessToken, string RefreshToken, DateTimeOffset AccessExpiresAt);
    public record SetStoreRequest(string StoreId);

    public static void MapAll(this WebApplication app)
    {
        // Info / liveness / readiness (US-006 / PIZ-19)
        app.MapGet("/", () => Results.Ok(new { name = "Pizzaria.Bff", version = "0.1.0-s0", status = "ok" }));
        app.MapGet("/info", () => Results.Ok(new
        {
            name = "Pizzaria.Bff",
            version = "0.1.0-s0",
            environment = app.Environment.EnvironmentName,
            databaseProvider = app.Configuration["Database:Provider"],
        }));
        app.MapGet("/health", () => Results.Ok(new { status = "Healthy" }));
        app.MapGet("/health/ready", async (AppDbContext db) =>
        {
            try
            {
                var canConnect = await db.Database.CanConnectAsync();
                return canConnect
                    ? Results.Ok(new { status = "Healthy", database = "ok" })
                    : Results.StatusCode(503);
            }
            catch (Exception ex)
            {
                return Results.Json(new { status = "Unhealthy", database = "error", error = ex.Message },
                    statusCode: 503);
            }
        });

        // Auth (US-003 / PIZ-16)
        var auth = app.MapGroup("/auth");
        auth.MapPost("/login", async (LoginRequest req, AuthService svc, CancellationToken ct) =>
        {
            var tokens = await svc.LoginAsync(req.Email, req.Password, ct);
            return tokens is null
                ? Results.Unauthorized()
                : Results.Ok(new LoginResponse(tokens.AccessToken, tokens.RefreshToken, tokens.AccessExpiresAt));
        });
        auth.MapPost("/refresh", async (RefreshRequest req, AuthService svc, CancellationToken ct) =>
        {
            var tokens = await svc.RefreshAsync(req.RefreshToken, ct);
            return tokens is null
                ? Results.Unauthorized()
                : Results.Ok(new LoginResponse(tokens.AccessToken, tokens.RefreshToken, tokens.AccessExpiresAt));
        });
        auth.MapPost("/logout", async (RefreshRequest req, AuthService svc, CancellationToken ct) =>
            await svc.LogoutAsync(req.RefreshToken, ct) ? Results.NoContent() : Results.Unauthorized())
            .RequireAuthorization();

        // Lojas + sessão (US-003 / PIZ-16; persistência S1 US-101).
        // POST persiste PreferredStoreId no usuário real (além da sessão em memória);
        // GET prefere o valor persistido quando houver. Decisão documentada em
        // AccountEndpoints/README: a sessão em memória continua valendo p/ demo e
        // como fallback; o persistido sobrevive a restart e vence em divergência.
        app.MapGet("/stores", () => Results.Ok(StoreCatalog.Stores));
        app.MapPost("/session/store", async (SetStoreRequest req, IStoreSessionService sessions, AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
            if (!sessions.TrySet(userId, req.StoreId)) return Results.NotFound(new { error = "store_not_found", req.StoreId });
            var store = StoreCatalog.Find(req.StoreId)!;
            if (Guid.TryParse(userId, out var guid))
            {
                var appUser = await db.AppUsers.FirstOrDefaultAsync(u => u.Id == guid, ct);
                if (appUser is not null)
                {
                    appUser.PreferredStoreId = store.Id;
                    appUser.UpdatedAt = DateTimeOffset.UtcNow;
                    await db.SaveChangesAsync(ct);
                }
            }
            return Results.Ok(new { storeId = store.Id, store });
        }).RequireAuthorization();
        app.MapGet("/session/store", async (IStoreSessionService sessions, AppDbContext db, ClaimsPrincipal user, CancellationToken ct) =>
        {
            var userId = user.FindFirstValue(ClaimTypes.NameIdentifier)!;
            string? storeId = null;
            if (Guid.TryParse(userId, out var guid))
            {
                var preferred = await db.AppUsers.AsNoTracking()
                    .Where(u => u.Id == guid).Select(u => u.PreferredStoreId)
                    .FirstOrDefaultAsync(ct);
                if (preferred is not null && StoreCatalog.Find(preferred) is not null)
                    storeId = preferred;
            }
            storeId ??= sessions.Get(userId);
            var store = storeId is null ? null : StoreCatalog.Find(storeId);
            return Results.Ok(new { storeId, store });
        }).RequireAuthorization();

        // Outbox demo (US-004 / PIZ-17): grava um evento na mesma transação da operação.
        // O login/logout já demonstra o mesmo padrão; este endpoint é a demonstração explícita/genérica.
        app.MapPost("/outbox/demo", async (JsonElement body, AppDbContext db, CancellationToken ct) =>
        {
            var type = body.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String
                ? t.GetString()! : "DemoEvent";
            var payload = body.TryGetProperty("payload", out var p) ? p.GetRawText() : "{}";
            var msg = new OutboxMessage { Type = type, Payload = payload };
            db.OutboxMessages.Add(msg);
            await db.SaveChangesAsync(ct);
            return Results.Accepted($"/outbox/demo/{msg.Id}", new { id = msg.Id, msg.Type, msg.CreatedAt });
        }).RequireAuthorization();

        // Endpoint protegido de exemplo (prova que JWT é exigido)
        app.MapGet("/me", (ClaimsPrincipal user) => Results.Ok(new
        {
            userId = user.FindFirstValue(ClaimTypes.NameIdentifier),
            email = user.FindFirstValue(ClaimTypes.Email),
        })).RequireAuthorization();
    }
}

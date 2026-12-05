using System.Security.Claims;
using Pizzaria.Bff.Delivery;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Endpoints;

/// <summary>
/// Zonas de entrega por loja (S4, US-601).
/// - GET /api/stores/{id}/delivery-zones — PÚBLICO; só zonas ativas (é o que
///   o checkout usa p/ calcular o frete; fora da área = sem zona ativa).
/// - POST/PUT/DELETE /api/admin/stores/{id}/delivery-zones — admin da loja
///   (StoreAdmin da própria loja ou NetworkAdmin). Valores da S3 reaproveitados
///   no seed (0–3 km R$ 5,00; 3–6 km R$ 8,00) — provisórios, a confirmar.
/// </summary>
public static class DeliveryZoneEndpoints
{
    public record ZoneDto(Guid Id, string StoreId, double MinKm, double MaxKm, decimal Fee, bool Active);
    public record ZoneRequest(double? MinKm, double? MaxKm, decimal? Fee, bool? Active);

    public static ZoneDto ToDto(DeliveryZone z) => new(z.Id, z.StoreId, z.MinKm, z.MaxKm, z.Fee, z.Active);

    private static IResult ZoneError(ZoneError e) => e.StatusCode switch
    {
        404 => Results.NotFound(new { error = e.Code, detail = e.Detail }),
        _ => Results.BadRequest(new { error = e.Code, detail = e.Detail }),
    };

    public static void MapDeliveryZoneEndpoints(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/stores/{id}/delivery-zones", async (string id, DeliveryZoneService svc, CancellationToken ct) =>
        {
            var zones = await svc.ListAsync(id, includeInactive: false, ct);
            return Results.Ok(zones.Select(ToDto).ToList());
        });

        var admin = app.MapGroup("/api/admin/stores/{id}/delivery-zones").RequireAuthorization();

        admin.MapGet("/", async (string id, ClaimsPrincipal user, AppDbContext db, DeliveryZoneService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var zones = await svc.ListAsync(id, includeInactive: true, ct);
            return Results.Ok(zones.Select(ToDto).ToList());
        });

        admin.MapPost("/", async (string id, ZoneRequest req, ClaimsPrincipal user, AppDbContext db, DeliveryZoneService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            if (req.MinKm is null || req.MaxKm is null || req.Fee is null)
                return Results.BadRequest(new { error = "invalid_request", detail = "minKm, maxKm e fee são obrigatórios." });
            var (zone, zoneError) = await svc.CreateAsync(id, req.MinKm.Value, req.MaxKm.Value, req.Fee.Value, req.Active ?? true, ct);
            return zoneError is not null
                ? ZoneError(zoneError)
                : Results.Created($"/api/admin/stores/{id}/delivery-zones/{zone!.Id}", ToDto(zone));
        });

        admin.MapPut("/{zoneId:guid}", async (string id, Guid zoneId, ZoneRequest req, ClaimsPrincipal user, AppDbContext db, DeliveryZoneService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            var (zone, zoneError) = await svc.UpdateAsync(id, zoneId, req.MinKm, req.MaxKm, req.Fee, req.Active, ct);
            return zoneError is not null ? ZoneError(zoneError) : Results.Ok(ToDto(zone!));
        });

        admin.MapDelete("/{zoneId:guid}", async (string id, Guid zoneId, ClaimsPrincipal user, AppDbContext db, DeliveryZoneService svc, CancellationToken ct) =>
        {
            var (_, error) = await AdminAuth.RequireStoreAdminAsync(user, db, id, ct);
            if (error is not null) return error;
            return await svc.DeleteAsync(id, zoneId, ct)
                ? Results.NoContent()
                : Results.NotFound(new { error = "delivery_zone_not_found" });
        });
    }
}

using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Delivery;

/// <summary>Erro de validação de zona (400/404) — o endpoint traduz p/ {error, detail}.</summary>
public sealed record ZoneError(string Code, int StatusCode, string Detail);

/// <summary>
/// Zonas de entrega por loja (S4, US-601). O checkout (S3) passa a usar as
/// zonas da loja em vez da regra fixa: a taxa é a da zona ativa cujo intervalo
/// [MinKm, MaxKm] contém a distância; sem zona ativa p/ a distância, o
/// endereço está fora da área (mesmo bloqueio "out_of_delivery_area" da S3).
/// Zonas inativas não entram no cálculo nem na listagem pública.
/// </summary>
public sealed class DeliveryZoneService(AppDbContext db)
{
    /// <summary>Zonas da loja ordenadas por MinKm. Públicas: só as ativas.</summary>
    public async Task<List<DeliveryZone>> ListAsync(string storeId, bool includeInactive, CancellationToken ct)
    {
        var query = db.DeliveryZones.AsNoTracking().Where(z => z.StoreId == storeId);
        if (!includeInactive) query = query.Where(z => z.Active);
        return await query.OrderBy(z => z.MinKm).ThenBy(z => z.MaxKm).ToListAsync(ct);
    }

    /// <summary>Taxa da zona ativa que contém a distância, ou null (fora da área).</summary>
    public async Task<decimal?> GetFeeAsync(string storeId, double distanceKm, CancellationToken ct)
    {
        var zone = await db.DeliveryZones.AsNoTracking()
            .Where(z => z.StoreId == storeId && z.Active && z.MinKm <= distanceKm && distanceKm <= z.MaxKm)
            .OrderBy(z => z.MinKm)
            .FirstOrDefaultAsync(ct);
        return zone?.Fee;
    }

    /// <summary>Maior MaxKm entre as zonas ativas da loja (p/ a mensagem de fora da área).</summary>
    public async Task<double?> GetMaxKmAsync(string storeId, CancellationToken ct) =>
        await db.DeliveryZones.AsNoTracking()
            .Where(z => z.StoreId == storeId && z.Active)
            .MaxAsync(z => (double?)z.MaxKm, ct);

    public async Task<(DeliveryZone? Zone, ZoneError? Error)> CreateAsync(
        string storeId, double minKm, double maxKm, decimal fee, bool active, CancellationToken ct)
    {
        var storeError = await StoreExistsAsync(storeId, ct);
        if (storeError is not null) return (null, storeError);
        var shapeError = ValidateShape(minKm, maxKm, fee);
        if (shapeError is not null) return (null, shapeError);
        if (active && await OverlapsAsync(storeId, null, minKm, maxKm, ct))
            return (null, new ZoneError("zone_overlap", 400,
                "A zona se sobrepõe a outra zona ativa desta loja. Ajuste o intervalo (zonas só podem se tocar no limite)."));
        var zone = new DeliveryZone { StoreId = storeId, MinKm = minKm, MaxKm = maxKm, Fee = fee, Active = active };
        db.DeliveryZones.Add(zone);
        await db.SaveChangesAsync(ct);
        return (zone, null);
    }

    public async Task<(DeliveryZone? Zone, ZoneError? Error)> UpdateAsync(
        string storeId, Guid zoneId, double? minKm, double? maxKm, decimal? fee, bool? active, CancellationToken ct)
    {
        var zone = await db.DeliveryZones.FirstOrDefaultAsync(z => z.Id == zoneId && z.StoreId == storeId, ct);
        if (zone is null) return (null, new ZoneError("delivery_zone_not_found", 404, $"Zona {zoneId} não encontrada nesta loja."));
        var newMin = minKm ?? zone.MinKm;
        var newMax = maxKm ?? zone.MaxKm;
        var newFee = fee ?? zone.Fee;
        var newActive = active ?? zone.Active;
        var shapeError = ValidateShape(newMin, newMax, newFee);
        if (shapeError is not null) return (null, shapeError);
        if (newActive && await OverlapsAsync(storeId, zone.Id, newMin, newMax, ct))
            return (null, new ZoneError("zone_overlap", 400,
                "A zona se sobrepõe a outra zona ativa desta loja. Ajuste o intervalo (zonas só podem se tocar no limite)."));
        zone.MinKm = newMin;
        zone.MaxKm = newMax;
        zone.Fee = newFee;
        zone.Active = newActive;
        zone.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return (zone, null);
    }

    public async Task<bool> DeleteAsync(string storeId, Guid zoneId, CancellationToken ct)
    {
        var zone = await db.DeliveryZones.FirstOrDefaultAsync(z => z.Id == zoneId && z.StoreId == storeId, ct);
        if (zone is null) return false;
        db.DeliveryZones.Remove(zone);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private async Task<ZoneError?> StoreExistsAsync(string storeId, CancellationToken ct) =>
        await db.Stores.AsNoTracking().AnyAsync(s => s.Id.ToLower() == storeId.ToLowerInvariant(), ct)
            ? null
            : new ZoneError("store_not_found", 404, $"Loja {storeId} não encontrada.");

    private static ZoneError? ValidateShape(double minKm, double maxKm, decimal fee)
    {
        if (minKm < 0) return new ZoneError("invalid_zone", 400, "minKm não pode ser negativo.");
        if (maxKm <= minKm) return new ZoneError("invalid_zone", 400, "maxKm deve ser maior que minKm.");
        if (fee < 0) return new ZoneError("invalid_zone", 400, "fee não pode ser negativa.");
        return null;
    }

    /// <summary>
    /// Sobreposição entre intervalos [min,max]: toques no limite NÃO contam
    /// (0–3 e 3–6 coexistem — é o seed). Só conta quando os intervalos se
    /// cruzam de fato (min &lt; outro.Max E outro.Min &lt; max).
    /// </summary>
    private async Task<bool> OverlapsAsync(string storeId, Guid? exceptId, double minKm, double maxKm, CancellationToken ct) =>
        await db.DeliveryZones.AsNoTracking()
            .AnyAsync(z => z.StoreId == storeId && z.Active && z.Id != exceptId
                && minKm < z.MaxKm && z.MinKm < maxKm, ct);
}

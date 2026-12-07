using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Admin;

/// <summary>
/// Relatórios da rede (S6, US-1005): vendas agregadas e resumo.
/// Escopo: network_admin vê qualquer loja (ou a rede toda); store_admin é
/// forçado à própria loja (o endpoint ignora o storeId da query).
/// Pedidos cancelados/refunded são EXCLUÍDOS de contagens e receita em
/// todas as agregações. Os demais status entram (inclusive awaiting_payment:
/// a regra do contrato exclui só cancelado/refunded).
/// Período: from/to opcionais (datas ISO); padrão = últimos 30 dias até agora.
/// As agregações rodam em memória após carregar os pedidos do período (o
/// volume de pedidos do período é pequeno e o código fica igual no InMemory
/// e no Postgres).
/// </summary>
public sealed class ReportsService(AppDbContext db)
{
    public sealed record DayRow(string Date, int Orders, decimal Revenue);
    public sealed record FlavorRow(string Flavor, int Orders, decimal Revenue);
    public sealed record HourRow(int Hour, int Orders);
    public sealed record StoreRow(string StoreId, int Orders, decimal Revenue);
    public sealed record SalesReport(
        List<DayRow> ByDay, List<FlavorRow> ByFlavor, List<HourRow> ByHour, List<StoreRow> ByStore);
    public sealed record ReportPeriod(DateTimeOffset From, DateTimeOffset To);
    public sealed record SummaryReport(
        int Orders, decimal Revenue, decimal? AverageTicket,
        double? AvgPrepMinutes, double? AvgDeliveryMinutes, ReportPeriod Period);
    public sealed record ReportRange(DateTimeOffset From, DateTimeOffset To);

    /// <summary>
    /// Resolve o período: from/to opcionais (ISO, ex.: "2026-12-01");
    /// padrão = últimos 30 dias até agora. Data sem hora = meia-noite UTC.
    /// Retorna (range, erro): erro 400 invalid_date_range quando a data é
    /// inválida ou from &gt; to.
    /// </summary>
    public static (ReportRange? Range, string? Error) ResolveRange(string? from, string? to)
    {
        var now = DateTimeOffset.UtcNow;
        var toValue = now;
        if (to is not null && !DateTimeOffset.TryParse(
                to, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out toValue))
            return (null, "to inválido: use data ISO (ex.: 2026-12-01).");
        var fromValue = toValue.AddDays(-30);
        if (from is not null && !DateTimeOffset.TryParse(
                from, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out fromValue))
            return (null, "from inválido: use data ISO (ex.: 2026-11-01).");
        if (fromValue > toValue) return (null, "from deve ser anterior a to.");
        return (new ReportRange(fromValue, toValue), null);
    }

    /// <summary>
    /// Vendas do período. storeId null = rede toda.
    /// - byDay: por dia (UTC, "yyyy-MM-dd") — pedidos e receita;
    /// - byFlavor: por sabor (ver ParseFlavors) — pedidos (distintos) e receita;
    /// - byHour: por hora do dia (UTC, 0–23) — pedidos;
    /// - byStore: por loja — pedidos e receita.
    /// </summary>
    public async Task<SalesReport> SalesAsync(string? storeId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var orders = await LoadOrdersAsync(storeId, from, to, ct);

        var byDay = orders
            .GroupBy(o => o.CreatedAt.UtcDateTime.Date)
            .OrderBy(g => g.Key)
            .Select(g => new DayRow(
                g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                g.Count(), g.Sum(o => o.Total)))
            .ToList();

        // Sabor: meio a meio conta p/ os 2 sabores (receita dividida ao meio);
        // produto avulso agrupa pelo próprio nome (ver ParseFlavors).
        var flavorOrders = new Dictionary<string, HashSet<Guid>>(StringComparer.Ordinal);
        var flavorRevenue = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var order in orders)
        {
            foreach (var item in order.Items)
            {
                var (_, flavors) = ParseFlavors(item.Description);
                var itemTotal = item.UnitPrice * item.Quantity;
                var share = flavors.Count == 0 ? itemTotal : itemTotal / flavors.Count;
                foreach (var flavor in flavors)
                {
                    if (!flavorOrders.TryGetValue(flavor, out var ids))
                        flavorOrders[flavor] = ids = [];
                    ids.Add(order.Id);
                    flavorRevenue[flavor] = flavorRevenue.TryGetValue(flavor, out var acc)
                        ? acc + share
                        : share;
                }
            }
        }
        var byFlavor = flavorOrders
            .OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new FlavorRow(kv.Key, kv.Value.Count, flavorRevenue[kv.Key]))
            .ToList();

        var byHour = orders
            .GroupBy(o => o.CreatedAt.UtcDateTime.Hour)
            .OrderBy(g => g.Key)
            .Select(g => new HourRow(g.Key, g.Count()))
            .ToList();

        var byStore = orders
            .GroupBy(o => o.StoreId)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new StoreRow(g.Key, g.Count(), g.Sum(o => o.Total)))
            .ToList();

        return new SalesReport(byDay, byFlavor, byHour, byStore);
    }

    /// <summary>
    /// Resumo do período. storeId null = rede toda.
    /// - averageTicket: receita / pedidos (null sem pedidos);
    /// - avgPrepMinutes: CreatedAt → primeiro evento 'ready', só pedidos
    ///   concluídos (delivered/picked_up) com evento ready (null sem dados);
    /// - avgDeliveryMinutes: primeiro 'ready' → 'delivered', só pedidos de
    ///   entrega com status delivered (null sem dados).
    /// Médias null quando não há dados (nunca 0).
    /// </summary>
    public async Task<SummaryReport> SummaryAsync(string? storeId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        var orders = await LoadOrdersAsync(storeId, from, to, ct);
        var count = orders.Count;
        var revenue = orders.Sum(o => o.Total);
        decimal? averageTicket = count == 0
            ? null
            : decimal.Round(revenue / count, 2, MidpointRounding.AwayFromZero);

        double? avgPrep = null;
        var completedIds = orders
            .Where(o => o.Status is OrderStatuses.Delivered or OrderStatuses.PickedUp)
            .Select(o => o.Id)
            .ToList();
        if (completedIds.Count > 0)
        {
            var readyEvents = await db.OrderEvents.AsNoTracking()
                .Where(e => completedIds.Contains(e.OrderId) && e.Status == OrderStatuses.Ready)
                .ToListAsync(ct);
            var firstReady = readyEvents
                .GroupBy(e => e.OrderId)
                .ToDictionary(g => g.Key, g => g.Min(e => e.At));
            var byId = orders.ToDictionary(o => o.Id);
            var preps = firstReady
                .Where(kv => byId.ContainsKey(kv.Key))
                .Select(kv => (kv.Value - byId[kv.Key].CreatedAt).TotalMinutes)
                .Where(m => m >= 0)
                .ToList();
            if (preps.Count > 0) avgPrep = Math.Round(preps.Average(), 2);
        }

        double? avgDelivery = null;
        var deliveryIds = orders
            .Where(o => o.Fulfillment == "delivery" && o.Status == OrderStatuses.Delivered)
            .Select(o => o.Id)
            .ToList();
        if (deliveryIds.Count > 0)
        {
            var events = await db.OrderEvents.AsNoTracking()
                .Where(e => deliveryIds.Contains(e.OrderId)
                    && (e.Status == OrderStatuses.Ready || e.Status == OrderStatuses.Delivered))
                .ToListAsync(ct);
            var deliveries = new List<double>();
            foreach (var id in deliveryIds)
            {
                var ready = events.Where(e => e.OrderId == id && e.Status == OrderStatuses.Ready)
                    .MinBy(e => e.At);
                var delivered = events.Where(e => e.OrderId == id && e.Status == OrderStatuses.Delivered)
                    .MinBy(e => e.At);
                if (ready is not null && delivered is not null && delivered.At >= ready.At)
                    deliveries.Add((delivered.At - ready.At).TotalMinutes);
            }
            if (deliveries.Count > 0) avgDelivery = Math.Round(deliveries.Average(), 2);
        }

        return new SummaryReport(
            count, revenue, averageTicket, avgPrep, avgDelivery,
            new ReportPeriod(from, to));
    }

    /// <summary>
    /// Pedidos do período p/ os relatórios: dentro de [from, to], excluindo
    /// cancelados/refunded. storeId null = todas as lojas.
    /// </summary>
    private async Task<List<Order>> LoadOrdersAsync(string? storeId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
        await db.Orders.AsNoTracking()
            .Include(o => o.Items)
            .Where(o => o.CreatedAt >= from && o.CreatedAt <= to
                && o.Status != OrderStatuses.Cancelled && o.Status != OrderStatuses.Refunded
                && (storeId == null || o.StoreId == storeId))
            .OrderBy(o => o.CreatedAt)
            .ToListAsync(ct);

    /// <summary>
    /// Agrupamento por sabor a partir da descrição do item (snapshot de
    /// CheckoutService.Describe): "Pizza G Margherita, borda Requeijão",
    /// "Pizza M meio a meio Margherita + Calabresa" ou o nome do produto
    /// avulso ("Refrigerante lata"). Meio a meio devolve os 2 sabores (a
    /// receita é dividida ao meio entre eles no SalesAsync); produto avulso
    /// devolve o próprio nome como chave (não é sabor de pizza, mas entra
    /// no agrupamento p/ a receita por item não se perder).
    /// </summary>
    internal static (bool IsPizza, List<string> Flavors) ParseFlavors(string description)
    {
        if (!description.StartsWith("Pizza ", StringComparison.Ordinal))
            return (false, [description]);
        var rest = description["Pizza ".Length..];
        var firstSpace = rest.IndexOf(' ');
        if (firstSpace < 0) return (true, [rest]);
        rest = rest[(firstSpace + 1)..];
        var cut = rest.IndexOf(", borda ", StringComparison.Ordinal);
        if (cut >= 0) rest = rest[..cut];
        var plus = rest.IndexOf(" (+", StringComparison.Ordinal);
        if (plus >= 0) rest = rest[..plus];
        rest = rest.Trim();
        const string half = "meio a meio ";
        if (rest.StartsWith(half, StringComparison.Ordinal))
        {
            var parts = rest[half.Length..]
                .Split(" + ", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            return (true, parts.ToList());
        }
        return (true, [rest]);
    }
}

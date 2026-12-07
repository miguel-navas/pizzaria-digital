using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Api.Hubs;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Notifications;
using Pizzaria.Bff.Push;

namespace Pizzaria.Bff.Tracking;

/// <summary>
/// Registra e divulga mudanças de status do pedido (S5, US-701/US-703/US-704).
///
/// Fluxo (dois passos, chamados pelo serviço que muda o status):
/// 1. TrackAsync — ANTES do SaveChanges: grava o OrderEvent (mesma
///    transação da mudança) e, quando há gatilho de notificação, registra
///    o push (US-703) e os logs de e-mail/WhatsApp (US-704) no mesmo
///    DbContext — tudo persiste no SaveChanges do chamador;
/// 2. BroadcastAsync — DEPOIS do SaveChanges: envia "OrderStatusChanged"
///    { orderId, status, at } ao grupo SignalR "order:{id}".
///
/// Gatilhos de notificação (US-704): "order_confirmed", "out_for_delivery"
/// e "pickup_ready". Outras mudanças (preparing, ready, cancel, delivered…)
/// geram evento de timeline + SignalR, sem push/notificação.
/// </summary>
public sealed class OrderStatusTracker(
    AppDbContext db, IHubContext<OrdersHub> hub, IPushSender push, INotificationSender notifications,
    ILogger<OrderStatusTracker> logger)
{
    private readonly List<(Guid OrderId, string Status, DateTimeOffset At)> _pendingBroadcasts = [];

    /// <summary>
    /// Registra a mudança de status (evento de timeline + push/notificação
    /// quando há gatilho). Chamar ANTES do SaveChanges do chamador.
    /// </summary>
    public async Task TrackAsync(Order order, string? notificationKind, CancellationToken ct)
    {
        var at = DateTimeOffset.UtcNow;
        db.OrderEvents.Add(new OrderEvent { OrderId = order.Id, Status = order.Status, At = at });
        _pendingBroadcasts.Add((order.Id, order.Status, at));
        if (notificationKind is null) return;
        var user = await db.AppUsers.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == order.UserId, ct);
        if (user is null)
        {
            logger.LogWarning(
                "Notificação {Kind} sem usuário: pedido {OrderNumber} (usuário {UserId} não encontrado)",
                notificationKind, order.Number, order.UserId);
            return;
        }
        await push.SendAsync(user, order, notificationKind, ct);
        await notifications.SendAsync(user, order, notificationKind, ct);
    }

    /// <summary>Divulga via SignalR as mudanças registradas. Chamar DEPOIS do SaveChanges.</summary>
    public async Task BroadcastAsync(CancellationToken ct)
    {
        foreach (var (orderId, status, at) in _pendingBroadcasts)
        {
            try
            {
                await hub.Clients.Group($"order:{orderId}")
                    .SendAsync("OrderStatusChanged", new { orderId, status, at }, ct);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Falha ao divulgar OrderStatusChanged p/ pedido {OrderId}", orderId);
            }
        }
        _pendingBroadcasts.Clear();
    }
}

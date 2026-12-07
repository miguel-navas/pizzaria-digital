using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Api.Endpoints;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Api.Hubs;

/// <summary>
/// Hub SignalR de acompanhamento do pedido (S5, US-701).
/// - Grupo "order:{id}": o servidor envia "OrderStatusChanged"
///   { orderId, status, at } a cada mudança de status do pedido;
/// - o cliente entra no grupo passando ?orderId={id} na conexão ou
///   chamando JoinOrder(orderId) — nos dois casos só o dono do pedido ou
///   um admin da loja entra (os demais não entram no grupo);
/// - JWT via query ?access_token= (o JwtBearer lê o token da query quando
///   o path é /hubs/orders — ver Program.cs).
/// </summary>
[Authorize]
public sealed class OrdersHub(AppDbContext db) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var orderIdRaw = Context.GetHttpContext()?.Request.Query["orderId"].ToString();
        if (Guid.TryParse(orderIdRaw, out var orderId) && await CanAccessOrderAsync(orderId))
            await Groups.AddToGroupAsync(Context.ConnectionId, $"order:{orderId}");
        await base.OnConnectedAsync();
    }

    /// <summary>Entra no grupo do pedido (dono ou admin da loja). False = sem acesso.</summary>
    public async Task<bool> JoinOrder(string orderIdRaw)
    {
        if (!Guid.TryParse(orderIdRaw, out var orderId)) return false;
        if (!await CanAccessOrderAsync(orderId)) return false;
        await Groups.AddToGroupAsync(Context.ConnectionId, $"order:{orderId}");
        return true;
    }

    private async Task<bool> CanAccessOrderAsync(Guid orderId)
    {
        var order = await db.Orders.AsNoTracking().FirstOrDefaultAsync(o => o.Id == orderId);
        if (order is null) return false;
        var user = Context.User ?? new ClaimsPrincipal();
        var userId = AdminAuth.CurrentUserId(user);
        if (userId is not null && order.UserId == userId.Value) return true;
        var actor = await AdminAuth.ResolveActorAsync(user, db, CancellationToken.None);
        return actor is not null && actor.IsAdmin && actor.CanManageStore(order.StoreId);
    }
}

using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Account;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Notifications;

namespace Pizzaria.Bff.Push;

/// <summary>
/// Subscription Web Push de um usuário (S5, US-703). Única por
/// (UserId, Endpoint): reinscrever o mesmo endpoint atualiza as chaves.
/// </summary>
public sealed class PushSubscription
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public required string Endpoint { get; set; }
    public required string P256dh { get; set; }
    public required string Auth { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Registro de um push "enviado" em dev (S5, US-703). Em Development NÃO há
/// envio real: o DevPushSender grava esta linha (uma por subscription do
/// usuário) e loga. A entrega real depende de VAPID real + push service.
/// </summary>
public sealed class PushDelivery
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public required Guid OrderId { get; set; }
    /// <summary>Status do pedido no momento do envio.</summary>
    public required string Status { get; set; }
    public required string Title { get; set; }
    public required string Body { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// Chaves VAPID (S5, US-703). SEM credencial real neste repositório: se
/// Push:VapidPublicKey estiver configurada, ela é usada; senão, chaves de
/// DESENVOLVIMENTO são geradas em memória na inicialização (só a chave
/// pública é exposta, em GET /api/push/vapid-public-key). A chave privada
/// nem é guardada — não há envio real em dev.
/// </summary>
public sealed class VapidKeys
{
    public string PublicKey { get; }

    public VapidKeys(string? configuredPublicKey)
    {
        if (!string.IsNullOrWhiteSpace(configuredPublicKey))
        {
            PublicKey = configuredPublicKey.Trim();
            return;
        }
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var parameters = ecdsa.ExportParameters(false);
        var raw = new byte[65];
        raw[0] = 0x04;
        Buffer.BlockCopy(parameters.Q.X!, 0, raw, 1, 32);
        Buffer.BlockCopy(parameters.Q.Y!, 0, raw, 33, 32);
        PublicKey = Base64UrlEncode(raw);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

/// <summary>
/// Envio de push (S5, US-703). Chamado nos mesmos pontos das notificações
/// transacionais (US-704): pedido confirmado, saiu para entrega e pronto
/// para retirada — por isso, em dev, o push é registrado no mesmo instante
/// da mudança de status (a meta "até 10s após sair para entrega" é atendida
/// em dev por construção; a entrega real depende de VAPID real + push service).
/// </summary>
public interface IPushSender
{
    /// <summary>
    /// "Envia" o push do evento (kind) do pedido. NÃO salva — o chamador
    /// persiste junto com a mudança de status (mesma transação).
    /// </summary>
    Task SendAsync(AppUser user, Order order, string kind, CancellationToken ct);
}

/// <summary>
/// Push de desenvolvimento (S5, US-703): NÃO envia nada real — registra um
/// PushDelivery por subscription do usuário e loga. Sem subscription, nada
/// é registrado (não há para quem enviar).
/// </summary>
public sealed class DevPushSender(AppDbContext db, ILogger<DevPushSender> logger) : IPushSender
{
    public async Task SendAsync(AppUser user, Order order, string kind, CancellationToken ct)
    {
        var (title, body) = OrderNotificationTexts.For(kind, order);
        var subscriptions = await db.PushSubscriptions.AsNoTracking()
            .Where(s => s.UserId == user.Id)
            .ToListAsync(ct);
        if (subscriptions.Count == 0)
        {
            logger.LogInformation(
                "Push (DEV): usuário {UserId} sem subscription — pedido {OrderNumber} ({Kind}) sem registro",
                user.Id, order.Number, kind);
            return;
        }
        foreach (var sub in subscriptions)
        {
            db.PushDeliveries.Add(new PushDelivery
            {
                UserId = user.Id,
                OrderId = order.Id,
                Status = order.Status,
                Title = title,
                Body = body,
            });
        }
        logger.LogInformation(
            "Push (DEV, sem envio real): {Count} subscription(s) — pedido {OrderNumber} ({Kind}): {Title}",
            subscriptions.Count, order.Number, kind, title);
    }
}

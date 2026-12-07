using Pizzaria.Bff.Account;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Notifications;

/// <summary>
/// Log de uma notificação transacional (S5, US-704). Em Development NÃO há
/// envio real: o DevNotificationSender grava esta linha e loga.
/// Recipient é o e-mail (canal email) ou o telefone (canal whatsapp);
/// sem telefone, o whatsapp é registrado como "skipped_no_phone" (sem falhar).
/// </summary>
public sealed class NotificationLog
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public required Guid OrderId { get; set; }
    /// <summary>"email" | "whatsapp".</summary>
    public required string Channel { get; set; }
    /// <summary>"order_confirmed" | "out_for_delivery" | "pickup_ready".</summary>
    public required string Kind { get; set; }
    /// <summary>E-mail, telefone ou "skipped_no_phone" (whatsapp sem telefone).</summary>
    public required string Recipient { get; set; }
    public required string Content { get; set; }
    public DateTimeOffset SentAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>Textos das notificações transacionais (US-703/US-704, compartilhados entre push e e-mail/WhatsApp).</summary>
public static class OrderNotificationTexts
{
    /// <summary>
    /// Gatilhos (US-704): pedido confirmado, saiu para entrega e pronto
    /// para retirada (este último inclui o código de 4 dígitos no corpo).
    /// </summary>
    public static (string Title, string Body) For(string kind, Order order) => kind switch
    {
        "order_confirmed" => ("Pedido confirmado",
            $"Seu pedido {order.Number} foi confirmado e já está na fila da cozinha."),
        "out_for_delivery" => ("Pedido a caminho",
            $"Seu pedido {order.Number} saiu para entrega! Acompanhe pelo app."),
        "pickup_ready" => ("Pedido pronto para retirada",
            $"Seu pedido {order.Number} está pronto para retirar! Código: {order.PickupCode ?? "—"}."),
        _ => ("Atualização do pedido",
            $"Seu pedido {order.Number} mudou para {order.Status}."),
    };
}

/// <summary>
/// Envio de notificações transacionais (S5, US-704). Chamado nos 3 gatilhos:
/// pedido confirmado (webhook OrderPaid + criação com pagamento na
/// entrega/retirada), saiu para entrega e pronto para retirada.
/// </summary>
public interface INotificationSender
{
    /// <summary>
    /// "Envia" a notificação do evento (kind) do pedido nos dois canais.
    /// NÃO salva — o chamador persiste junto com a mudança de status
    /// (mesma transação).
    /// </summary>
    Task SendAsync(AppUser user, Order order, string kind, CancellationToken ct);
}

/// <summary>
/// Notificações de desenvolvimento (S5, US-704): NÃO envia nada real —
/// registra um NotificationLog por canal e loga. E-mail vai para o e-mail
/// do usuário; WhatsApp vai para o telefone do usuário, ou é registrado
/// como "skipped_no_phone" quando não há telefone (sem falhar).
/// </summary>
public sealed class DevNotificationSender(AppDbContext db, ILogger<DevNotificationSender> logger) : INotificationSender
{
    public Task SendAsync(AppUser user, Order order, string kind, CancellationToken ct)
    {
        var (title, body) = OrderNotificationTexts.For(kind, order);
        var content = $"{title} — {body}";
        db.NotificationLogs.Add(new NotificationLog
        {
            UserId = user.Id,
            OrderId = order.Id,
            Channel = "email",
            Kind = kind,
            Recipient = user.Email,
            Content = content,
        });
        var phone = string.IsNullOrWhiteSpace(user.Phone) ? null : user.Phone;
        db.NotificationLogs.Add(new NotificationLog
        {
            UserId = user.Id,
            OrderId = order.Id,
            Channel = "whatsapp",
            Kind = kind,
            Recipient = phone ?? "skipped_no_phone",
            Content = content,
        });
        logger.LogInformation(
            "Notificação (DEV, sem envio real): pedido {OrderNumber} ({Kind}) — email {Email}, whatsapp {WhatsApp}",
            order.Number, kind, user.Email, phone ?? "skipped_no_phone");
        return Task.CompletedTask;
    }
}

using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Outbox;

/// <summary>Publicador de eventos. S0: implementação em memória (log + lista observável em testes).
/// O transporte real (broker/fila) é decisão de S1+; o OutboxPublisher depende só desta interface.</summary>
public interface IEventPublisher
{
    Task PublishAsync(string type, string payload, CancellationToken ct);
    IReadOnlyList<(string Type, string Payload, DateTimeOffset At)> Published { get; }
}

public sealed class InMemoryEventPublisher(ILogger<InMemoryEventPublisher> logger) : IEventPublisher
{
    private readonly ConcurrentQueue<(string, string, DateTimeOffset)> _published = new();
    public IReadOnlyList<(string Type, string Payload, DateTimeOffset At)> Published => _published.ToArray();

    public Task PublishAsync(string type, string payload, CancellationToken ct)
    {
        _published.Enqueue((type, payload, DateTimeOffset.UtcNow));
        logger.LogInformation("Evento publicado {EventType} {Payload}", type, payload);
        return Task.CompletedTask;
    }
}

/// <summary>
/// BackgroundService de publicação do outbox (US-004 / PIZ-17): polling a cada 2 s
/// (config Outbox:PollingSeconds), lote de até Outbox:BatchSize, marca PublishedAt
/// após publicar; em falha incrementa Attempts com backoff implícito (próximo ciclo)
/// e desiste após Outbox:MaxAttempts tentativas (fica pendente p/ investigação, sem apagar).
/// </summary>
public sealed class OutboxPublisher(IServiceScopeFactory scopes, IEventPublisher publisher, IConfiguration config, ILogger<OutboxPublisher> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var polling = TimeSpan.FromSeconds(config.GetValue("Outbox:PollingSeconds", 2));
        var batchSize = config.GetValue("Outbox:BatchSize", 20);
        var maxAttempts = config.GetValue("Outbox:MaxAttempts", 5);
        logger.LogInformation("OutboxPublisher iniciado (polling {Polling}s, lote {Batch}, max tentativas {Max})",
            polling.TotalSeconds, batchSize, maxAttempts);
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await PublishBatchAsync(batchSize, maxAttempts, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { logger.LogError(ex, "Falha no ciclo do OutboxPublisher"); }
            await Task.Delay(polling, stoppingToken);
        }
    }

    private async Task PublishBatchAsync(int batchSize, int maxAttempts, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var pending = await db.OutboxMessages
            .Where(m => m.PublishedAt == null && m.Attempts < maxAttempts)
            .OrderBy(m => m.CreatedAt).Take(batchSize).ToListAsync(ct);
        foreach (var msg in pending)
        {
            try
            {
                await publisher.PublishAsync(msg.Type, msg.Payload, ct);
                msg.PublishedAt = DateTimeOffset.UtcNow;
                logger.LogInformation("Outbox {OutboxId} {EventType} publicado", msg.Id, msg.Type);
            }
            catch (Exception ex)
            {
                msg.Attempts++;
                logger.LogError(ex, "Falha ao publicar outbox {OutboxId} {EventType} (tentativa {Attempts}/{Max})",
                    msg.Id, msg.Type, msg.Attempts, maxAttempts);
            }
            await db.SaveChangesAsync(ct);
        }
    }
}

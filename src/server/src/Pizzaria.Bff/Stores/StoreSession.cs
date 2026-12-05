using System.Collections.Concurrent;

namespace Pizzaria.Bff.Stores;

/// <summary>Catálogo fixo de lojas demo S0 (2 lojas). Cadastro real de lojas vem em S1.</summary>
public sealed record Store(string Id, string Name, string Status); // Status: "Aberta" | "Fechada"

public static class StoreCatalog
{
    public static readonly IReadOnlyList<Store> Stores =
    [
        new("centro", "Centro", "Aberta"),
        new("jardins", "Jardins", "Fechada"),
    ];

    public static Store? Find(string id) =>
        Stores.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Loja atual da sessão do usuário autenticado (US-003 / PIZ-16).
/// S0: guardada em memória (ConcurrentDictionary por userId). Documentado como
/// provisório: a persistência vem em S1 junto com o cadastro de lojas/usuários
/// (a escolha precisa sobreviver a restart e a múltiplas instâncias).
/// </summary>
public interface IStoreSessionService
{
    bool TrySet(string userId, string storeId);
    string? Get(string userId);
}

public sealed class InMemoryStoreSessionService : IStoreSessionService
{
    private readonly ConcurrentDictionary<string, string> _sessions = new(StringComparer.Ordinal);
    public bool TrySet(string userId, string storeId)
    {
        if (StoreCatalog.Find(storeId) is null) return false;
        _sessions[userId] = StoreCatalog.Find(storeId)!.Id;
        return true;
    }
    public string? Get(string userId) => _sessions.TryGetValue(userId, out var id) ? id : null;
}

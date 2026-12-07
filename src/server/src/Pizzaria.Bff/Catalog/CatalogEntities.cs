namespace Pizzaria.Bff.Catalog;

/// <summary>
/// Loja da rede (US-201 / PIZ-24, D6 multi-lojas).
/// O status exibido ("Aberta"/"Fechada") é derivado de <see cref="IsOpen"/> na
/// projeção do DTO (<see cref="Api.Endpoints.CatalogEndpoints"/>). O status
/// EFETIVO (aberta agora?) vive em <see cref="StoreHours"/> (S6, US-1004):
/// IsOpen && !IsPaused && dentro da janela de hoje (HoursJson).
/// </summary>
public sealed class Store
{
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Address { get; set; }
    public required string Hours { get; set; }
    public bool IsOpen { get; set; }
    /// <summary>
    /// Pausa temporária (S6, US-1004): loja pausada não recebe pedidos
    /// (checkout bloqueia com "store_closed"), mesmo com IsOpen=true.
    /// </summary>
    public bool IsPaused { get; set; }
    /// <summary>
    /// Horário por dia da semana (S6, US-1004): JSON
    /// {"0":{"open":"18:00","close":"23:00"},...} com 0=domingo.
    /// Null = sem janelas por dia (vale só IsOpen/IsPaused; Hours é só texto
    /// de exibição). Ver <see cref="StoreHours"/>.
    /// </summary>
    public string? HoursJson { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public ICollection<MenuItem> MenuItems { get; set; } = [];
}

/// <summary>
/// Item do cardápio de uma loja (US-203 / PIZ-26, US-204 / PIZ-27).
/// A chave é composta (StoreId, Id): os mesmos 3 itens demo existem nas 2 lojas.
/// Available=false é o "86": o item some do cardápio sem republicar.
/// </summary>
public sealed class MenuItem
{
    public required string StoreId { get; set; }
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public decimal Price { get; set; }
    /// <summary>Categoria: "salgada" | "doce" | "vegetariana" (sempre minúscula no seed).</summary>
    public required string Category { get; set; }
    public bool Available { get; set; } = true;
    /// <summary>
    /// Ingredientes. Mapeado pelo Npgsql como text[] no Postgres; no InMemory
    /// (dev/testes) fica em memória. Não usar HasData com coleção de navegação:
    /// isto é uma coleção primitiva (List&lt;string&gt;), suportada pelo seed.
    /// </summary>
    public List<string> Ingredients { get; set; } = [];
    public Store? Store { get; set; }
}

/// <summary>
/// Seed demo S1 (US-201–US-204). NÃO inventar sabores/preços: os 3 itens são
/// exatamente os de apps/web/src/data/menu.ts (S0), replicados nas 2 lojas.
/// Endereço da loja "jardins" ("Rua dos Jardins, 200 — Jardins") é seed demo —
/// não é um endereço real verificado, só um placeholder para a S1.
/// </summary>
public static class CatalogSeed
{
    public static readonly Store[] Stores =
    [
        new()
        {
            Id = "centro", Name = "Centro", Address = "Rua das Pizzas, 100 — Centro",
            Hours = "Ter–Dom, 18h às 23h", IsOpen = true, Latitude = -23.5505, Longitude = -46.6333,
        },
        new()
        {
            Id = "jardins", Name = "Jardins", Address = "Rua dos Jardins, 200 — Jardins",
            Hours = "Ter–Dom, 18h às 23h", IsOpen = false, Latitude = -23.5750, Longitude = -46.6667,
        },
    ];

    // Os 3 itens demo de apps/web/src/data/menu.ts (descrições e preços idênticos).
    private static readonly (string Id, string Name, string Description, decimal Price, string Category, string[] Ingredients)[] DemoItems =
    [
        ("margherita", "Margherita", "Molho de tomate, mussarela, manjericão fresco e azeite.",
            49.90m, "vegetariana", ["molho de tomate", "mussarela", "manjericão", "azeite"]),
        ("calabresa", "Calabresa", "Calabresa, cebola, mussarela e orégano.",
            54.90m, "salgada", ["calabresa", "cebola", "mussarela", "orégano"]),
        ("chocolate-morango", "Chocolate com Morango", "Chocolate ao leite, morangos frescos e granulado.",
            59.90m, "doce", ["chocolate ao leite", "morango", "granulado"]),
    ];

    /// <summary>Os mesmos 3 itens demo em cada loja (6 linhas: 3 por loja).</summary>
    public static readonly MenuItem[] MenuItems = Stores
        .SelectMany(s => DemoItems.Select(d => new MenuItem
        {
            StoreId = s.Id,
            Id = d.Id,
            Name = d.Name,
            Description = d.Description,
            Price = d.Price,
            Category = d.Category,
            Available = true,
            Ingredients = [.. d.Ingredients],
        }))
        .ToArray();
}

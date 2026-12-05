using Pizzaria.Bff.Catalog;

namespace Pizzaria.Bff.Carts;

/// <summary>
/// Produto avulso do carrinho (S2, US-301–US-304 / PIZ — montador e carrinho):
/// bebida, entrada ou sobremesa vendidos por unidade, com preço unitário próprio
/// (não são sabores de pizza — não entram no montador nem no cálculo meio a meio).
/// A chave é composta (StoreId, Id), como MenuItem: os mesmos produtos demo
/// existem nas 2 lojas. Available=false é o "86" do produto.
/// </summary>
public sealed class Product
{
    public required string StoreId { get; set; }
    public required string Id { get; set; }
    public required string Name { get; set; }
    public required string Description { get; set; }
    public decimal Price { get; set; }
    /// <summary>Tipo: "bebida" | "entrada" | "sobremesa".</summary>
    public required string Kind { get; set; }
    public bool Available { get; set; } = true;
    public Store? Store { get; set; }
}

/// <summary>
/// Carrinho ativo do cliente (S2). Um carrinho ativo por usuário+loja
/// (índice único em UserId+StoreId); o carrinho só é criado no primeiro add
/// (GET sem carrinho retorna a representação vazia, sem criar linha).
/// Quando o último item é removido, o carrinho é apagado junto — assim um
/// novo add em outra loja não esbarra em store_mismatch por um carrinho vazio.
/// </summary>
public sealed class Cart
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid UserId { get; set; }
    public required string StoreId { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public ICollection<CartItem> Items { get; set; } = [];
}

/// <summary>
/// Item do carrinho (S2). Kind "pizza" (montada no builder) ou "product"
/// (bebida/entrada/sobremesa do catálogo de produtos).
/// UnitPrice é SEMPRE um snapshot calculado pelo servidor (PizzaPricing p/
/// pizza, Product.Price p/ produto) — preço vindo do cliente é ignorado.
/// Campos de pizza guardam snapshot dos nomes (FlavorNames, CrustName) para
/// exibição mesmo que o sabor seja renomeado/pausado depois.
/// </summary>
public sealed class CartItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required Guid CartId { get; set; }
    /// <summary>"pizza" | "product".</summary>
    public required string Kind { get; set; }
    public int Quantity { get; set; } = 1;
    /// <summary>Preço unitário calculado pelo servidor (snapshot). Nunca vem do cliente.</summary>
    public decimal UnitPrice { get; set; }
    public string? Notes { get; set; }

    // --- Pizza (Kind == "pizza") ---
    /// <summary>Ids dos sabores (MenuItem.Id): 1 sabor ou 2 (meio a meio, D1).</summary>
    public List<string> FlavorIds { get; set; } = [];
    /// <summary>Snapshot dos nomes dos sabores na inclusão (p/ exibição).</summary>
    public List<string> FlavorNames { get; set; } = [];
    /// <summary>Tamanho: "P" | "M" | "G".</summary>
    public string? Size { get; set; }
    /// <summary>Massa: "tradicional" | "fina" | "integral" (sem diferença de preço).</summary>
    public string? Dough { get; set; }
    /// <summary>Borda recheada: "requeijao" | "catupiry" | "cheddar" | "chocolate" — null = sem borda.</summary>
    public string? Crust { get; set; }
    /// <summary>Snapshot do nome da borda na inclusão.</summary>
    public string? CrustName { get; set; }
    /// <summary>Ids dos adicionais (extras) da pizza.</summary>
    public List<string> ExtraIds { get; set; } = [];
    /// <summary>Ingredientes removidos (grátis, sem desconto).</summary>
    public List<string> RemovedIngredients { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    // --- Produto (Kind == "product") ---
    /// <summary>Id do Product (por loja — ver Cart.StoreId).</summary>
    public string? ProductId { get; set; }
    /// <summary>Snapshot do nome do produto na inclusão.</summary>
    public string? ProductName { get; set; }

    public Cart? Cart { get; set; }
}

/// <summary>
/// Seed demo S2 de produtos avulsos.
/// ATENÇÃO — VALORES PROVISÓRIOS/DEMO, DECISÃO DO COORDENADOR: nem o plano
/// técnico nem o PRD v1.2 trazem valores de preço — só regras. Estes preços
/// são placeholders a confirmar com a operação (Fase 0 do PRD). NÃO os
/// apresente como preços reais da pizzaria.
/// Os mesmos 9 produtos demo existem nas 2 lojas (18 linhas).
/// </summary>
public static class ProductSeed
{
    public static readonly (string Id, string Name, string Description, decimal Price, string Kind)[] DemoProducts =
    [
        ("refrigerante-lata", "Refrigerante lata", "Refrigerante em lata 350 ml.", 6.00m, "bebida"),
        ("refrigerante-600ml", "Refrigerante 600 ml", "Refrigerante em garrafa PET 600 ml.", 8.00m, "bebida"),
        ("refrigerante-1-5l", "Refrigerante 1,5 L", "Refrigerante em garrafa PET 1,5 L.", 12.00m, "bebida"),
        ("refrigerante-2l", "Refrigerante 2 L", "Refrigerante em garrafa PET 2 L.", 14.00m, "bebida"),
        ("suco-natural", "Suco natural", "Suco natural da estação, 300 ml.", 9.00m, "bebida"),
        ("agua", "Água", "Água mineral sem gás, 500 ml.", 4.00m, "bebida"),
        ("cerveja", "Cerveja", "Cerveja lata 350 ml.", 8.00m, "bebida"),
        ("bruschetta", "Bruschetta", "Entrada: pão italiano, tomate, manjericão e azeite.", 15.00m, "entrada"),
        ("petit-gateau", "Petit gâteau", "Sobremesa: bolinho de chocolate com centro cremoso.", 16.00m, "sobremesa"),
    ];

    /// <summary>Os mesmos 9 produtos demo em cada loja (18 linhas: 9 por loja).</summary>
    public static Product[] ProductsFor(string[] storeIds) => storeIds
        .SelectMany(storeId => DemoProducts.Select(d => new Product
        {
            StoreId = storeId,
            Id = d.Id,
            Name = d.Name,
            Description = d.Description,
            Price = d.Price,
            Kind = d.Kind,
            Available = true,
        }))
        .ToArray();
}

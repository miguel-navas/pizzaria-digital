using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Testes de integração do montador e carrinho (S2 — US-301–US-304).
/// Preços aqui são os valores PROVISÓRIOS/DEMO decididos pelo coordenador
/// (não estão no PRD v1.2 nem no plano técnico): base = MenuItem.Price (preço M),
/// P = base × 0,8, G = base × 1,25, arredondados p/ o múltiplo de R$ 0,50 mais
/// próximo; M é o base exato (nunca arredondado — o Price É o preço M);
/// Cada teste registra seu próprio usuário real (Guid) — a identidade demo S0
/// não é Guid e não tem carrinho (404 user_not_found, como /api/account/me).
/// Reutiliza BffFactory (banco InMemory isolado por classe). NÃO valida Postgres real.
/// </summary>
public sealed class CartTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public CartTests(BffFactory f) => _f = f;

    private static async Task<HttpClient> AuthedClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task<JsonElement> AddPizzaAsync(HttpClient c, string[] flavors, string size,
        string? crust = null, string[]? extras = null, string[]? removed = null, int quantity = 1,
        string storeId = "centro", string? dough = null)
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId,
            kind = "pizza",
            flavorIds = flavors,
            size,
            dough,
            crust,
            extraIds = extras,
            removedIngredients = removed,
            quantity,
        });
        res.EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> AddProductAsync(HttpClient c, string productId, int quantity = 1,
        string storeId = "centro")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId,
            kind = "product",
            productId,
            quantity,
        });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> GetCartAsync(HttpClient c)
    {
        var res = await c.GetAsync("/api/cart");
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    // --- Builder ---

    [Fact]
    public async Task Builder_publico_retorna_tamanhos_massas_bordas_adicionais_e_produtos()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/centro/builder");
        res.EnsureSuccessStatusCode();
        var builder = await res.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("centro", builder.GetProperty("storeId").GetString());
        var sizes = builder.GetProperty("sizes");
        Assert.Equal(3, sizes.GetArrayLength());
        Assert.Equal("P", sizes[0].GetProperty("id").GetString());
        Assert.Equal(4, sizes[0].GetProperty("slices").GetInt32());
        Assert.Equal("1–2 pessoas", sizes[0].GetProperty("serves").GetString());
        Assert.Equal(0.8m, sizes[0].GetProperty("factor").GetDecimal());
        Assert.Equal("M", sizes[1].GetProperty("id").GetString());
        Assert.Equal(6, sizes[1].GetProperty("slices").GetInt32());
        Assert.Equal(1.0m, sizes[1].GetProperty("factor").GetDecimal());
        Assert.Equal("G", sizes[2].GetProperty("id").GetString());
        Assert.Equal(8, sizes[2].GetProperty("slices").GetInt32());
        Assert.Equal("3–5 pessoas", sizes[2].GetProperty("serves").GetString());
        Assert.Equal(1.25m, sizes[2].GetProperty("factor").GetDecimal());

        Assert.Equal(["tradicional", "fina", "integral"],
            builder.GetProperty("doughs").EnumerateArray().Select(e => e.GetString()!).ToArray());

        var crusts = builder.GetProperty("crusts");
        Assert.Equal(4, crusts.GetArrayLength());
        Assert.Equal(["requeijao", "catupiry", "cheddar", "chocolate"],
            crusts.EnumerateArray().Select(e => e.GetProperty("id").GetString()!).ToArray());
        foreach (var crust in crusts.EnumerateArray())
        {
            var surcharge = crust.GetProperty("surchargeBySize");
            Assert.Equal(6.00m, surcharge.GetProperty("P").GetDecimal());
            Assert.Equal(8.00m, surcharge.GetProperty("M").GetDecimal());
            Assert.Equal(10.00m, surcharge.GetProperty("G").GetDecimal());
        }

        var extras = builder.GetProperty("extras");
        Assert.Equal(6, extras.GetArrayLength());
        var extraPrices = extras.EnumerateArray()
            .ToDictionary(e => e.GetProperty("id").GetString()!, e => e.GetProperty("price").GetDecimal());
        Assert.Equal(8.00m, extraPrices["mussarela-extra"]);
        Assert.Equal(8.00m, extraPrices["calabresa-extra"]);
        Assert.Equal(9.00m, extraPrices["bacon"]);
        Assert.Equal(3.00m, extraPrices["cebola"]);
        Assert.Equal(4.00m, extraPrices["milho"]);
        Assert.Equal(5.00m, extraPrices["azeitona"]);

        var products = builder.GetProperty("products");
        Assert.Equal(9, products.GetArrayLength());
        var productPrices = products.EnumerateArray()
            .ToDictionary(e => e.GetProperty("id").GetString()!, e => e.GetProperty("price").GetDecimal());
        Assert.Equal(6.00m, productPrices["refrigerante-lata"]);
        Assert.Equal(8.00m, productPrices["refrigerante-600ml"]);
        Assert.Equal(12.00m, productPrices["refrigerante-1-5l"]);
        Assert.Equal(14.00m, productPrices["refrigerante-2l"]);
        Assert.Equal(9.00m, productPrices["suco-natural"]);
        Assert.Equal(4.00m, productPrices["agua"]);
        Assert.Equal(8.00m, productPrices["cerveja"]);
        Assert.Equal(15.00m, productPrices["bruschetta"]);
        Assert.Equal(16.00m, productPrices["petit-gateau"]);
        Assert.Equal("bebida", products.EnumerateArray()
            .First(e => e.GetProperty("id").GetString() == "refrigerante-lata").GetProperty("kind").GetString());
        Assert.Equal("entrada", products.EnumerateArray()
            .First(e => e.GetProperty("id").GetString() == "bruschetta").GetProperty("kind").GetString());
        Assert.Equal("sobremesa", products.EnumerateArray()
            .First(e => e.GetProperty("id").GetString() == "petit-gateau").GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Builder_loja_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/inexistente/builder");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_not_found", body.GetProperty("error").GetString());
    }

    // --- GET /api/cart ---

    [Fact]
    public async Task Get_cart_sem_carrinho_retorna_representacao_vazia_sem_criar()
    {
        var c = await AuthedClientAsync(_f);
        var cart = await GetCartAsync(c);
        Assert.Equal(JsonValueKind.Null, cart.GetProperty("storeId").ValueKind);
        Assert.Equal(0, cart.GetProperty("items").GetArrayLength());
        Assert.Equal(0m, cart.GetProperty("subtotal").GetDecimal());
        Assert.Equal(0m, cart.GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Get_cart_sem_jwt_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/cart");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // --- Preço da pizza: tamanho, meio a meio, borda, adicionais ---

    [Theory]
    // Margherita 49,90: P 39,92→40,00 · M 49,90 · G 62,375→62,50
    [InlineData("margherita", "P", 40.00)]
    [InlineData("margherita", "M", 49.90)]
    [InlineData("margherita", "G", 62.50)]
    // Calabresa 54,90: P 43,92→44,00 · M 54,90 · G 68,625→68,50
    [InlineData("calabresa", "P", 44.00)]
    [InlineData("calabresa", "M", 54.90)]
    [InlineData("calabresa", "G", 68.50)]
    // Chocolate 59,90: P 47,92→48,00 · M 59,90 · G 74,875→75,00
    [InlineData("chocolate-morango", "P", 48.00)]
    [InlineData("chocolate-morango", "M", 59.90)]
    [InlineData("chocolate-morango", "G", 75.00)]
    public async Task Preco_pizza_inteira_por_tamanho_com_fator_e_arredondamento(
        string flavor, string size, decimal expected)
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(c, [flavor], size);
        Assert.Equal(expected, body.GetProperty("item").GetProperty("unitPrice").GetDecimal());
        Assert.Equal(expected, body.GetProperty("cart").GetProperty("total").GetDecimal());
    }

    [Theory]
    // Meio a meio = MAIOR valor entre os sabores naquele tamanho (D1), nunca média/soma.
    [InlineData("P", 44.00)] // max(40,00; 44,00)
    [InlineData("M", 54.90)] // max(49,90; 54,90)
    [InlineData("G", 68.50)] // max(62,50; 68,50)
    public async Task Meio_a_meio_e_o_maior_valor_entre_os_sabores(string size, decimal expected)
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(c, ["margherita", "calabresa"], size);
        var item = body.GetProperty("item");
        Assert.Equal(expected, item.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(["margherita", "calabresa"],
            item.GetProperty("flavorIds").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(["Margherita", "Calabresa"],
            item.GetProperty("flavorNames").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Theory]
    // Borda por tamanho: P +6 · M +8 · G +10 (Margherita 40,00/49,90/62,50).
    [InlineData("P", 46.00)]
    [InlineData("M", 57.90)]
    [InlineData("G", 72.50)]
    public async Task Borda_recheada_soma_adicional_por_tamanho(string size, decimal expected)
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(c, ["margherita"], size, crust: "requeijao");
        var item = body.GetProperty("item");
        Assert.Equal(expected, item.GetProperty("unitPrice").GetDecimal());
        Assert.Equal("requeijao", item.GetProperty("crust").GetString());
        Assert.Equal("Requeijão", item.GetProperty("crustName").GetString());
    }

    [Fact]
    public async Task Adicionais_somados_uma_vez_por_unidade_e_remocao_sem_desconto()
    {
        var c = await AuthedClientAsync(_f);
        // Margherita M 49,90 + bacon 9,00 + cebola 3,00 = 61,90.
        var body = await AddPizzaAsync(c, ["margherita"], "M",
            extras: ["bacon", "cebola"], removed: ["manjericão"]);
        var item = body.GetProperty("item");
        Assert.Equal(61.90m, item.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(["bacon", "cebola"],
            item.GetProperty("extraIds").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(["manjericão"],
            item.GetProperty("removedIngredients").EnumerateArray().Select(e => e.GetString()!).ToArray());
    }

    [Fact]
    public async Task Remocao_de_ingrediente_nao_da_desconto()
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(c, ["margherita"], "M", removed: ["manjericão", "azeite"]);
        Assert.Equal(49.90m, body.GetProperty("item").GetProperty("unitPrice").GetDecimal());
    }

    [Fact]
    public async Task Massa_fina_e_integral_nao_alteram_preco()
    {
        var c = await AuthedClientAsync(_f);
        var fina = await AddPizzaAsync(c, ["margherita"], "M", dough: "fina");
        Assert.Equal(49.90m, fina.GetProperty("item").GetProperty("unitPrice").GetDecimal());
        Assert.Equal("fina", fina.GetProperty("item").GetProperty("dough").GetString());

        var c2 = await AuthedClientAsync(_f);
        var integral = await AddPizzaAsync(c2, ["margherita"], "M", dough: "integral");
        Assert.Equal(49.90m, integral.GetProperty("item").GetProperty("unitPrice").GetDecimal());
    }

    // --- Produtos e totais ---

    [Fact]
    public async Task Produto_preco_unitario_vezes_quantidade()
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddProductAsync(c, "refrigerante-lata", quantity: 3);
        var item = body.GetProperty("item");
        Assert.Equal(6.00m, item.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(18.00m, item.GetProperty("lineTotal").GetDecimal());
        Assert.Equal("refrigerante-lata", item.GetProperty("productId").GetString());
        Assert.Equal("Refrigerante lata", item.GetProperty("productName").GetString());
        Assert.Equal(18.00m, body.GetProperty("cart").GetProperty("total").GetDecimal());
    }

    [Fact]
    public async Task Totais_recalculados_no_servidor_a_cada_leitura()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M"); // 49,90
        await AddProductAsync(c, "refrigerante-lata", quantity: 2); // 12,00
        var cart = await GetCartAsync(c);
        Assert.Equal(2, cart.GetProperty("items").GetArrayLength());
        Assert.Equal(61.90m, cart.GetProperty("subtotal").GetDecimal());
        Assert.Equal(61.90m, cart.GetProperty("total").GetDecimal());
    }

    // --- Validações do add ---

    [Fact]
    public async Task Add_loja_inexistente_retorna_404()
    {
        var c = await AuthedClientAsync(_f);
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "inexistente",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
        });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_not_found", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Add_loja_diferente_da_do_carrinho_ativo_retorna_400_store_mismatch()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M", storeId: "centro");
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "jardins",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_mismatch", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Add_sem_jwt_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
        });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Theory]
    [InlineData("pizza", new[] { "margherita", "margherita" }, "M", null, null, "duplicate_flavors")]
    [InlineData("pizza", new[] { "margherita", "calabresa", "chocolate-morango" }, "M", null, null, "invalid_flavor_count")]
    [InlineData("pizza", new[] { "margherita" }, "XG", null, null, "invalid_size")]
    [InlineData("pizza", new[] { "margherita" }, "M", "queijo", null, "invalid_crust")]
    [InlineData("pizza", new[] { "margherita" }, "M", null, new[] { "pepperoni" }, "invalid_extra")]
    [InlineData("pizza", new[] { "inexistente" }, "M", null, null, "item_unavailable")]
    [InlineData("product", null, null, null, null, "invalid_request")]
    public async Task Add_com_dados_invalidos_retorna_400_com_codigo(
        string kind, string[]? flavors, string? size, string? crust, string[]? extras, string expectedError)
    {
        var c = await AuthedClientAsync(_f);
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind,
            flavorIds = flavors,
            size,
            crust,
            extraIds = extras,
            quantity = 1,
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedError, body.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(21)]
    public async Task Add_com_quantidade_fora_de_1_a_20_retorna_400(int quantity)
    {
        var c = await AuthedClientAsync(_f);
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
            quantity,
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_quantity", body.GetProperty("error").GetString());
    }

    // --- PUT / DELETE item ---

    [Fact]
    public async Task Put_quantidade_atualiza_line_total_e_put_zero_remove_o_item()
    {
        var c = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(c, ["margherita"], "M");
        var itemId = body.GetProperty("item").GetProperty("id").GetString()!;

        var put = await c.PutAsJsonAsync($"/api/cart/items/{itemId}", new { quantity = 3 });
        put.EnsureSuccessStatusCode();
        var cart = await put.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(149.70m, cart.GetProperty("total").GetDecimal());
        Assert.Equal(3, cart.GetProperty("items")[0].GetProperty("quantity").GetInt32());
        Assert.Equal(149.70m, cart.GetProperty("items")[0].GetProperty("lineTotal").GetDecimal());

        // quantity 0 = remover (decisão S2, documentada).
        var putZero = await c.PutAsJsonAsync($"/api/cart/items/{itemId}", new { quantity = 0 });
        putZero.EnsureSuccessStatusCode();
        var empty = await putZero.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, empty.GetProperty("items").GetArrayLength());
        Assert.Equal(0m, empty.GetProperty("total").GetDecimal());
        // Carrinho vazio é apagado: GET volta à representação vazia.
        var after = await GetCartAsync(c);
        Assert.Equal(JsonValueKind.Null, after.GetProperty("storeId").ValueKind);
    }

    [Fact]
    public async Task Delete_item_remove_e_retorna_carrinho_recalculado()
    {
        var c = await AuthedClientAsync(_f);
        var pizza = await AddPizzaAsync(c, ["margherita"], "M");
        var refri = await AddProductAsync(c, "refrigerante-lata", quantity: 2);
        var pizzaId = pizza.GetProperty("item").GetProperty("id").GetString()!;

        var del = await c.DeleteAsync($"/api/cart/items/{pizzaId}");
        del.EnsureSuccessStatusCode();
        var cart = await del.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(cart.GetProperty("items").EnumerateArray());
        Assert.Equal(12.00m, cart.GetProperty("total").GetDecimal());
        _ = refri;
    }

    [Fact]
    public async Task Put_e_delete_de_item_de_outro_usuario_retornam_404()
    {
        var cA = await AuthedClientAsync(_f);
        var body = await AddPizzaAsync(cA, ["margherita"], "M");
        var itemId = body.GetProperty("item").GetProperty("id").GetString()!;

        var cB = await AuthedClientAsync(_f);
        var put = await cB.PutAsJsonAsync($"/api/cart/items/{itemId}", new { quantity = 2 });
        Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        var del = await cB.DeleteAsync($"/api/cart/items/{itemId}");
        Assert.Equal(HttpStatusCode.NotFound, del.StatusCode);
        var putBody = await put.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cart_item_not_found", putBody.GetProperty("error").GetString());
    }

    // --- DELETE /api/cart, validate, sync ---

    [Fact]
    public async Task Delete_cart_limpa_o_carrinho_ativo_com_204()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var del = await c.DeleteAsync("/api/cart");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        var cart = await GetCartAsync(c);
        Assert.Equal(JsonValueKind.Null, cart.GetProperty("storeId").ValueKind);
        Assert.Equal(0, cart.GetProperty("items").GetArrayLength());

        // Idempotente: limpar de novo também é 204.
        var again = await c.DeleteAsync("/api/cart");
        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
    }

    [Fact]
    public async Task Validate_recalcula_e_retorna_itens_com_precos_e_divergences_vazio()
    {
        var c = await AuthedClientAsync(_f);
        var pizza = await AddPizzaAsync(c, ["margherita", "calabresa"], "G"); // 68,50
        await AddProductAsync(c, "refrigerante-2l", quantity: 1); // 14,00
        var itemId = pizza.GetProperty("item").GetProperty("id").GetString()!;

        var res = await c.PostAsJsonAsync("/api/cart/validate", new { });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(82.50m, body.GetProperty("subtotal").GetDecimal());
        Assert.Equal(82.50m, body.GetProperty("total").GetDecimal());
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
        var first = body.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("itemId").GetString() == itemId);
        Assert.Equal(68.50m, first.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(68.50m, first.GetProperty("lineTotal").GetDecimal());
        // divergences sempre [] nesta sprint: o cliente nunca envia preços.
        Assert.Equal(0, body.GetProperty("divergences").GetArrayLength());
    }

    [Fact]
    public async Task Sync_ignora_preco_do_cliente_reprecifica_e_pula_invalidos()
    {
        var c = await AuthedClientAsync(_f);
        // Preço de mentira no body (unitPrice 999,99): o servidor ignora.
        var rawJson = """
            {"storeId":"centro","items":[
              {"kind":"pizza","flavorIds":["margherita"],"size":"M","unitPrice":999.99,"quantity":1},
              {"kind":"pizza","flavorIds":["inexistente"],"size":"M","quantity":1},
              {"kind":"product","productId":"refrigerante-lata","quantity":2,"unitPrice":0.01},
              {"kind":"pizza","flavorIds":["margherita","margherita"],"size":"M","quantity":1}
            ]}
            """;
        var res = await c.PostAsync("/api/cart/sync",
            new StringContent(rawJson, Encoding.UTF8, "application/json"));
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();

        // Só 2 itens válidos, com preços do servidor: 49,90 + 2×6,00 = 61,90.
        Assert.Equal(2, body.GetProperty("items").GetArrayLength());
        Assert.Equal(61.90m, body.GetProperty("total").GetDecimal());
        var pizza = body.GetProperty("items").EnumerateArray()
            .First(i => i.GetProperty("kind").GetString() == "pizza");
        Assert.Equal(49.90m, pizza.GetProperty("unitPrice").GetDecimal());
        var skipped = body.GetProperty("skipped");
        Assert.Equal(2, skipped.GetArrayLength());
        Assert.Equal(1, skipped[0].GetProperty("index").GetInt32());
        Assert.Equal("item_unavailable", skipped[0].GetProperty("reason").GetString());
        Assert.Equal(3, skipped[1].GetProperty("index").GetInt32());
        Assert.Equal("duplicate_flavors", skipped[1].GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Sync_substitui_o_carrinho_ativo()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var res = await c.PostAsJsonAsync("/api/cart/sync", new
        {
            storeId = "centro",
            items = new object[]
            {
                new { kind = "pizza", flavorIds = new[] { "calabresa" }, size = "G", quantity = 1 },
            },
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(body.GetProperty("items").EnumerateArray());
        Assert.Equal(68.50m, body.GetProperty("total").GetDecimal());
        Assert.Equal("calabresa",
            body.GetProperty("items")[0].GetProperty("flavorIds")[0].GetString());
        Assert.Equal(0, body.GetProperty("skipped").GetArrayLength());
    }

    [Fact]
    public async Task Sync_em_loja_diferente_da_do_carrinho_ativo_retorna_400()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M", storeId: "centro");
        var res = await c.PostAsJsonAsync("/api/cart/sync", new
        {
            storeId = "jardins",
            items = new object[]
            {
                new { kind = "pizza", flavorIds = new[] { "margherita" }, size = "M", quantity = 1 },
            },
        });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_mismatch", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Sync_sem_jwt_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/cart/sync", new
        {
            storeId = "centro",
            items = Array.Empty<object>(),
        });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}

/// <summary>
/// Testes do "86" no carrinho (sabor pausado). Classe separada com factory
/// própria para o pause/reativar não interferir nos testes acima.
/// </summary>
public sealed class CartAvailabilityTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public CartAvailabilityTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Sabor_pausado_86_nao_entra_no_carrinho_e_reativado_volta()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        // S4 (US-1002/US-1003): pausar item exige admin — promove o usuário.
        await AccountTestHelpers.PromoteAsync(_f, user.Id, "network_admin");

        // Pausa a Calabresa.
        var pause = await c.PostAsJsonAsync("/api/stores/centro/menu/calabresa/availability",
            new { available = false });
        pause.EnsureSuccessStatusCode();

        try
        {
            var res = await c.PostAsJsonAsync("/api/cart/items", new
            {
                storeId = "centro",
                kind = "pizza",
                flavorIds = new[] { "calabresa" },
                size = "M",
                quantity = 1,
            });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("item_unavailable", body.GetProperty("error").GetString());

            // Meio a meio com o sabor pausado também falha.
            var half = await c.PostAsJsonAsync("/api/cart/items", new
            {
                storeId = "centro",
                kind = "pizza",
                flavorIds = new[] { "margherita", "calabresa" },
                size = "M",
                quantity = 1,
            });
            Assert.Equal(HttpStatusCode.BadRequest, half.StatusCode);
        }
        finally
        {
            // Reativa p/ não deixar o seed alterado p/ outros testes da classe.
            var resume = await c.PostAsJsonAsync("/api/stores/centro/menu/calabresa/availability",
                new { available = true });
            resume.EnsureSuccessStatusCode();
        }

        // Reativada: entra no carrinho com o preço do servidor.
        var ok = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "calabresa" },
            size = "M",
            quantity = 1,
        });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var okBody = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(54.90m, okBody.GetProperty("item").GetProperty("unitPrice").GetDecimal());
    }
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Testes de integração do catálogo S1 — primeira parte (SÓ loja e catálogo):
/// US-201 / PIZ-24 (seleção de loja), US-202 / PIZ-25 (home da loja),
/// US-203 / PIZ-26 (cardápio por categoria + busca), US-204 / PIZ-27 ("86").
/// Reutiliza BffFactory (banco InMemory isolado por classe). NÃO valida Postgres real.
/// </summary>
public sealed class StoreCatalogTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public StoreCatalogTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Lista_lojas_sem_coordenadas_ordenada_por_nome_com_status_e_distancia_nula()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores");
        res.EnsureSuccessStatusCode();
        var stores = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, stores.GetArrayLength());

        var first = stores[0];
        var second = stores[1];
        Assert.Equal("centro", first.GetProperty("id").GetString());
        Assert.Equal("Centro", first.GetProperty("name").GetString());
        Assert.Equal("Aberta", first.GetProperty("status").GetString());
        Assert.Equal("Rua das Pizzas, 100 — Centro", first.GetProperty("address").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("distanceKm").ValueKind);
        Assert.Equal("jardins", second.GetProperty("id").GetString());
        Assert.Equal("Fechada", second.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("distanceKm").ValueKind);
    }

    [Fact]
    public async Task Lista_lojas_com_coordenadas_ordenada_por_distancia()
    {
        var c = _f.CreateClient();
        // Coordenadas exatas da loja Centro: distância 0,0 km; Jardins fica a ~4,4 km.
        var res = await c.GetAsync("/api/stores?lat=-23.5505&lng=-46.6333");
        res.EnsureSuccessStatusCode();
        var stores = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, stores.GetArrayLength());
        Assert.Equal("centro", stores[0].GetProperty("id").GetString());
        Assert.Equal(0.0, stores[0].GetProperty("distanceKm").GetDouble());
        Assert.Equal("jardins", stores[1].GetProperty("id").GetString());
        var jardinsKm = stores[1].GetProperty("distanceKm").GetDouble();
        Assert.InRange(jardinsKm, 4.0, 5.0);
    }

    [Fact]
    public async Task Lista_lojas_perto_de_jardins_ordena_jardins_primeiro()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores?lat=-23.5750&lng=-46.6667");
        res.EnsureSuccessStatusCode();
        var stores = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("jardins", stores[0].GetProperty("id").GetString());
        Assert.Equal(0.0, stores[0].GetProperty("distanceKm").GetDouble());
        Assert.Equal("centro", stores[1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Loja_por_id_retorna_detalhe_completo()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/centro");
        res.EnsureSuccessStatusCode();
        var store = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("centro", store.GetProperty("id").GetString());
        Assert.Equal("Centro", store.GetProperty("name").GetString());
        Assert.Equal("Ter–Dom, 18h às 23h", store.GetProperty("hours").GetString());
        Assert.Equal("Aberta", store.GetProperty("status").GetString());
        Assert.Equal(-23.5505, store.GetProperty("latitude").GetDouble());
        Assert.Equal(-46.6333, store.GetProperty("longitude").GetDouble());
    }

    [Fact]
    public async Task Loja_inexistente_retorna_404_store_not_found()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/inexistente");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_not_found", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Home_retorna_loja_categorias_selos_e_ultimo_pedido_nulo()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/centro/home");
        res.EnsureSuccessStatusCode();
        var home = await res.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal("centro", home.GetProperty("store").GetProperty("id").GetString());
        // Sem promoções: o motor de promoções é S5/US-801.
        Assert.Equal(0, home.GetProperty("promotions").GetArrayLength());
        // Categorias do cardápio (PRD v1.2).
        var categories = home.GetProperty("categories").EnumerateArray()
            .Select(e => e.GetString()!).ToArray();
        Assert.Equal(["salgada", "doce", "vegetariana"], categories);
        // Selos: 0/10 sem conta logada (US-101 adiada) — valor honesto, não inventado.
        Assert.Equal(0, home.GetProperty("stamps").GetProperty("current").GetInt32());
        Assert.Equal(10, home.GetProperty("stamps").GetProperty("goal").GetInt32());
        // Último pedido: null sem conta logada (US-101 adiada).
        Assert.Equal(JsonValueKind.Null, home.GetProperty("lastOrder").ValueKind);
    }

    [Fact]
    public async Task Home_loja_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/inexistente/home");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Menu_sem_filtro_retorna_3_itens_disponiveis()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/centro/menu");
        res.EnsureSuccessStatusCode();
        var items = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, items.GetArrayLength());
        Assert.All(items.EnumerateArray(), i => Assert.True(i.GetProperty("available").GetBoolean()));
    }

    [Fact]
    public async Task Menu_por_categoria_filtra_corretamente()
    {
        var c = _f.CreateClient();

        var salgada = await (await c.GetAsync("/api/stores/centro/menu?category=salgada"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(salgada.EnumerateArray());
        Assert.Equal("calabresa", salgada[0].GetProperty("id").GetString());
        Assert.Equal(54.9m, salgada[0].GetProperty("price").GetDecimal());

        var doce = await (await c.GetAsync("/api/stores/centro/menu?category=doce"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(doce.EnumerateArray());
        Assert.Equal("chocolate-morango", doce[0].GetProperty("id").GetString());

        var vegetariana = await (await c.GetAsync("/api/stores/centro/menu?category=vegetariana"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(vegetariana.EnumerateArray());
        Assert.Equal("margherita", vegetariana[0].GetProperty("id").GetString());
        Assert.Equal(49.9m, vegetariana[0].GetProperty("price").GetDecimal());
    }

    [Fact]
    public async Task Menu_categoria_invalida_retorna_400()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/centro/menu?category=premium");
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_category", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Menu_loja_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/api/stores/inexistente/menu");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Menu_busca_por_ingrediente_case_insensitive()
    {
        var c = _f.CreateClient();
        // "mussarela" está em Margherita e Calabresa.
        var res = await c.GetAsync("/api/stores/centro/menu?q=mussarela");
        res.EnsureSuccessStatusCode();
        var items = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, items.GetArrayLength());
        Assert.Equal(["calabresa", "margherita"],
            items.EnumerateArray().Select(i => i.GetProperty("id").GetString()!).OrderBy(x => x).ToArray());
    }

    [Fact]
    public async Task Menu_busca_normaliza_acentos_e_maiusculas()
    {
        var c = _f.CreateClient();
        // q=MORANGO casa com nome/descrição/ingrediente (case-insensitive);
        // q=oregano (sem acento) casa com o ingrediente "orégano".
        var morango = await (await c.GetAsync("/api/stores/centro/menu?q=MORANGO"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(morango.EnumerateArray());
        Assert.Equal("chocolate-morango", morango[0].GetProperty("id").GetString());

        var oregano = await (await c.GetAsync("/api/stores/centro/menu?q=oregano"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(oregano.EnumerateArray());
        Assert.Equal("calabresa", oregano[0].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Menu_mesmos_itens_nas_duas_lojas()
    {
        var c = _f.CreateClient();
        var jardins = await (await c.GetAsync("/api/stores/jardins/menu"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, jardins.GetArrayLength());
        Assert.Equal(["calabresa", "chocolate-morango", "margherita"],
            jardins.EnumerateArray().Select(i => i.GetProperty("id").GetString()!).OrderBy(x => x).ToArray());
    }
}

/// <summary>
/// Testes de mutação do "86" (US-204 / PIZ-27). Classe separada com factory
/// própria para o pause/reativar não interferir nos testes de leitura acima.
/// </summary>
public sealed class MenuAvailabilityTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public MenuAvailabilityTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Item_pausado_some_do_menu_e_reativado_volta()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);

        // Pausa a Calabresa.
        var pause = await c.PostAsJsonAsync("/api/stores/centro/menu/calabresa/availability",
            new { available = false });
        pause.EnsureSuccessStatusCode();
        var paused = await pause.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("calabresa", paused.GetProperty("id").GetString());
        Assert.False(paused.GetProperty("available").GetBoolean());

        // Sumiu do cardápio (só 2 itens; categoria salgada vazia).
        var menu = await (await c.GetAsync("/api/stores/centro/menu"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, menu.GetArrayLength());
        Assert.DoesNotContain(menu.EnumerateArray(), i => i.GetProperty("id").GetString() == "calabresa");
        var salgada = await (await c.GetAsync("/api/stores/centro/menu?category=salgada"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, salgada.GetArrayLength());

        // Reativa: volta ao cardápio.
        var resume = await c.PostAsJsonAsync("/api/stores/centro/menu/calabresa/availability",
            new { available = true });
        resume.EnsureSuccessStatusCode();
        var menuAgain = await (await c.GetAsync("/api/stores/centro/menu"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, menuAgain.GetArrayLength());
        Assert.Contains(menuAgain.EnumerateArray(), i => i.GetProperty("id").GetString() == "calabresa");
    }

    [Fact]
    public async Task Availability_sem_jwt_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/stores/centro/menu/calabresa/availability",
            new { available = false });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Availability_item_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var res = await c.PostAsJsonAsync("/api/stores/centro/menu/inexistente/availability",
            new { available = false });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("menu_item_not_found", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Availability_loja_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var res = await c.PostAsJsonAsync("/api/stores/inexistente/menu/calabresa/availability",
            new { available = false });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_not_found", body.GetProperty("error").GetString());
    }
}

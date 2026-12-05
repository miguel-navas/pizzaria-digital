using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Outbox;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Factory de testes: cada instância usa um banco InMemory isolado (nome = Guid) e
/// ambiente Development (Jwt:Key + DemoUser de appsettings.Development.json).
/// NÃO valida Postgres real — ver README (pendência S0).
/// </summary>
public sealed class BffFactory : WebApplicationFactory<Program>
{
    public string DbName { get; } = "test-" + Guid.NewGuid();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.ConfigureServices(services =>
        {
            var descriptor = services.Single(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
            services.Remove(descriptor);
            services.AddDbContext<AppDbContext>(o => o.UseInMemoryDatabase(DbName));
        });
    }

    public static async Task<(string Access, string Refresh)> LoginAsync(HttpClient client)
    {
        var res = await client.PostAsJsonAsync("/auth/login",
            new { email = "admin@pizzaria.local", password = "Admin@123" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("accessToken").GetString()!,
            body.GetProperty("refreshToken").GetString()!);
    }

    public static HttpClient Authed(HttpClient client, string access)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return client;
    }
}

public sealed class AuthTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public AuthTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Login_ok_retorna_access_jwt_e_refresh()
    {
        var c = _f.CreateClient();
        var (access, refresh) = await BffFactory.LoginAsync(c);
        Assert.False(string.IsNullOrWhiteSpace(access));
        Assert.False(string.IsNullOrWhiteSpace(refresh));
        Assert.NotEqual(access, refresh);
    }

    [Fact]
    public async Task Login_senha_errada_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/auth/login", new { email = "admin@pizzaria.local", password = "errada" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Refresh_rotaciona_e_segundo_uso_do_mesmo_refresh_falha()
    {
        var c = _f.CreateClient();
        var (_, refresh1) = await BffFactory.LoginAsync(c);
        var r1 = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh1 });
        r1.EnsureSuccessStatusCode();
        var body = await r1.Content.ReadFromJsonAsync<JsonElement>();
        var refresh2 = body.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(refresh1, refresh2);

        // Reuso do refresh antigo (já rotacionado) deve falhar...
        var reuse = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh1 });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
        // ...e a família inteira é revogada, então o refresh novo também não funciona mais.
        var afterTheft = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh2 });
        Assert.Equal(HttpStatusCode.Unauthorized, afterTheft.StatusCode);
    }

    [Fact]
    public async Task Logout_invalida_refresh()
    {
        var c = _f.CreateClient();
        var (access, refresh) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var logout = await c.PostAsJsonAsync("/auth/logout", new { refreshToken = refresh });
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
        var again = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = refresh });
        Assert.Equal(HttpStatusCode.Unauthorized, again.StatusCode);
    }

    [Fact]
    public async Task Endpoint_protegido_sem_jwt_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Endpoint_protegido_com_jwt_retorna_200()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var res = await c.GetAsync("/me");
        res.EnsureSuccessStatusCode();
    }
}

public sealed class StoreSessionTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public StoreSessionTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Stores_lista_2_lojas_demo()
    {
        var c = _f.CreateClient();
        var res = await c.GetAsync("/stores");
        res.EnsureSuccessStatusCode();
        var stores = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, stores.GetArrayLength());
    }

    [Fact]
    public async Task Sessao_loja_set_e_get()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var set = await c.PostAsJsonAsync("/session/store", new { storeId = "centro" });
        set.EnsureSuccessStatusCode();
        var get = await c.GetAsync("/session/store");
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("centro", body.GetProperty("storeId").GetString());
    }

    [Fact]
    public async Task Sessao_loja_inexistente_retorna_404()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var res = await c.PostAsJsonAsync("/session/store", new { storeId = "inexistente" });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    [Fact]
    public async Task Sessao_loja_sem_auth_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/session/store", new { storeId = "centro" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}

public sealed class OutboxTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public OutboxTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Login_gera_evento_UserLoggedIn_publicado_pelo_outbox()
    {
        var c = _f.CreateClient();
        await BffFactory.LoginAsync(c);
        var publisher = _f.Services.GetRequiredService<IEventPublisher>();
        // Publisher roda a cada 2 s; aguarda até 10 s.
        for (var i = 0; i < 50; i++)
        {
            if (publisher.Published.Any(p => p.Type == "UserLoggedIn")) break;
            await Task.Delay(200);
        }
        Assert.Contains(publisher.Published, p => p.Type == "UserLoggedIn");
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var msg = await db.OutboxMessages.FirstOrDefaultAsync(m => m.Type == "UserLoggedIn");
        Assert.NotNull(msg);
        Assert.NotNull(msg!.PublishedAt);
    }

    [Fact]
    public async Task Outbox_demo_grava_e_publica()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        BffFactory.Authed(c, access);
        var res = await c.PostAsJsonAsync("/outbox/demo",
            new { type = "DemoEvent", payload = new { hello = "s0" } });
        Assert.Equal(HttpStatusCode.Accepted, res.StatusCode);
        var publisher = _f.Services.GetRequiredService<IEventPublisher>();
        for (var i = 0; i < 50; i++)
        {
            if (publisher.Published.Any(p => p.Type == "DemoEvent")) break;
            await Task.Delay(200);
        }
        Assert.Contains(publisher.Published, p => p.Type == "DemoEvent");
    }
}

public sealed class ObservabilityTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public ObservabilityTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Health_liveness_retorna_200()
    {
        var res = await _f.CreateClient().GetAsync("/health");
        res.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Health_ready_checa_banco_e_retorna_200()
    {
        var res = await _f.CreateClient().GetAsync("/health/ready");
        res.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Info_retorna_nome_e_versao()
    {
        var res = await _f.CreateClient().GetAsync("/info");
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Pizzaria.Bff", body.GetProperty("name").GetString());
        Assert.Equal("0.1.0-s0", body.GetProperty("version").GetString());
    }

    [Fact]
    public async Task CorrelationId_do_cliente_e_devolvido_no_response()
    {
        var c = _f.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Get, "/health");
        req.Headers.Add("X-Correlation-Id", "teste-123");
        var res = await c.SendAsync(req);
        Assert.True(res.Headers.TryGetValues("X-Correlation-Id", out var values));
        Assert.Equal("teste-123", values.Single());
    }

    [Fact]
    public async Task CorrelationId_e_gerado_quando_ausente()
    {
        var res = await _f.CreateClient().GetAsync("/health");
        Assert.True(res.Headers.TryGetValues("X-Correlation-Id", out var values));
        Assert.True(Guid.TryParse(values.Single(), out _));
    }
}

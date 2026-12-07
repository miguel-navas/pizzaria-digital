using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Outbox;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Testes de conta (S1 — US-101 cadastro/login/perfil, US-102 senha, US-103
/// endereços + persistência da loja na sessão). Cada classe tem sua factory
/// (banco InMemory isolado); cada teste registra seu próprio usuário com
/// e-mail único (Guid) para não colidir com os outros testes da classe.
/// </summary>
public static class AccountTestHelpers
{
    public static string UniqueEmail(string prefix = "user") =>
        $"{prefix}-{Guid.NewGuid():N}@exemplo.com".ToLowerInvariant();

    public sealed record RegisteredUser(Guid Id, string Email, string Password, string Access, string Refresh);

    public static async Task<RegisteredUser> RegisterAsync(HttpClient client, string? phone = null, string password = "Senha@123")
    {
        var email = UniqueEmail();
        var res = await client.PostAsJsonAsync("/api/account/register",
            new { name = "Maria Silva", email, phone, password, consent = true });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var user = body.GetProperty("user");
        return new RegisteredUser(
            Guid.Parse(user.GetProperty("id").GetString()!),
            user.GetProperty("email").GetString()!,
            password,
            body.GetProperty("accessToken").GetString()!,
            body.GetProperty("refreshToken").GetString()!);
    }

    public static HttpClient Authed(HttpClient client, string access)
    {
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", access);
        return client;
    }

    /// <summary>
    /// Promove um usuário a um papel (S4, US-1002) direto no banco — é o
    /// bootstrap de admin nos testes (a API não permite auto-promoção).
    /// A autorização lê o papel do banco, então o access token já emitido
    /// continua valendo após a promoção.
    /// </summary>
    public static async Task PromoteAsync(BffFactory f, Guid userId, string role, string? storeId = null)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.AppUsers.FirstAsync(u => u.Id == userId);
        user.Role = role;
        user.StoreId = storeId;
        await db.SaveChangesAsync();
    }

    public static async Task<JsonElement> PostAddressAsync(HttpClient client, object payload)
    {
        var res = await client.PostAsJsonAsync("/api/account/addresses", payload);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    public static object AddressPayload(string street = "Rua das Flores, 100", string label = "Casa") =>
        new
        {
            label,
            street,
            number = "100",
            complement = "Apto 10",
            neighborhood = "Centro",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = -23.5505,
            longitude = -46.6333,
        };
}

public sealed class RegisterTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public RegisterTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Register_ok_retorna_201_com_usuario_e_tokens_auto_login()
    {
        var c = _f.CreateClient();
        var email = AccountTestHelpers.UniqueEmail();
        var res = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Maria Silva", email, phone = "(11) 98765-4321", password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        var user = body.GetProperty("user");
        Assert.Equal("Maria Silva", user.GetProperty("name").GetString());
        Assert.Equal(email, user.GetProperty("email").GetString());
        Assert.Equal("11987654321", user.GetProperty("phone").GetString());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("accessToken").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("refreshToken").GetString()));
        Assert.True(body.TryGetProperty("accessExpiresAt", out _));
        // Consentimento LGPD (S6, US-104): registrado no cadastro e exposto em /me.
        Assert.Equal("v1", user.GetProperty("consentVersion").GetString());
        Assert.NotEqual(JsonValueKind.Null, user.GetProperty("consentGivenAt").ValueKind);

        // Auto-login: o access token já vale p/ /api/account/me.
        AccountTestHelpers.Authed(c, body.GetProperty("accessToken").GetString()!);
        var me = await c.GetAsync("/api/account/me");
        me.EnsureSuccessStatusCode();
        var meBody = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("v1", meBody.GetProperty("consentVersion").GetString());
        Assert.NotEqual(JsonValueKind.Null, meBody.GetProperty("consentGivenAt").ValueKind);
    }

    [Fact]
    public async Task Register_email_duplicado_retorna_409()
    {
        var c = _f.CreateClient();
        var email = AccountTestHelpers.UniqueEmail();
        var first = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email, password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var dup = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Outra Ana", email, password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        var body = await dup.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("email_already_registered", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Register_email_duplicado_case_insensitive_retorna_409()
    {
        var c = _f.CreateClient();
        var email = AccountTestHelpers.UniqueEmail();
        await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email, password = "Senha@123", consent = true });
        var dup = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email = email.ToUpperInvariant(), password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
    }

    [Fact]
    public async Task Register_senha_curta_retorna_400()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email = AccountTestHelpers.UniqueEmail(), password = "curta", consent = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_email_invalido_retorna_400()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email = "nao-e-email", password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_nome_curto_retorna_400()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/account/register",
            new { name = "A", email = AccountTestHelpers.UniqueEmail(), password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_telefone_curto_retorna_400()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email = AccountTestHelpers.UniqueEmail(), phone = "12345", password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Register_gera_evento_UserRegistered_no_outbox()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var msg = await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "UserRegistered" && m.Payload.Contains(user.Id.ToString()));
        Assert.NotNull(msg);
        // E o publisher entrega o evento (polling 2 s).
        var publisher = _f.Services.GetRequiredService<IEventPublisher>();
        for (var i = 0; i < 50; i++)
        {
            if (publisher.Published.Any(p => p.Type == "UserRegistered"
                && p.Payload.Contains(user.Id.ToString()))) break;
            await Task.Delay(200);
        }
        Assert.Contains(publisher.Published, p => p.Type == "UserRegistered"
            && p.Payload.Contains(user.Id.ToString()));
    }
}

public sealed class RealLoginTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public RealLoginTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Login_com_email_de_usuario_real_retorna_200()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var res = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = user.Password });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("accessToken").GetString()));
    }

    [Fact]
    public async Task Login_com_email_case_insensitive_retorna_200()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var res = await c.PostAsJsonAsync("/auth/login",
            new { email = user.Email.ToUpperInvariant(), password = user.Password });
        res.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Login_com_celular_retorna_200()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c, phone: "(11) 98765-4321");
        // Só dígitos...
        var res = await c.PostAsJsonAsync("/auth/login", new { email = "11987654321", password = user.Password });
        res.EnsureSuccessStatusCode();
        // ...e formatado também (normalização tira a formatação).
        var res2 = await c.PostAsJsonAsync("/auth/login", new { email = "(11) 98765-4321", password = user.Password });
        res2.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Login_usuario_real_senha_errada_retorna_401()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var res = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = "Errada@123" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Login_email_inexistente_retorna_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/auth/login",
            new { email = AccountTestHelpers.UniqueEmail("fantasma"), password = "Senha@123" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Login_demo_continua_funcionando_apos_mudanca()
    {
        var c = _f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        Assert.False(string.IsNullOrWhiteSpace(access));
    }

    [Fact]
    public async Task Refresh_de_usuario_real_rotaciona_e_reuso_falha()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var r1 = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = user.Refresh });
        r1.EnsureSuccessStatusCode();
        var body = await r1.Content.ReadFromJsonAsync<JsonElement>();
        var refresh2 = body.GetProperty("refreshToken").GetString()!;
        Assert.NotEqual(user.Refresh, refresh2);
        var reuse = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = user.Refresh });
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
    }
}

public sealed class ProfileTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public ProfileTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Me_retorna_perfil_do_usuario_logado()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c, phone: "11987654321");
        AccountTestHelpers.Authed(c, user.Access);
        var res = await c.GetAsync("/api/account/me");
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(user.Id.ToString(), body.GetProperty("id").GetString());
        Assert.Equal("Maria Silva", body.GetProperty("name").GetString());
        Assert.Equal(user.Email, body.GetProperty("email").GetString());
        Assert.Equal("11987654321", body.GetProperty("phone").GetString());
    }

    [Fact]
    public async Task Me_sem_jwt_retorna_401()
    {
        var res = await _f.CreateClient().GetAsync("/api/account/me");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    [Fact]
    public async Task Put_me_atualiza_nome_e_telefone()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var res = await c.PutAsJsonAsync("/api/account/me",
            new { name = "Maria Souza", phone = "(21) 99999-8888" });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Maria Souza", body.GetProperty("name").GetString());
        Assert.Equal("21999998888", body.GetProperty("phone").GetString());
        Assert.Equal(user.Email, body.GetProperty("email").GetString());
    }

    [Fact]
    public async Task Put_me_nao_troca_email_e_valida_telefone()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        // Campo email no corpo é ignorado (troca de e-mail fora de escopo).
        var res = await c.PutAsJsonAsync("/api/account/me",
            new { name = "Maria Silva", email = "outro@exemplo.com" });
        res.EnsureSuccessStatusCode();
        var me = await c.GetAsync("/api/account/me");
        var body = await me.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(user.Email, body.GetProperty("email").GetString());

        var bad = await c.PutAsJsonAsync("/api/account/me", new { phone = "123" });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
    }
}

public sealed class PasswordTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public PasswordTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Password_change_ok_e_login_com_nova_senha_funciona()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var res = await c.PostAsJsonAsync("/api/account/password-change",
            new { currentPassword = user.Password, newPassword = "NovaSenha@456" });
        res.EnsureSuccessStatusCode();
        var loginNew = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = "NovaSenha@456" });
        loginNew.EnsureSuccessStatusCode();
        var loginOld = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = user.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, loginOld.StatusCode);
    }

    [Fact]
    public async Task Password_change_senha_atual_errada_retorna_400()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var res = await c.PostAsJsonAsync("/api/account/password-change",
            new { currentPassword = "Errada@123", newPassword = "NovaSenha@456" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_current_password", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Reset_request_sempre_200_e_em_dev_devolve_token()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var res = await c.PostAsJsonAsync("/api/account/password-reset/request", new { email = user.Email });
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("devResetToken", out var token));
        Assert.False(string.IsNullOrWhiteSpace(token.GetString()));

        // E-mail inexistente: também 200, SEM token (sem enumeração).
        var ghost = await c.PostAsJsonAsync("/api/account/password-reset/request",
            new { email = AccountTestHelpers.UniqueEmail("fantasma") });
        Assert.Equal(HttpStatusCode.OK, ghost.StatusCode);
        var ghostBody = await ghost.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(ghostBody.TryGetProperty("devResetToken", out _));
    }

    [Fact]
    public async Task Reset_confirm_ok_redefine_senha_e_revoga_refresh_antigo()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var req = await c.PostAsJsonAsync("/api/account/password-reset/request", new { email = user.Email });
        var reqBody = await req.Content.ReadFromJsonAsync<JsonElement>();
        var token = reqBody.GetProperty("devResetToken").GetString()!;

        var confirm = await c.PostAsJsonAsync("/api/account/password-reset/confirm",
            new { email = user.Email, token, newPassword = "Resetada@789" });
        confirm.EnsureSuccessStatusCode();

        // Senha nova funciona, antiga não.
        var loginNew = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = "Resetada@789" });
        loginNew.EnsureSuccessStatusCode();
        var loginOld = await c.PostAsJsonAsync("/auth/login", new { email = user.Email, password = user.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, loginOld.StatusCode);
        // Refresh anterior ao reset está revogado.
        var refreshOld = await c.PostAsJsonAsync("/auth/refresh", new { refreshToken = user.Refresh });
        Assert.Equal(HttpStatusCode.Unauthorized, refreshOld.StatusCode);
    }

    [Fact]
    public async Task Reset_confirm_token_reutilizado_retorna_400()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var req = await c.PostAsJsonAsync("/api/account/password-reset/request", new { email = user.Email });
        var token = (await req.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devResetToken").GetString()!;
        var first = await c.PostAsJsonAsync("/api/account/password-reset/confirm",
            new { email = user.Email, token, newPassword = "Resetada@789" });
        first.EnsureSuccessStatusCode();
        var second = await c.PostAsJsonAsync("/api/account/password-reset/confirm",
            new { email = user.Email, token, newPassword = "OutraSenha@000" });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task Reset_confirm_token_invalido_retorna_400()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var res = await c.PostAsJsonAsync("/api/account/password-reset/confirm",
            new { email = user.Email, token = "token-qualquer-invalido", newPassword = "Resetada@789" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Reset_confirm_token_expirado_retorna_400()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        var req = await c.PostAsJsonAsync("/api/account/password-reset/request", new { email = user.Email });
        var token = (await req.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("devResetToken").GetString()!;
        // Envelhece o token direto no banco (simula 1h+ depois).
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var row = await db.PasswordResetTokens.FirstAsync(t => t.UserId == user.Id);
            row.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }
        var res = await c.PostAsJsonAsync("/api/account/password-reset/confirm",
            new { email = user.Email, token, newPassword = "Resetada@789" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }
}

public sealed class AddressTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public AddressTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Addresses_lista_vazia_inicialmente()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var res = await c.GetAsync("/api/account/addresses");
        res.EnsureSuccessStatusCode();
        var list = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, list.GetArrayLength());
    }

    [Fact]
    public async Task Create_primeiro_endereco_vira_padrao_automaticamente()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var created = await AccountTestHelpers.PostAddressAsync(c, AccountTestHelpers.AddressPayload());
        Assert.True(created.GetProperty("isDefault").GetBoolean());
        Assert.Equal("Rua das Flores, 100", created.GetProperty("street").GetString());
    }

    [Fact]
    public async Task Create_segundo_com_isDefault_move_o_padrao()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var first = await AccountTestHelpers.PostAddressAsync(c, AccountTestHelpers.AddressPayload(label: "Casa"));
        var payload2 = new
        {
            label = "Trabalho",
            street = "Av. Paulista, 1000",
            number = "1000",
            neighborhood = "Bela Vista",
            city = "São Paulo",
            state = "SP",
            zipCode = "01310-100",
            isDefault = true,
        };
        var second = await AccountTestHelpers.PostAddressAsync(c, payload2);
        Assert.True(second.GetProperty("isDefault").GetBoolean());
        var list = await (await c.GetAsync("/api/account/addresses")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, list.GetArrayLength());
        Assert.Equal(second.GetProperty("id").GetString(), list[0].GetProperty("id").GetString());
        Assert.True(list[0].GetProperty("isDefault").GetBoolean());
        Assert.False(list[1].GetProperty("isDefault").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetString(), list[1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Create_sem_rua_cidade_ou_cep_retorna_400()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var noStreet = await c.PostAsJsonAsync("/api/account/addresses",
            new { city = "São Paulo", zipCode = "01000-000" });
        Assert.Equal(HttpStatusCode.BadRequest, noStreet.StatusCode);
        var noCity = await c.PostAsJsonAsync("/api/account/addresses",
            new { street = "Rua A", zipCode = "01000-000" });
        Assert.Equal(HttpStatusCode.BadRequest, noCity.StatusCode);
        var noZip = await c.PostAsJsonAsync("/api/account/addresses",
            new { street = "Rua A", city = "São Paulo" });
        Assert.Equal(HttpStatusCode.BadRequest, noZip.StatusCode);
    }

    [Fact]
    public async Task Update_endereco_ok_e_de_outro_usuario_retorna_404()
    {
        var c = _f.CreateClient();
        var userA = await AccountTestHelpers.RegisterAsync(c);
        var userB = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, userA.Access);
        var created = await AccountTestHelpers.PostAddressAsync(c, AccountTestHelpers.AddressPayload());
        var id = created.GetProperty("id").GetString()!;

        var update = await c.PutAsJsonAsync($"/api/account/addresses/{id}",
            new { street = "Rua Nova, 200", city = "Campinas" });
        update.EnsureSuccessStatusCode();
        var updated = await update.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Rua Nova, 200", updated.GetProperty("street").GetString());
        Assert.Equal("Campinas", updated.GetProperty("city").GetString());

        // Outro usuário: 404 (não vaza existência).
        AccountTestHelpers.Authed(c, userB.Access);
        var fromOther = await c.PutAsJsonAsync($"/api/account/addresses/{id}", new { street = "Rua X" });
        Assert.Equal(HttpStatusCode.NotFound, fromOther.StatusCode);
        var deleteOther = await c.DeleteAsync($"/api/account/addresses/{id}");
        Assert.Equal(HttpStatusCode.NotFound, deleteOther.StatusCode);
    }

    [Fact]
    public async Task Delete_endereco_padrao_promove_o_mais_antigo()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var first = await AccountTestHelpers.PostAddressAsync(c, AccountTestHelpers.AddressPayload(label: "Casa"));
        var second = await AccountTestHelpers.PostAddressAsync(c, new
        {
            label = "Trabalho",
            street = "Av. Paulista, 1000",
            city = "São Paulo",
            zipCode = "01310-100",
        });
        // O primeiro é o padrão; exclui-lo promove o segundo (único restante).
        var del = await c.DeleteAsync($"/api/account/addresses/{first.GetProperty("id").GetString()}");
        Assert.Equal(HttpStatusCode.NoContent, del.StatusCode);
        var list = await (await c.GetAsync("/api/account/addresses")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(second.GetProperty("id").GetString(), list[0].GetProperty("id").GetString());
        Assert.True(list[0].GetProperty("isDefault").GetBoolean());
    }

    [Fact]
    public async Task Set_default_move_o_padrao()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var first = await AccountTestHelpers.PostAddressAsync(c, AccountTestHelpers.AddressPayload(label: "Casa"));
        var second = await AccountTestHelpers.PostAddressAsync(c, new
        {
            label = "Trabalho",
            street = "Av. Paulista, 1000",
            city = "São Paulo",
            zipCode = "01310-100",
        });
        var res = await c.PostAsync($"/api/account/addresses/{second.GetProperty("id").GetString()}/default", null);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("isDefault").GetBoolean());
        var list = await (await c.GetAsync("/api/account/addresses")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, list.GetArrayLength());
        Assert.True(list[0].GetProperty("isDefault").GetBoolean());
        Assert.Equal(second.GetProperty("id").GetString(), list[0].GetProperty("id").GetString());
        Assert.False(list[1].GetProperty("isDefault").GetBoolean());
        Assert.Equal(first.GetProperty("id").GetString(), list[1].GetProperty("id").GetString());
    }

    [Fact]
    public async Task Addresses_sem_jwt_retorna_401()
    {
        var res = await _f.CreateClient().GetAsync("/api/account/addresses");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }
}

public sealed class SessionPersistenceTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public SessionPersistenceTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Session_store_persiste_preferred_store_no_usuario()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        var set = await c.PostAsJsonAsync("/session/store", new { storeId = "centro" });
        set.EnsureSuccessStatusCode();
        var get = await c.GetAsync("/session/store");
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("centro", body.GetProperty("storeId").GetString());
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbUser = await db.AppUsers.FirstAsync(u => u.Id == user.Id);
        Assert.Equal("centro", dbUser.PreferredStoreId);
    }

    [Fact]
    public async Task Session_store_get_prefere_valor_persistido()
    {
        var c = _f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        // Sessão em memória = centro...
        var set = await c.PostAsJsonAsync("/session/store", new { storeId = "centro" });
        set.EnsureSuccessStatusCode();
        // ...mas o valor persistido muda p/ jardins (simula outra instância/restart).
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var dbUser = await db.AppUsers.FirstAsync(u => u.Id == user.Id);
            dbUser.PreferredStoreId = "jardins";
            await db.SaveChangesAsync();
        }
        var get = await c.GetAsync("/session/store");
        var body = await get.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("jardins", body.GetProperty("storeId").GetString());
    }
}

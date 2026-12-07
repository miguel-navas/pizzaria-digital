using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pizzaria.Bff.Infrastructure.Data;
using Pizzaria.Bff.Loyalty;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Testes de integração da Sprint S6 (US-104/US-903/US-904/US-1004/US-1005):
/// LGPD (consentimento, exportação, exclusão), resgate da cortesia,
/// antifraude no cancelamento, horário de funcionamento e relatórios.
/// Validados contra os fakes de dev (sem Mercado Pago/parceiro real).
/// NÃO valida Postgres real nem o cliente SignalR.
/// </summary>
public sealed class Sprint6LgpdTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint6LgpdTests(BffFactory f) => _f = f;

    private static async Task<(HttpClient Client, AccountTestHelpers.RegisteredUser User)> CustomerClientAsync(
        BffFactory f, string? phone = "(11) 98765-4321")
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c, phone);
        AccountTestHelpers.Authed(c, user.Access);
        return (c, user);
    }

    private static async Task<HttpClient> AdminClientAsync(BffFactory f, string role = "network_admin", string? storeId = null)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        await AccountTestHelpers.PromoteAsync(f, user.Id, role, storeId);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task<HttpClient> DemoClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var (access, _) = await BffFactory.LoginAsync(c);
        AccountTestHelpers.Authed(c, access);
        return c;
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua das Flores, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = -23.5505,
            longitude = -46.6333,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task AddPizzaAsync(HttpClient c, string flavor = "margherita")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { flavor },
            size = "M",
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> CreateCashOrderAsync(HttpClient c, string fulfillment, Guid? addressId = null, string? couponCode = null)
    {
        await AddPizzaAsync(c);
        object body = fulfillment == "delivery"
            ? new { fulfillment, addressId, paymentMethod = "cash_on_delivery", couponCode } as object
            : new { fulfillment, paymentMethod = "cash_on_delivery", couponCode } as object;
        var res = await c.PostAsJsonAsync("/api/checkout/orders", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task KdsAcceptAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/accept", new { });
        res.EnsureSuccessStatusCode();
    }

    private static async Task KdsAdvanceAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/advance", new { });
        res.EnsureSuccessStatusCode();
    }

    /// <summary>Leva um pedido de retirada até picked_up (ganha 1 selo).</summary>
    private static async Task CompletePickupAsync(HttpClient c, HttpClient admin, string fulfillment = "pickup", Guid? addressId = null, string? couponCode = null)
    {
        var order = await CreateCashOrderAsync(c, fulfillment, addressId, couponCode);
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        if (fulfillment == "pickup")
        {
            var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
            var code = detail.GetProperty("pickupCode").GetString()!;
            var done = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
            done.EnsureSuccessStatusCode();
            return;
        }
        await KdsAdvanceAsync(admin, orderId); // out_for_delivery
        var delivered = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "code", proofDetail = "1234" });
        delivered.EnsureSuccessStatusCode();
    }

    // --- US-104: consentimento ---

    [Fact]
    public async Task Register_sem_consentimento_retorna_400_consent_required()
    {
        var c = _f.CreateClient();
        var email = AccountTestHelpers.UniqueEmail();

        var missing = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email, password = "Senha@123" });
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal("consent_required",
            (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var denied = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email, password = "Senha@123", consent = false });
        Assert.Equal(HttpStatusCode.BadRequest, denied.StatusCode);
        Assert.Equal("consent_required",
            (await denied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var ok = await c.PostAsJsonAsync("/api/account/register",
            new { name = "Ana", email, password = "Senha@123", consent = true });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("v1", body.GetProperty("user").GetProperty("consentVersion").GetString());
        Assert.NotEqual(JsonValueKind.Null, body.GetProperty("user").GetProperty("consentGivenAt").ValueKind);
    }

    // --- US-104: exportação ---

    [Fact]
    public async Task Export_retorna_meus_dados_e_demo_recebe_404()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        await CreateAddressAsync(c);

        // Push subscription (entra no export).
        var sub = await c.PostAsJsonAsync("/api/push/subscriptions", new
        {
            endpoint = "https://push.exemplo.com/sub-s6",
            p256dh = "chave-p256dh",
            auth = "chave-auth",
        });
        sub.EnsureSuccessStatusCode();

        // Cupom usado num pedido (entra no export).
        var coupon = await admin.PostAsJsonAsync("/api/admin/coupons", new
        {
            code = "EXPORT10",
            discountType = "percent",
            discountValue = 10,
            validFrom = DateTimeOffset.UtcNow.AddHours(-1),
            validTo = DateTimeOffset.UtcNow.AddDays(7),
        });
        coupon.EnsureSuccessStatusCode();

        // Pedido concluído: gera selo + logs de notificação (order_confirmed).
        await CompletePickupAsync(c, admin, couponCode: "EXPORT10");

        var res = await c.GetAsync("/api/account/me/export");
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();

        var profile = body.GetProperty("profile");
        Assert.Equal("Maria Silva", profile.GetProperty("name").GetString());
        Assert.Contains("@exemplo.com", profile.GetProperty("email").GetString());
        Assert.Equal("11987654321", profile.GetProperty("phone").GetString());
        Assert.Equal("v1", profile.GetProperty("consentVersion").GetString());
        Assert.NotEqual(JsonValueKind.Null, profile.GetProperty("consentGivenAt").ValueKind);

        Assert.Single(body.GetProperty("addresses").EnumerateArray());
        var orders = body.GetProperty("orders").EnumerateArray().ToList();
        Assert.Single(orders);
        Assert.Equal("pickup", orders[0].GetProperty("fulfillment").GetString());
        var items = orders[0].GetProperty("items").EnumerateArray().ToList();
        Assert.Single(items);
        Assert.Contains("Margherita", items[0].GetProperty("description").GetString());
        Assert.Equal(1, items[0].GetProperty("quantity").GetInt32());

        Assert.Single(body.GetProperty("loyaltyStamps").EnumerateArray());
        Assert.Empty(body.GetProperty("loyaltyRedemptions").EnumerateArray());
        var couponUses = body.GetProperty("couponUses").EnumerateArray().ToList();
        Assert.Single(couponUses);
        Assert.Equal("EXPORT10", couponUses[0].GetProperty("couponCode").GetString());
        var push = body.GetProperty("pushSubscriptions").EnumerateArray().ToList();
        Assert.Single(push);
        Assert.Equal("https://push.exemplo.com/sub-s6", push[0].GetProperty("endpoint").GetString());
        var logs = body.GetProperty("notificationLogs").EnumerateArray().ToList();
        Assert.NotEmpty(logs);
        Assert.Contains(logs, l => l.GetProperty("kind").GetString() == "order_confirmed");

        // Identidade demo não tem conta: 404 user_not_found.
        var demo = await DemoClientAsync(_f);
        Assert.Equal(HttpStatusCode.NotFound, (await demo.GetAsync("/api/account/me/export")).StatusCode);
    }

    // --- US-104: exclusão (anonimização) ---

    [Fact]
    public async Task Delete_senha_errada_403_e_senha_certa_anonimiza()
    {
        var (c, user) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        await c.PostAsJsonAsync("/api/push/subscriptions", new
        {
            endpoint = "https://push.exemplo.com/sub-del",
            p256dh = "chave-p256dh",
            auth = "chave-auth",
        });
        // Pedido de entrega concluído: selo + snapshot de endereço + logs.
        await CompletePickupAsync(c, admin, fulfillment: "delivery", addressId: addressId);

        var wrong = await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account/me")
        {
            Content = JsonContent.Create(new { password = "SenhaErrada@123" }),
        });
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        Assert.Equal("wrong_password",
            (await wrong.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var ok = await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account/me")
        {
            Content = JsonContent.Create(new { password = "Senha@123" }),
        });
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var dbUser = await db.AppUsers.FirstAsync(u => u.Id == user.Id);
        Assert.Equal("Conta excluída", dbUser.Name);
        Assert.StartsWith("deleted-", dbUser.Email);
        Assert.EndsWith("@deleted.local", dbUser.Email);
        Assert.Null(dbUser.Phone);
        Assert.Null(dbUser.Cpf);
        Assert.Null(dbUser.PreferredStoreId);
        Assert.Null(dbUser.StoreId);
        Assert.Null(dbUser.ConsentGivenAt);
        Assert.Null(dbUser.ConsentVersion);
        Assert.Equal(0, await db.Addresses.CountAsync(a => a.UserId == user.Id));
        Assert.Equal(0, await db.RefreshTokens.CountAsync(r => r.UserId == user.Id.ToString()));
        Assert.Equal(0, await db.PasswordResetTokens.CountAsync(t => t.UserId == user.Id));
        Assert.Equal(0, await db.PushSubscriptions.CountAsync(s => s.UserId == user.Id));
        Assert.Equal(0, await db.NotificationLogs.CountAsync(l => l.UserId == user.Id));
        Assert.Equal(0, await db.CouponUses.CountAsync(u => u.UserId == user.Id));
        Assert.Equal(0, await db.LoyaltyStamps.CountAsync(s => s.UserId == user.Id));
        Assert.Equal(0, await db.Carts.CountAsync(x => x.UserId == user.Id));
        // Pedidos são registros do negócio: permanecem, sem o snapshot de endereço.
        var orders = await db.Orders.Where(o => o.UserId == user.Id).ToListAsync();
        Assert.Single(orders);
        Assert.Null(orders[0].AddressSnapshot);
        Assert.NotNull(await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "UserDeleted" && m.Payload.Contains(user.Id.ToString())));

        // /me continua respondendo com o perfil anonimizado (JWT stateless).
        var me = await (await c.GetAsync("/api/account/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Conta excluída", me.GetProperty("name").GetString());
        Assert.StartsWith("deleted-", me.GetProperty("email").GetString());

        // Login com as credenciais antigas não funciona mais.
        var anon = _f.CreateClient();
        var login = await anon.PostAsJsonAsync("/auth/login", new { email = user.Email, password = user.Password });
        Assert.Equal(HttpStatusCode.Unauthorized, login.StatusCode);
    }

    [Fact]
    public async Task Delete_conta_admin_retorna_403()
    {
        var (c, user) = await CustomerClientAsync(_f);
        await AccountTestHelpers.PromoteAsync(_f, user.Id, "store_admin", "centro");
        var res = await c.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account/me")
        {
            Content = JsonContent.Create(new { password = "Senha@123" }),
        });
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("admin_account_cannot_delete",
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Delete_demo_recebe_404()
    {
        var demo = await DemoClientAsync(_f);
        var res = await demo.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "/api/account/me")
        {
            Content = JsonContent.Create(new { password = "Admin@123" }),
        });
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
        Assert.Equal("user_not_found",
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }
}

/// <summary>
/// Testes do resgate da cortesia (S6, US-903 — D2) e do antifraude no
/// cancelamento (US-904). Factory própria: promoções de resgate e selos
/// não podem vazar entre testes — toda promoção criada é apagada em finally.
/// </summary>
public sealed class Sprint6RedemptionTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint6RedemptionTests(BffFactory f) => _f = f;

    private static int TodayWeekday() => (int)DateTimeOffset.UtcNow.DayOfWeek;

    private static async Task<(HttpClient Client, AccountTestHelpers.RegisteredUser User)> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return (c, user);
    }

    private static async Task<HttpClient> AdminClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        await AccountTestHelpers.PromoteAsync(f, user.Id, "network_admin");
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task AddPizzaAsync(HttpClient c, string[] flavors, string size = "M",
        string? crust = null, string storeId = "centro")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId,
            kind = "pizza",
            flavorIds = flavors,
            size,
            crust,
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task ClearCartAsync(HttpClient c)
    {
        var res = await c.DeleteAsync("/api/cart");
        Assert.Equal(HttpStatusCode.NoContent, res.StatusCode);
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua das Flores, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = -23.5505,
            longitude = -46.6333,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task<string> CreateRedeemPromoAsync(HttpClient admin)
    {
        var res = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions", new
        {
            name = "Resgate vegetariana G",
            discountType = "percent",
            discountValue = 10,
            validFrom = DateTimeOffset.UtcNow.AddHours(-1),
            validTo = DateTimeOffset.UtcNow.AddDays(7),
            weekdays = TodayWeekday().ToString(),
            size = "G",
            category = "vegetariana",
        });
        res.EnsureSuccessStatusCode();
        var promo = await res.Content.ReadFromJsonAsync<JsonElement>();
        return promo.GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(HttpResponseMessage Res, JsonElement Body)> CreateOrderAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/orders", body);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (res, json);
    }

    private static async Task KdsAcceptAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/accept", new { });
        res.EnsureSuccessStatusCode();
    }

    private static async Task KdsAdvanceAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/advance", new { });
        res.EnsureSuccessStatusCode();
    }

    /// <summary>Completa 1 pedido de retirada (ganha 1 selo).</summary>
    private static async Task CompletePickupAsync(HttpClient c, HttpClient admin)
    {
        await AddPizzaAsync(c, ["margherita"]);
        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
        res.EnsureSuccessStatusCode();
        var order = await res.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var code = detail.GetProperty("pickupCode").GetString()!;
        var done = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
        done.EnsureSuccessStatusCode();
    }

    private static async Task EarnStampsAsync(HttpClient c, HttpClient admin, int count)
    {
        for (var i = 0; i < count; i++)
            await CompletePickupAsync(c, admin);
    }

    private static async Task<int> AvailableStampsAsync(BffFactory f, Guid userId)
    {
        using var scope = f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.LoyaltyStamps.CountAsync(s => s.UserId == userId && s.RedeemedAt == null);
    }

    // --- US-903: sabores resgatáveis ---

    [Fact]
    public async Task Redeemable_lista_sabores_com_promocao_ativa_e_404_loja_inexistente()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);

        var empty = await (await c.GetAsync("/api/loyalty/redeemable?storeId=centro"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("centro", empty.GetProperty("storeId").GetString());
        Assert.Empty(empty.GetProperty("flavors").EnumerateArray());

        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            var res = await c.GetAsync("/api/loyalty/redeemable?storeId=centro");
            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            var flavors = body.GetProperty("flavors").EnumerateArray().ToList();
            Assert.Single(flavors);
            Assert.Equal("margherita", flavors[0].GetProperty("menuItemId").GetString());
            Assert.Equal("Margherita", flavors[0].GetProperty("name").GetString());
            Assert.Equal("vegetariana", flavors[0].GetProperty("category").GetString());
            Assert.Equal(49.90m, flavors[0].GetProperty("price").GetDecimal());
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }

        var missing = await c.GetAsync("/api/loyalty/redeemable?storeId=inexistente");
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal("store_not_found",
            (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    // --- US-903: caminho feliz (entrega, frete cobrado) ---

    [Fact]
    public async Task Resgate_caminho_feliz_pizza_gratis_frete_cobrado()
    {
        var (c, user) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await EarnStampsAsync(c, admin, 10);
            Assert.Equal(10, await AvailableStampsAsync(_f, user.Id));
            var addressId = await CreateAddressAsync(c);

            // G margherita (62,50) + borda requeijão G (10,00) = 72,50.
            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "requeijao");
            var preview = await PreviewAsync(c, new
            {
                fulfillment = "delivery",
                addressId,
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Equal(72.50m, preview.GetProperty("subtotal").GetDecimal());
            Assert.Equal(72.50m, preview.GetProperty("loyaltyDiscount").GetDecimal());
            Assert.Equal(5.00m, preview.GetProperty("deliveryFee").GetDecimal());
            Assert.Equal(5.00m, preview.GetProperty("total").GetDecimal());
            Assert.True(preview.GetProperty("canCheckout").GetBoolean());
            var redemption = preview.GetProperty("loyaltyRedemption");
            Assert.Equal(10, redemption.GetProperty("stampsUsed").GetInt32());
            Assert.Equal("margherita", redemption.GetProperty("flavorId").GetString());
            Assert.Equal("Margherita", redemption.GetProperty("flavorName").GetString());
            var discounts = preview.GetProperty("discounts").EnumerateArray().ToList();
            Assert.Single(discounts);
            Assert.Equal("loyalty", discounts[0].GetProperty("kind").GetString());
            Assert.Equal("Pizza grátis (fidelidade)", discounts[0].GetProperty("name").GetString());
            Assert.Equal(72.50m, discounts[0].GetProperty("amount").GetDecimal());

            var (res, order) = await CreateOrderAsync(c, new
            {
                fulfillment = "delivery",
                addressId,
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            Assert.Equal("awaiting_payment", order.GetProperty("status").GetString());
            Assert.Equal(72.50m, order.GetProperty("subtotal").GetDecimal());
            Assert.Equal(72.50m, order.GetProperty("loyaltyDiscount").GetDecimal());
            Assert.Equal(5.00m, order.GetProperty("deliveryFee").GetDecimal());
            Assert.Equal(5.00m, order.GetProperty("total").GetDecimal());
            Assert.Equal(72.50m, order.GetProperty("discountTotal").GetDecimal());
            Assert.NotEqual(JsonValueKind.Null, order.GetProperty("loyaltyRedemptionId").ValueKind);
            Assert.Equal("pending", order.GetProperty("payment").GetProperty("status").GetString());
            Assert.NotEqual(JsonValueKind.Null, order.GetProperty("payment").GetProperty("paymentId").ValueKind);

            // 10 selos consumidos; resgate registrado; progresso volta a 0/10.
            Assert.Equal(0, await AvailableStampsAsync(_f, user.Id));
            var me = await (await c.GetAsync("/api/loyalty/me")).Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(0, me.GetProperty("stamps").GetInt32());
            Assert.Equal("0/10", me.GetProperty("progressLabel").GetString());
            var redemptions = await (await c.GetAsync("/api/loyalty/redemptions"))
                .Content.ReadFromJsonAsync<JsonElement>();
            var list = redemptions.EnumerateArray().ToList();
            Assert.Single(list);
            Assert.Equal(order.GetProperty("number").GetString(), list[0].GetProperty("orderNumber").GetString());
            Assert.Equal("Margherita", list[0].GetProperty("flavorName").GetString());
            Assert.Equal("centro", list[0].GetProperty("storeId").GetString());

            using var scope = _f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var orderId = Guid.Parse(order.GetProperty("orderId").GetString()!);
            var redemptionRow = await db.LoyaltyRedemptions.FirstOrDefaultAsync(r => r.OrderId == orderId);
            Assert.NotNull(redemptionRow);
            Assert.Equal(10, redemptionRow!.StampsUsed);
            Assert.Equal("margherita", redemptionRow.FlavorId);
            Assert.Equal(10, await db.LoyaltyStamps.CountAsync(
                s => s.UserId == user.Id && s.RedeemedAt != null && s.RedemptionId == redemptionRow.Id));
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-903: retirada com total 0 confirma na hora ---

    [Fact]
    public async Task Resgate_retirada_total_zero_confirma_na_hora_sem_mercado_pago()
    {
        var (c, user) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await EarnStampsAsync(c, admin, 10);
            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "requeijao");
            var (res, order) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            Assert.Equal("confirmed", order.GetProperty("status").GetString());
            Assert.Equal(0m, order.GetProperty("total").GetDecimal());
            Assert.Equal(72.50m, order.GetProperty("loyaltyDiscount").GetDecimal());
            Assert.Equal("approved", order.GetProperty("payment").GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, order.GetProperty("payment").GetProperty("paymentId").ValueKind);
            Assert.Equal(0, await AvailableStampsAsync(_f, user.Id));
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-903: sem selos suficientes ---

    [Fact]
    public async Task Resgate_sem_10_selos_retorna_400()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "requeijao");
            var preview = await PreviewAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Contains("loyalty_not_enough_stamps", preview.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
            Assert.False(preview.GetProperty("canCheckout").GetBoolean());

            var (res, body) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("loyalty_not_enough_stamps", body.GetProperty("error").GetString());
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-903: carrinho inválido ---

    [Fact]
    public async Task Resgate_carrinho_invalido_retorna_400()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await EarnStampsAsync(c, admin, 10);

            // Tamanho M (precisa ser G).
            await AddPizzaAsync(c, ["margherita"], size: "M", crust: "requeijao");
            var (resM, bodyM) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "cash_on_delivery",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.BadRequest, resM.StatusCode);
            Assert.Equal("loyalty_cart_invalid", bodyM.GetProperty("error").GetString());
            await ClearCartAsync(c);

            // Borda catupiry (precisa ser requeijão).
            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "catupiry");
            var (resC, bodyC) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "cash_on_delivery",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.BadRequest, resC.StatusCode);
            Assert.Equal("loyalty_cart_invalid", bodyC.GetProperty("error").GetString());
            await ClearCartAsync(c);

            // Meio a meio (precisa ser 1 sabor).
            await AddPizzaAsync(c, ["margherita", "calabresa"], size: "G", crust: "requeijao");
            var (resH, bodyH) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "cash_on_delivery",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.BadRequest, resH.StatusCode);
            Assert.Equal("loyalty_cart_invalid", bodyH.GetProperty("error").GetString());
            await ClearCartAsync(c);

            // Sabor sem promoção de resgate (calabresa é salgada; a promoção é vegetariana).
            await AddPizzaAsync(c, ["calabresa"], size: "G", crust: "requeijao");
            var preview = await PreviewAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "cash_on_delivery",
                redeemLoyalty = true,
            });
            Assert.Contains("loyalty_cart_invalid", preview.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-903: cupom não combina com resgate ---

    [Fact]
    public async Task Resgate_com_cupom_retorna_400()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await EarnStampsAsync(c, admin, 10);
            var coupon = await admin.PostAsJsonAsync("/api/admin/coupons", new
            {
                code = "RESGATE10",
                discountType = "percent",
                discountValue = 10,
                validFrom = DateTimeOffset.UtcNow.AddHours(-1),
                validTo = DateTimeOffset.UtcNow.AddDays(7),
            });
            coupon.EnsureSuccessStatusCode();

            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "requeijao");
            var (res, body) = await CreateOrderAsync(c, new
            {
                fulfillment = "pickup",
                paymentMethod = "cash_on_delivery",
                couponCode = "RESGATE10",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("coupon_not_allowed_with_redemption", body.GetProperty("error").GetString());
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-904: cancelamento desfaz o resgate ---

    [Fact]
    public async Task Cancelamento_de_pedido_resgatado_restaura_selos()
    {
        var (c, user) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var promoId = await CreateRedeemPromoAsync(admin);
        try
        {
            await EarnStampsAsync(c, admin, 10);
            var addressId = await CreateAddressAsync(c);
            await AddPizzaAsync(c, ["margherita"], size: "G", crust: "requeijao");
            var (res, order) = await CreateOrderAsync(c, new
            {
                fulfillment = "delivery",
                addressId,
                paymentMethod = "pix",
                redeemLoyalty = true,
            });
            Assert.Equal(HttpStatusCode.Created, res.StatusCode);
            var orderId = order.GetProperty("orderId").GetString()!;
            Assert.Equal(0, await AvailableStampsAsync(_f, user.Id));

            var cancel = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Desisti" });
            cancel.EnsureSuccessStatusCode();
            var cancelled = await cancel.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("cancelled", cancelled.GetProperty("order").GetProperty("status").GetString());

            Assert.Equal(10, await AvailableStampsAsync(_f, user.Id));
            var redemptions = await (await c.GetAsync("/api/loyalty/redemptions"))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.Empty(redemptions.EnumerateArray());
            using var scope = _f.Services.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(0, await db.LoyaltyRedemptions.CountAsync(r => r.UserId == user.Id));
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        }
    }

    // --- US-904: cancelamento remove selo ganho pelo pedido (caminho defensivo) ---

    [Fact]
    public async Task Cancelamento_remove_selo_ganho_pelo_pedido()
    {
        var (c, user) = await CustomerClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"]);
        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
        res.EnsureSuccessStatusCode();
        var order = await res.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = Guid.Parse(order.GetProperty("orderId").GetString()!);

        // Selo inserido direto no banco (estado que não deveria existir:
        // selos só nascem em pedidos terminais, que não cancelam).
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.LoyaltyStamps.Add(new LoyaltyStamp
            {
                UserId = user.Id,
                OrderId = orderId,
                EarnedAt = DateTimeOffset.UtcNow,
                Source = "order_completed",
            });
            await db.SaveChangesAsync();
        }

        var cancel = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        cancel.EnsureSuccessStatusCode();

        using var scope2 = _f.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db2.LoyaltyStamps.CountAsync(s => s.OrderId == orderId));
    }
}

/// <summary>
/// Testes do horário de funcionamento (S6, US-1004). Factory própria: os
/// testes pausam/alteram o horário da loja Centro e restauram em finally.
/// </summary>
public sealed class Sprint6StoreHoursTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint6StoreHoursTests(BffFactory f) => _f = f;

    private static async Task<(HttpClient Client, AccountTestHelpers.RegisteredUser User)> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return (c, user);
    }

    private static async Task<HttpClient> AdminClientAsync(BffFactory f, string role = "network_admin", string? storeId = null)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        await AccountTestHelpers.PromoteAsync(f, user.Id, role, storeId);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task AddPizzaAsync(HttpClient c, string flavor = "margherita", string storeId = "centro")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId,
            kind = "pizza",
            flavorIds = new[] { flavor },
            size = "M",
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<(HttpResponseMessage Res, JsonElement Body)> CreateOrderAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/orders", body);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (res, json);
    }

    private static TimeZoneInfo SaoPauloZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.CreateCustomTimeZone(
                "America/Sao_Paulo", TimeSpan.FromHours(-3), "America/Sao_Paulo", "America/Sao_Paulo");
        }
    }

    [Fact]
    public async Task Horas_admin_atualiza_e_cliente_recebe_403()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var otherStoreAdmin = await AdminClientAsync(_f, "store_admin", "jardins");

        var denied = await c.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = true });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var wrongStore = await otherStoreAdmin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = true });
        Assert.Equal(HttpStatusCode.Forbidden, wrongStore.StatusCode);

        var badDay = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours",
            new { hoursJson = "{\"7\":{\"open\":\"18:00\",\"close\":\"23:00\"}}" });
        Assert.Equal(HttpStatusCode.BadRequest, badDay.StatusCode);
        Assert.Equal("invalid_hours",
            (await badDay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var badRange = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours",
            new { hoursJson = "{\"1\":{\"open\":\"23:00\",\"close\":\"18:00\"}}" });
        Assert.Equal(HttpStatusCode.BadRequest, badRange.StatusCode);
        Assert.Equal("invalid_hours",
            (await badRange.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var missing = await admin.PutAsJsonAsync("/api/admin/stores/inexistente/hours", new { isPaused = true });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

        try
        {
            var paused = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = true });
            paused.EnsureSuccessStatusCode();
            var body = await paused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(body.GetProperty("isPaused").GetBoolean());
            Assert.False(body.GetProperty("openNow").GetBoolean());
            Assert.Equal("Aberta", body.GetProperty("status").GetString()); // status segue IsOpen
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = false });
        }
    }

    [Fact]
    public async Task Horas_json_janela_de_hoje_abre_e_outro_dia_fecha()
    {
        var admin = await AdminClientAsync(_f);
        var nowSp = TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, SaoPauloZone());
        var today = (int)nowSp.DayOfWeek;
        var tomorrow = (today + 1) % 7;
        var h = nowSp.Hour;
        var openH = h == 0 ? 0 : h - 1;
        var closeH = h >= 22 ? 23 : h + 2;
        var closeM = h >= 22 ? 59 : 0;
        var todayJson = $"{{\"{today}\":{{\"open\":\"{openH:00}:00\",\"close\":\"{closeH:00}:{closeM:00}\"}}}}";
        var otherDayJson = $"{{\"{tomorrow}\":{{\"open\":\"18:00\",\"close\":\"23:00\"}}}}";
        try
        {
            var open = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { hoursJson = todayJson });
            open.EnsureSuccessStatusCode();
            var openBody = await open.Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(openBody.GetProperty("openNow").GetBoolean());
            Assert.Equal(todayJson, openBody.GetProperty("hoursJson").GetString());

            var closed = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { hoursJson = otherDayJson });
            closed.EnsureSuccessStatusCode();
            var closedBody = await closed.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(closedBody.GetProperty("openNow").GetBoolean());
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { hoursJson = "" });
        }
    }

    /// <summary>
    /// Integração front↔BFF (US-1004): o front envia o PUT com hoursText e
    /// hoursJson como OBJETO com chaves por nome — o BFF normaliza p/ o
    /// formato canônico e o GET devolve o mesmo horário no formato por nome.
    /// </summary>
    [Fact]
    public async Task Horas_put_formato_do_front_e_get_devolve_nomes()
    {
        var admin = await AdminClientAsync(_f);
        try
        {
            var res = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new
            {
                isOpen = true,
                isPaused = false,
                hoursText = "Ter–Dom, 18h às 23h",
                hoursJson = new Dictionary<string, object?>
                {
                    ["domingo"] = null,
                    ["segunda"] = new { open = "18:00", close = "23:00" },
                    ["terca"] = new { open = "18:00", close = "23:00" },
                    ["quarta"] = new { open = "18:00", close = "23:00" },
                    ["quinta"] = new { open = "18:00", close = "23:00" },
                    ["sexta"] = new { open = "18:00", close = "23:00" },
                    ["sabado"] = new { open = "18:00", close = "23:00" },
                },
            });
            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("Ter–Dom, 18h às 23h", body.GetProperty("hours").GetString());
            Assert.Equal(
                "{\"1\":{\"open\":\"18:00\",\"close\":\"23:00\"},\"2\":{\"open\":\"18:00\",\"close\":\"23:00\"},\"3\":{\"open\":\"18:00\",\"close\":\"23:00\"},\"4\":{\"open\":\"18:00\",\"close\":\"23:00\"},\"5\":{\"open\":\"18:00\",\"close\":\"23:00\"},\"6\":{\"open\":\"18:00\",\"close\":\"23:00\"}}",
                body.GetProperty("hoursJson").GetString());

            var get = await admin.GetAsync("/api/admin/stores/centro/hours");
            get.EnsureSuccessStatusCode();
            var getBody = await get.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("centro", getBody.GetProperty("storeId").GetString());
            Assert.True(getBody.GetProperty("isOpen").GetBoolean());
            Assert.False(getBody.GetProperty("isPaused").GetBoolean());
            Assert.Equal("Ter–Dom, 18h às 23h", getBody.GetProperty("hoursText").GetString());
            Assert.Equal(JsonValueKind.Null, getBody.GetProperty("hoursJson").GetProperty("domingo").ValueKind);
            Assert.Equal("18:00", getBody.GetProperty("hoursJson").GetProperty("segunda").GetProperty("open").GetString());
            Assert.Equal("23:00", getBody.GetProperty("hoursJson").GetProperty("sabado").GetProperty("close").GetString());

            var badDay = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new
            {
                hoursJson = new Dictionary<string, object?> { ["feriado"] = new { open = "18:00", close = "23:00" } },
            });
            Assert.Equal(HttpStatusCode.BadRequest, badDay.StatusCode);
            Assert.Equal("invalid_hours",
                (await badDay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

            var missing = await admin.GetAsync("/api/admin/stores/inexistente/hours");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { hoursJson = "" });
        }
    }

    [Fact]
    public async Task Loja_fechada_bloqueia_checkout()
    {
        var (c, _) = await CustomerClientAsync(_f);
        await AddPizzaAsync(c, storeId: "jardins");
        var preview = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Contains("store_closed", preview.GetProperty("blocked").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()));
        Assert.False(preview.GetProperty("canCheckout").GetBoolean());

        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("store_closed", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Loja_pausada_bloqueia_checkout()
    {
        var (c, _) = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        try
        {
            var paused = await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = true });
            paused.EnsureSuccessStatusCode();
            await AddPizzaAsync(c);
            var preview = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
            Assert.Contains("store_closed", preview.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
            var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
            Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
            Assert.Equal("store_closed", body.GetProperty("error").GetString());
        }
        finally
        {
            await admin.PutAsJsonAsync("/api/admin/stores/centro/hours", new { isPaused = false });
        }
    }

    [Fact]
    public async Task Lojas_listam_open_now_queue_e_peak()
    {
        var anon = _f.CreateClient();
        var stores = await (await anon.GetAsync("/api/stores")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, stores.GetArrayLength());
        var centro = stores.EnumerateArray().First(s => s.GetProperty("id").GetString() == "centro");
        Assert.False(centro.GetProperty("isPaused").GetBoolean());
        Assert.Equal(JsonValueKind.Null, centro.GetProperty("hoursJson").ValueKind);
        Assert.True(centro.GetProperty("openNow").GetBoolean());
        Assert.Equal(0, centro.GetProperty("queueLength").GetInt32());
        Assert.False(centro.GetProperty("peak").GetBoolean());
        var jardins = stores.EnumerateArray().First(s => s.GetProperty("id").GetString() == "jardins");
        Assert.False(jardins.GetProperty("openNow").GetBoolean());
        Assert.Equal("Fechada", jardins.GetProperty("status").GetString());
    }
}

/// <summary>
/// Teste do ETA de pico (S6, US-1004). Factory própria: a fila de 5 pedidos
/// confirmados contamina o ETA de qualquer outro teste da mesma factory.
/// </summary>
public sealed class Sprint6PeakTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint6PeakTests(BffFactory f) => _f = f;

    private static async Task<HttpClient> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task AddPizzaAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua das Flores, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = -23.5505,
            longitude = -46.6333,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Fila_5_pedidos_soma_15_min_no_eta()
    {
        var c = await CustomerClientAsync(_f);
        for (var i = 0; i < 5; i++)
        {
            await AddPizzaAsync(c);
            var res = await c.PostAsJsonAsync("/api/checkout/orders",
                new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
            res.EnsureSuccessStatusCode();
        }

        var store = await (await _f.CreateClient().GetAsync("/api/stores/centro"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, store.GetProperty("queueLength").GetInt32());
        Assert.True(store.GetProperty("peak").GetBoolean());

        var addressId = await CreateAddressAsync(c);
        await AddPizzaAsync(c);
        var delivery = await PreviewAsync(c, new { fulfillment = "delivery", addressId, paymentMethod = "pix" });
        Assert.Equal(65, delivery.GetProperty("etaMinutes").GetInt32());
        Assert.Equal("55–75 min", delivery.GetProperty("etaLabel").GetString());

        var clear = await c.DeleteAsync("/api/cart");
        Assert.Equal(HttpStatusCode.NoContent, clear.StatusCode);
        await AddPizzaAsync(c);
        var pickup = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(40, pickup.GetProperty("etaMinutes").GetInt32());
        Assert.Equal("40 min", pickup.GetProperty("etaLabel").GetString());
    }
}

/// <summary>
/// Testes dos relatórios da rede (S6, US-1005). Cada teste cria sua própria
/// BffFactory (banco InMemory isolado): os relatórios agregam por período e
/// os testes da classe criam pedidos na mesma loja, então compartilhar o
/// banco vazava pedidos de um teste p/ a janela de ±1 min do outro
/// (CI run #8: 3 próprios + 1 vazado = 4). A janela from/to sozinha não
/// isola — a ordem de execução dos testes não é garantida.
/// </summary>
public sealed class Sprint6ReportsTests
{

    private static string Iso(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "Z";

    private static async Task<(HttpClient Client, AccountTestHelpers.RegisteredUser User)> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return (c, user);
    }

    private static async Task<HttpClient> AdminClientAsync(BffFactory f, string role = "network_admin", string? storeId = null)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        await AccountTestHelpers.PromoteAsync(f, user.Id, role, storeId);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task AddPizzaAsync(HttpClient c, string flavor)
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { flavor },
            size = "M",
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua das Flores, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = -23.5505,
            longitude = -46.6333,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task KdsAcceptAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/accept", new { });
        res.EnsureSuccessStatusCode();
    }

    private static async Task KdsAdvanceAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/advance", new { });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> CompletePickupAsync(HttpClient c, HttpClient admin, string flavor)
    {
        await AddPizzaAsync(c, flavor);
        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
        res.EnsureSuccessStatusCode();
        var order = await res.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var code = detail.GetProperty("pickupCode").GetString()!;
        var done = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
        done.EnsureSuccessStatusCode();
        return order;
    }

    private static async Task<JsonElement> CompleteDeliveryAsync(HttpClient c, HttpClient admin, Guid addressId, string flavor)
    {
        await AddPizzaAsync(c, flavor);
        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "delivery", addressId, paymentMethod = "cash_on_delivery" });
        res.EnsureSuccessStatusCode();
        var order = await res.Content.ReadFromJsonAsync<JsonElement>();
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // ready + dispatch
        await KdsAdvanceAsync(admin, orderId); // out_for_delivery
        var delivered = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "code", proofDetail = "1234" });
        delivered.EnsureSuccessStatusCode();
        return order;
    }

    [Fact]
    public async Task Relatorios_vendas_e_resumo()
    {
        using var f = new BffFactory();
        var (c, _) = await CustomerClientAsync(f);
        var admin = await AdminClientAsync(f);
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        var addressId = await CreateAddressAsync(c);

        var o1 = await CompletePickupAsync(c, admin, "margherita"); // 49,90
        await CompletePickupAsync(c, admin, "calabresa"); // 54,90
        await CompleteDeliveryAsync(c, admin, addressId, "chocolate-morango"); // 59,90 + 5,00
        // Cancelado: NÃO entra em contagens nem receita.
        await AddPizzaAsync(c, "margherita");
        var cancelledRes = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
        cancelledRes.EnsureSuccessStatusCode();
        var cancelled = await cancelledRes.Content.ReadFromJsonAsync<JsonElement>();
        var cancel = await c.PostAsJsonAsync(
            $"/api/orders/{cancelled.GetProperty("orderId").GetString()}/cancel", new { });
        cancel.EnsureSuccessStatusCode();

        var after = DateTimeOffset.UtcNow.AddMinutes(1);
        var from = Iso(before);
        var to = Iso(after);
        var expectedDate = DateTimeOffset.Parse(o1.GetProperty("createdAt").GetString()!)
            .UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var expectedHour = DateTimeOffset.Parse(o1.GetProperty("createdAt").GetString()!).UtcDateTime.Hour;

        var sales = await (await admin.GetAsync($"/api/admin/reports/sales?storeId=centro&from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var byDay = sales.GetProperty("byDay").EnumerateArray().ToList();
        Assert.Single(byDay);
        Assert.Equal(expectedDate, byDay[0].GetProperty("date").GetString());
        Assert.Equal(3, byDay[0].GetProperty("orders").GetInt32());
        Assert.Equal(169.70m, byDay[0].GetProperty("revenue").GetDecimal());

        var byFlavor = sales.GetProperty("byFlavor").EnumerateArray().ToList();
        Assert.Equal(3, byFlavor.Count);
        var margherita = byFlavor.First(f => f.GetProperty("flavor").GetString() == "Margherita");
        Assert.Equal(1, margherita.GetProperty("orders").GetInt32());
        Assert.Equal(49.90m, margherita.GetProperty("revenue").GetDecimal());
        var calabresa = byFlavor.First(f => f.GetProperty("flavor").GetString() == "Calabresa");
        Assert.Equal(1, calabresa.GetProperty("orders").GetInt32());
        Assert.Equal(54.90m, calabresa.GetProperty("revenue").GetDecimal());
        var chocolate = byFlavor.First(f => f.GetProperty("flavor").GetString() == "Chocolate com Morango");
        Assert.Equal(1, chocolate.GetProperty("orders").GetInt32());
        Assert.Equal(59.90m, chocolate.GetProperty("revenue").GetDecimal());

        var byHour = sales.GetProperty("byHour").EnumerateArray().ToList();
        Assert.Single(byHour);
        Assert.Equal(expectedHour, byHour[0].GetProperty("hour").GetInt32());
        Assert.Equal(3, byHour[0].GetProperty("orders").GetInt32());

        var byStore = sales.GetProperty("byStore").EnumerateArray().ToList();
        Assert.Single(byStore);
        Assert.Equal("centro", byStore[0].GetProperty("storeId").GetString());
        Assert.Equal(3, byStore[0].GetProperty("orders").GetInt32());
        Assert.Equal(169.70m, byStore[0].GetProperty("revenue").GetDecimal());

        var summary = await (await admin.GetAsync($"/api/admin/reports/summary?storeId=centro&from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, summary.GetProperty("orders").GetInt32());
        Assert.Equal(169.70m, summary.GetProperty("revenue").GetDecimal());
        Assert.Equal(56.57m, summary.GetProperty("averageTicket").GetDecimal());
        Assert.NotEqual(JsonValueKind.Null, summary.GetProperty("avgPrepMinutes").ValueKind);
        Assert.True(summary.GetProperty("avgPrepMinutes").GetDouble() >= 0);
        Assert.NotEqual(JsonValueKind.Null, summary.GetProperty("avgDeliveryMinutes").ValueKind);
        Assert.True(summary.GetProperty("avgDeliveryMinutes").GetDouble() >= 0);
        Assert.NotEqual(JsonValueKind.Null, summary.GetProperty("period").GetProperty("from").ValueKind);
        Assert.NotEqual(JsonValueKind.Null, summary.GetProperty("period").GetProperty("to").ValueKind);
    }

    [Fact]
    public async Task Relatorios_sem_dados_medias_null()
    {
        using var f = new BffFactory();
        var admin = await AdminClientAsync(f);
        var from = Iso(DateTimeOffset.UtcNow.AddDays(1));
        var to = Iso(DateTimeOffset.UtcNow.AddDays(2));

        var sales = await (await admin.GetAsync($"/api/admin/reports/sales?from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(sales.GetProperty("byDay").EnumerateArray());
        Assert.Empty(sales.GetProperty("byFlavor").EnumerateArray());
        Assert.Empty(sales.GetProperty("byHour").EnumerateArray());
        Assert.Empty(sales.GetProperty("byStore").EnumerateArray());

        var summary = await (await admin.GetAsync($"/api/admin/reports/summary?from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, summary.GetProperty("orders").GetInt32());
        Assert.Equal(0m, summary.GetProperty("revenue").GetDecimal());
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("averageTicket").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("avgPrepMinutes").ValueKind);
        Assert.Equal(JsonValueKind.Null, summary.GetProperty("avgDeliveryMinutes").ValueKind);
    }

    [Fact]
    public async Task Relatorios_escopo_store_admin_e_cliente_403()
    {
        using var f = new BffFactory();
        var (c, _) = await CustomerClientAsync(f);
        var admin = await AdminClientAsync(f);
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);
        await CompletePickupAsync(c, admin, "margherita");
        var after = DateTimeOffset.UtcNow.AddMinutes(1);
        var from = Iso(before);
        var to = Iso(after);

        // Cliente não acessa relatórios.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await c.GetAsync("/api/admin/reports/sales")).StatusCode);

        // Network admin: loja informada.
        var net = await (await admin.GetAsync($"/api/admin/reports/sales?storeId=centro&from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, net.GetProperty("byDay")[0].GetProperty("orders").GetInt32());

        // Store admin de jardins: storeId=centro é IGNORADO (forçado a jardins → vazio).
        var jardinsAdmin = await AdminClientAsync(f, "store_admin", "jardins");
        var forced = await (await jardinsAdmin.GetAsync($"/api/admin/reports/sales?storeId=centro&from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(forced.GetProperty("byDay").EnumerateArray());

        // Store admin de centro: storeId=jardins é IGNORADO (forçado a centro → vê o pedido).
        var centroAdmin = await AdminClientAsync(f, "store_admin", "centro");
        var forced2 = await (await centroAdmin.GetAsync($"/api/admin/reports/sales?storeId=jardins&from={from}&to={to}"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, forced2.GetProperty("byDay")[0].GetProperty("orders").GetInt32());

        // Loja inexistente (network admin) → 404.
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.GetAsync("/api/admin/reports/sales?storeId=inexistente")).StatusCode);

        // Data inválida → 400 invalid_date_range.
        var badDate = await admin.GetAsync("/api/admin/reports/sales?from=nao-e-data");
        Assert.Equal(HttpStatusCode.BadRequest, badDate.StatusCode);
        Assert.Equal("invalid_date_range",
            (await badDate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }
}

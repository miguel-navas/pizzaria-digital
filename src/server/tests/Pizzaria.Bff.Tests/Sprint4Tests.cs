using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Tests;

/// <summary>
/// Testes de integração da Sprint S4 (US-505/US-601/US-602/US-603/US-1001/
/// US-1002/US-1003): cancelamento com estorno, zonas de entrega, parceiro de
/// entrega, retirada no balcão, KDS, admin de cardápio/preços/promoções e
/// papéis. Validados contra o FakeMercadoPagoClient e o FakeDeliveryPartner
/// (sem credenciais reais, sem parceiro real, sem impressora real).
/// NÃO valida Postgres real nem a API real do Mercado Pago.
/// </summary>
public sealed class Sprint4Tests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint4Tests(BffFactory f) => _f = f;

    private const string WebhookSecret = "dev-only-webhook-secret-change-me";

    private static async Task<HttpClient> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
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

    private static async Task<Guid> CreateAddressAsync(HttpClient c, double lat = -23.5505, double lng = -46.6333)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua das Flores, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = lat,
            longitude = lng,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task<(HttpResponseMessage Res, JsonElement Body)> CreateOrderAsync(
        HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/orders", body);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        return (res, json);
    }

    /// <summary>Pedido confirmado, pago em dinheiro na entrega/retirada (sem Mercado Pago).</summary>
    private static async Task<JsonElement> CreateCashOrderAsync(HttpClient c, string fulfillment, Guid? addressId = null)
    {
        await AddPizzaAsync(c);
        var body = fulfillment == "delivery"
            ? new { fulfillment, addressId, paymentMethod = "cash_on_delivery" } as object
            : new { fulfillment, paymentMethod = "cash_on_delivery" } as object;
        var (res, json) = await CreateOrderAsync(c, body);
        res.EnsureSuccessStatusCode();
        Assert.Equal("confirmed", json.GetProperty("status").GetString());
        return json;
    }

    private static string Sign(string dataId, string ts, string requestId = "test-request-id")
    {
        var manifest = $"id:{dataId};request-id:{requestId};ts:{ts};";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(WebhookSecret), Encoding.UTF8.GetBytes(manifest));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task ConfirmPixViaWebhookAsync(HttpClient c, string paymentId)
    {
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/mercadopago/webhook");
        req.Headers.Add("x-signature", $"ts={ts},v1={Sign(paymentId, ts)}");
        req.Headers.Add("x-request-id", "test-request-id");
        req.Content = JsonContent.Create(new { action = "payment.updated", type = "payment", data = new { id = paymentId } });
        var res = await c.SendAsync(req);
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("confirmed", json.GetProperty("status").GetString());
    }

    private static async Task<JsonElement> KdsAdvanceAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/advance", new { });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task KdsAcceptAsync(HttpClient admin, string orderId)
    {
        var res = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/accept", new { });
        res.EnsureSuccessStatusCode();
    }

    // --- US-505: cancelamento com estorno ---

    [Fact]
    public async Task Cancel_pix_nao_pago_vira_cancelled_sem_estorno_e_publica_OrderCancelled()
    {
        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal("awaiting_payment", body.GetProperty("status").GetString());
        var orderId = body.GetProperty("orderId").GetString()!;

        var res = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Desisti" });
        res.EnsureSuccessStatusCode();
        var cancelled = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", cancelled.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("refund").ValueKind);

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0, await db.Refunds.CountAsync(r => r.OrderId == Guid.Parse(orderId)));
        Assert.NotNull(await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "OrderCancelled" && m.Payload.Contains(orderId)));
    }

    [Fact]
    public async Task Cancel_pedido_pago_confirmed_estorna_e_vira_refunded()
    {
        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;
        var paymentId = body.GetProperty("payment").GetProperty("paymentId").GetString()!;
        await ConfirmPixViaWebhookAsync(c, paymentId);
        var total = body.GetProperty("total").GetDecimal();

        var res = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Errei o pedido" });
        res.EnsureSuccessStatusCode();
        var cancelled = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("refunded", cancelled.GetProperty("order").GetProperty("status").GetString());
        var refund = cancelled.GetProperty("refund");
        Assert.Equal("pix", refund.GetProperty("method").GetString());
        Assert.Equal(total, refund.GetProperty("amount").GetDecimal());
        Assert.Equal("approved", refund.GetProperty("status").GetString());
        Assert.StartsWith("fake-refund-", refund.GetProperty("providerRefundId").GetString());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Refunds.FirstOrDefaultAsync(r => r.OrderId == Guid.Parse(orderId));
        Assert.NotNull(row);
        Assert.Equal("approved", row!.Status);
    }

    [Fact]
    public async Task Cancel_dinheiro_confirmed_vira_cancelled_sem_estorno()
    {
        var c = await CustomerClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;

        var res = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        res.EnsureSuccessStatusCode();
        var cancelled = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", cancelled.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, cancelled.GetProperty("refund").ValueKind);
    }

    [Fact]
    public async Task Cancel_preparing_cliente_403_admin_cancela()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId); // confirmed → preparing

        var mine = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        Assert.Equal(HttpStatusCode.Forbidden, mine.StatusCode);

        var byAdmin = await admin.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Cozinha sem o sabor" });
        byAdmin.EnsureSuccessStatusCode();
        var cancelled = await byAdmin.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", cancelled.GetProperty("order").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_ready_exige_justificativa_do_admin()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // preparing → ready

        var mine = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Desisti" });
        Assert.Equal(HttpStatusCode.Forbidden, mine.StatusCode);

        var noReason = await admin.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noReason.StatusCode);
        var noReasonBody = await noReason.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancellation_reason_required", noReasonBody.GetProperty("error").GetString());

        var ok = await admin.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { reason = "Cliente pediu para cancelar" });
        ok.EnsureSuccessStatusCode();
        var cancelled = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", cancelled.GetProperty("order").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_pedido_ja_cancelado_400_e_de_outro_usuario_404()
    {
        var c = await CustomerClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;
        var first = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        first.EnsureSuccessStatusCode();

        var second = await c.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        var body = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("order_not_cancellable", body.GetProperty("error").GetString());

        var other = await CustomerClientAsync(_f);
        var foreign = await other.PostAsJsonAsync($"/api/orders/{orderId}/cancel", new { });
        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
    }

    // --- US-601: zonas de entrega ---

    [Fact]
    public async Task Zonas_publicas_listam_seed_5_e_8_reais()
    {
        var c = _f.CreateClient();
        var zones = await (await c.GetAsync("/api/stores/centro/delivery-zones"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, zones.GetArrayLength());
        Assert.Equal(0.0, zones[0].GetProperty("minKm").GetDouble());
        Assert.Equal(3.0, zones[0].GetProperty("maxKm").GetDouble());
        Assert.Equal(5.00m, zones[0].GetProperty("fee").GetDecimal());
        Assert.Equal(8.00m, zones[1].GetProperty("fee").GetDecimal());
    }

    [Fact]
    public async Task Preview_fora_da_area_continua_bloqueado_pelas_zonas()
    {
        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var addressId = await CreateAddressAsync(c, lat: -23.6500, lng: -46.7500); // ~16 km
        var preview = await c.PostAsJsonAsync("/api/checkout/preview",
            new { fulfillment = "delivery", addressId, paymentMethod = "pix" });
        preview.EnsureSuccessStatusCode();
        var p = await preview.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("out_of_delivery_area", p.GetProperty("blocked").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());
    }

    // --- US-602: parceiro de entrega ---

    [Fact]
    public async Task Dispatch_acionado_ao_ficar_ready_e_consultavel_pelo_dono()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;

        // Antes de ficar ready, não há acionamento.
        var before = await c.GetAsync($"/api/orders/{orderId}/delivery");
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);

        await KdsAcceptAsync(admin, orderId);
        var advanced = await KdsAdvanceAsync(admin, orderId);
        Assert.Equal("ready", advanced.GetProperty("order").GetProperty("status").GetString());
        var dispatch = advanced.GetProperty("dispatch");
        Assert.Equal("EntregaFake", dispatch.GetProperty("partner").GetString());
        Assert.StartsWith("FAKE-", dispatch.GetProperty("trackingCode").GetString());
        Assert.Equal("dispatched", dispatch.GetProperty("status").GetString());

        var after = await c.GetAsync($"/api/orders/{orderId}/delivery");
        after.EnsureSuccessStatusCode();
        var got = await after.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(dispatch.GetProperty("trackingCode").GetString(), got.GetProperty("trackingCode").GetString());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var row = await db.Dispatches.FirstOrDefaultAsync(d => d.OrderId == Guid.Parse(orderId));
        Assert.NotNull(row);
        Assert.Equal("dispatched", row!.Status);
        Assert.NotNull(await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "DeliveryDispatched" && m.Payload.Contains(orderId)));
    }

    // --- US-603: retirada no balcão ---

    [Fact]
    public async Task Pickup_codigo_4_digitos_no_detalhe_e_confirmacao_valida_codigo()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;

        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var code = detail.GetProperty("pickupCode").GetString();
        Assert.NotNull(code);
        Assert.Matches(@"^\d{4}$", code);

        // A lista de pedidos NÃO expõe o código.
        var list = await c.GetFromJsonAsync<JsonElement>("/api/orders");
        Assert.Single(list.EnumerateArray());
        Assert.False(list[0].TryGetProperty("pickupCode", out _));

        // Outro usuário não vê o pedido (404), logo não vê o código.
        var other = await CustomerClientAsync(_f);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orders/{orderId}")).StatusCode);

        // Antes de ready, confirmar a retirada é inválido.
        var early = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);

        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // preparing → ready

        var wrong = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code = "0000" });
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        var wrongBody = await wrong.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_pickup_code", wrongBody.GetProperty("error").GetString());

        var ok = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
        ok.EnsureSuccessStatusCode();
        var picked = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("picked_up", picked.GetProperty("status").GetString());
    }

    // --- US-1001: KDS ---

    [Fact]
    public async Task Kds_fila_ordenada_accept_e_reject()
    {
        var c1 = await CustomerClientAsync(_f);
        var c2 = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var o1 = await CreateCashOrderAsync(c1, "pickup");
        var o2 = await CreateCashOrderAsync(c2, "pickup");
        var n1 = o1.GetProperty("number").GetString()!;
        var n2 = o2.GetProperty("number").GetString()!;

        var queueRes = await admin.GetAsync("/api/stores/centro/kds/queue");
        queueRes.EnsureSuccessStatusCode();
        var queue = await queueRes.Content.ReadFromJsonAsync<JsonElement>();
        var numbers = queue.EnumerateArray().Select(q => q.GetProperty("number").GetString()).ToList();
        Assert.Contains(n1, numbers);
        Assert.Contains(n2, numbers);
        Assert.True(numbers.IndexOf(n1) < numbers.IndexOf(n2)); // mais antiga primeiro
        var first = queue.EnumerateArray().First(q => q.GetProperty("number").GetString() == n1);
        Assert.Equal("confirmed", first.GetProperty("status").GetString());
        Assert.True(first.GetProperty("elapsedMinutes").GetInt32() >= 0);
        Assert.Single(first.GetProperty("items").EnumerateArray());

        // Cliente comum não acessa o KDS.
        Assert.Equal(HttpStatusCode.Forbidden, (await c1.GetAsync("/api/stores/centro/kds/queue")).StatusCode);

        await KdsAcceptAsync(admin, o1.GetProperty("orderId").GetString()!);
        var reject = await admin.PostAsJsonAsync(
            $"/api/stores/centro/kds/orders/{o2.GetProperty("orderId").GetString()}/reject",
            new { reason = "Sem ingredientes" });
        reject.EnsureSuccessStatusCode();
        var rejected = await reject.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("cancelled", rejected.GetProperty("status").GetString());

        var queue2 = await (await admin.GetAsync("/api/stores/centro/kds/queue"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var numbers2 = queue2.EnumerateArray().Select(q => q.GetProperty("number").GetString()).ToList();
        Assert.Contains(n1, numbers2);
        Assert.DoesNotContain(n2, numbers2);
    }

    [Fact]
    public async Task Kds_reject_pedido_pago_estorna()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        await AddPizzaAsync(c);
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;
        await ConfirmPixViaWebhookAsync(c, body.GetProperty("payment").GetProperty("paymentId").GetString()!);

        var reject = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/reject",
            new { reason = "Cozinha fechou" });
        reject.EnsureSuccessStatusCode();
        var rejected = await reject.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("refunded", rejected.GetProperty("status").GetString());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.NotNull(await db.Refunds.FirstOrDefaultAsync(r => r.OrderId == Guid.Parse(orderId)));
    }

    [Fact]
    public async Task Kds_advance_de_confirmed_400_e_ticket_traz_comanda()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;

        var advance = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/advance", new { });
        Assert.Equal(HttpStatusCode.BadRequest, advance.StatusCode);

        var ticket = await admin.GetAsync($"/api/stores/centro/kds/orders/{orderId}/ticket");
        ticket.EnsureSuccessStatusCode();
        var t = await ticket.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(order.GetProperty("number").GetString(), t.GetProperty("number").GetString());
        Assert.Equal("pickup", t.GetProperty("fulfillment").GetString());
        Assert.Single(t.GetProperty("items").EnumerateArray());
        Assert.Equal(49.90m, t.GetProperty("total").GetDecimal());
        Assert.False(string.IsNullOrWhiteSpace(t.GetProperty("pickupCode").GetString()));
    }

    // --- US-1002: admin de cardápio/preços/promoções e papéis ---

    [Fact]
    public async Task Admin_menu_cliente_403_network_admin_cria_e_preco_aparece_no_menu_publico()
    {
        var customer = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);

        var denied = await customer.PostAsJsonAsync("/api/admin/stores/centro/menu", new
        {
            id = "quatro-queijos",
            name = "Quatro Queijos",
            description = "Quatro queijos.",
            price = 64.90m,
            category = "salgada",
        });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var created = await admin.PostAsJsonAsync("/api/admin/stores/centro/menu", new
        {
            id = "quatro-queijos",
            name = "Quatro Queijos",
            description = "Mussarela, gorgonzola, parmesão e catupiry.",
            price = 64.90m,
            category = "salgada",
            ingredients = new[] { "mussarela", "gorgonzola" },
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("quatro-queijos", item.GetProperty("id").GetString());
        Assert.Equal(64.90m, item.GetProperty("price").GetDecimal());

        // O cardápio público já reflete o novo item (sem republicar).
        var menu = await (await _f.CreateClient().GetAsync("/api/stores/centro/menu"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(menu.EnumerateArray(), i => i.GetProperty("id").GetString() == "quatro-queijos");
    }

    [Fact]
    public async Task Admin_store_admin_so_na_propria_loja()
    {
        var storeAdmin = await AdminClientAsync(_f, role: "store_admin", storeId: "centro");
        var ok = await storeAdmin.PostAsJsonAsync("/api/admin/stores/centro/menu", new
        {
            id = "do-centro",
            name = "Só Centro",
            description = "Item do centro.",
            price = 10.00m,
            category = "salgada",
        });
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);

        var other = await storeAdmin.PostAsJsonAsync("/api/admin/stores/jardins/menu", new
        {
            id = "do-jardins",
            name = "Só Jardins",
            description = "Item de jardins.",
            price = 10.00m,
            category = "salgada",
        });
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);

        var kdsOther = await storeAdmin.GetAsync("/api/stores/jardins/kds/queue");
        Assert.Equal(HttpStatusCode.Forbidden, kdsOther.StatusCode);
    }

    [Fact]
    public async Task Admin_promocao_crud_e_lista_publica_so_validas()
    {
        var admin = await AdminClientAsync(_f);
        var anon = _f.CreateClient();
        var now = DateTimeOffset.UtcNow;

        var bad = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions", new
        {
            name = "Impossível",
            discountType = "percent",
            discountValue = 150,
            validFrom = now,
            validTo = now.AddDays(1),
        });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var badBody = await bad.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_discount_value", badBody.GetProperty("error").GetString());

        var created = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions", new
        {
            name = "Terça 10%",
            description = "10% às terças.",
            discountType = "percent",
            discountValue = 10,
            validFrom = now.AddHours(-1),
            validTo = now.AddDays(7),
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var promo = await created.Content.ReadFromJsonAsync<JsonElement>();
        var promoId = promo.GetProperty("id").GetString()!;

        var pub = await (await anon.GetAsync("/api/stores/centro/promotions"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(pub.EnumerateArray(), p => p.GetProperty("id").GetString() == promoId);

        var deleted = await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var pub2 = await (await anon.GetAsync("/api/stores/centro/promotions"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(pub2.EnumerateArray(), p => p.GetProperty("id").GetString() == promoId);
    }

    [Fact]
    public async Task Admin_atribuicao_de_papel_so_network_admin()
    {
        var network = await AdminClientAsync(_f);
        var customer = await CustomerClientAsync(_f);
        var target = await AccountTestHelpers.RegisterAsync(_f.CreateClient());

        var denied = await customer.PostAsJsonAsync($"/api/admin/users/{target.Id}/role",
            new { role = "store_admin", storeId = "centro" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var noStore = await network.PostAsJsonAsync($"/api/admin/users/{target.Id}/role",
            new { role = "store_admin" });
        Assert.Equal(HttpStatusCode.BadRequest, noStore.StatusCode);

        var ok = await network.PostAsJsonAsync($"/api/admin/users/{target.Id}/role",
            new { role = "store_admin", storeId = "centro" });
        ok.EnsureSuccessStatusCode();
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("store_admin", body.GetProperty("role").GetString());
        Assert.Equal("centro", body.GetProperty("storeId").GetString());

        // O /me do usuário promovido já mostra o novo papel.
        var targetClient = _f.CreateClient();
        AccountTestHelpers.Authed(targetClient, target.Access);
        var me = await targetClient.GetFromJsonAsync<JsonElement>("/api/account/me");
        Assert.Equal("store_admin", me.GetProperty("role").GetString());
        Assert.Equal("centro", me.GetProperty("storeId").GetString());
    }

    [Fact]
    public async Task Me_de_cliente_novo_traz_role_customer()
    {
        var c = await CustomerClientAsync(_f);
        var me = await c.GetFromJsonAsync<JsonElement>("/api/account/me");
        Assert.Equal("customer", me.GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, me.GetProperty("storeId").ValueKind);
    }

    // --- US-1003: pausar em 1 clique ---

    [Fact]
    public async Task Toggle_pausa_em_1_clique_some_do_menu_e_volta()
    {
        var admin = await AdminClientAsync(_f);
        var anon = _f.CreateClient();
        try
        {
            var paused = await admin.PostAsJsonAsync("/api/stores/centro/menu/calabresa/toggle-availability", new { });
            paused.EnsureSuccessStatusCode();
            var item = await paused.Content.ReadFromJsonAsync<JsonElement>();
            Assert.False(item.GetProperty("available").GetBoolean());

            var menu = await (await anon.GetAsync("/api/stores/centro/menu"))
                .Content.ReadFromJsonAsync<JsonElement>();
            Assert.DoesNotContain(menu.EnumerateArray(), i => i.GetProperty("id").GetString() == "calabresa");

            // Cliente comum não pode usar o toggle.
            var customer = await CustomerClientAsync(_f);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await customer.PostAsJsonAsync("/api/stores/centro/menu/calabresa/toggle-availability", new { })).StatusCode);
        }
        finally
        {
            // Restaura p/ não contaminar os outros testes da classe.
            await admin.PostAsJsonAsync("/api/stores/centro/menu/calabresa/toggle-availability", new { });
        }
        var menuAgain = await (await anon.GetAsync("/api/stores/centro/menu"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(menuAgain.EnumerateArray(), i => i.GetProperty("id").GetString() == "calabresa");
    }
}

/// <summary>
/// Testes que MUTAM as zonas da loja (US-601): factory própria p/ não
/// contaminar os testes da classe principal.
/// </summary>
public sealed class Sprint4ZoneMutationTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint4ZoneMutationTests(BffFactory f) => _f = f;

    private static async Task<HttpClient> CustomerClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    private static async Task<HttpClient> AdminClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        await AccountTestHelpers.PromoteAsync(f, user.Id, "network_admin");
        AccountTestHelpers.Authed(c, user.Access);
        return c;
    }

    [Fact]
    public async Task Zona_nova_estende_area_e_preview_cobra_nova_taxa()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
            quantity = 1,
        });
        var addressId = await CreateAddressAsync(c, lat: -23.6225, lng: -46.6333); // ~8 km da loja centro

        // Antes: fora da área (limite 6 km).
        var before = await PreviewAsync(c, addressId);
        Assert.Contains("out_of_delivery_area", before.GetProperty("blocked").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()));

        var created = await admin.PostAsJsonAsync("/api/admin/stores/centro/delivery-zones", new
        {
            minKm = 6.0,
            maxKm = 10.0,
            fee = 12.00m,
            active = true,
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var after = await PreviewAsync(c, addressId);
        Assert.Equal(12.00m, after.GetProperty("deliveryFee").GetDecimal());
        Assert.True(after.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Zona_sobreposta_400_e_cliente_nao_cria_zona()
    {
        var admin = await AdminClientAsync(_f);
        var customer = await CustomerClientAsync(_f);

        var overlap = await admin.PostAsJsonAsync("/api/admin/stores/centro/delivery-zones", new
        {
            minKm = 2.0,
            maxKm = 4.0,
            fee = 7.00m,
            active = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, overlap.StatusCode);
        var overlapBody = await overlap.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("zone_overlap", overlapBody.GetProperty("error").GetString());

        var invalid = await admin.PostAsJsonAsync("/api/admin/stores/centro/delivery-zones", new
        {
            minKm = 5.0,
            maxKm = 5.0,
            fee = 7.00m,
            active = true,
        });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        var denied = await customer.PostAsJsonAsync("/api/admin/stores/centro/delivery-zones", new
        {
            minKm = 6.0,
            maxKm = 10.0,
            fee = 12.00m,
            active = true,
        });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
    }

    [Fact]
    public async Task Zona_desativada_nao_cobra_frete()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
            quantity = 1,
        });
        var addressId = await CreateAddressAsync(c, lat: -23.5910, lng: -46.6333); // ~4,5 km (zona 3–6)

        var before = await PreviewAsync(c, addressId);
        Assert.Equal(8.00m, before.GetProperty("deliveryFee").GetDecimal());

        // Desativa a zona 3–6 km (a segunda da lista pública).
        var zones = await (await admin.GetAsync("/api/admin/stores/centro/delivery-zones/"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var zoneId = zones[1].GetProperty("id").GetString()!;
        try
        {
            var updated = await admin.PutAsJsonAsync($"/api/admin/stores/centro/delivery-zones/{zoneId}",
                new { active = false });
            updated.EnsureSuccessStatusCode();

            var after = await PreviewAsync(c, addressId);
            Assert.Contains("out_of_delivery_area", after.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
        }
        finally
        {
            await admin.PutAsJsonAsync($"/api/admin/stores/centro/delivery-zones/{zoneId}",
                new { active = true });
        }
    }

    private static async Task<Guid> CreateAddressAsync(HttpClient c, double lat, double lng)
    {
        var res = await c.PostAsJsonAsync("/api/account/addresses", new
        {
            label = "Casa",
            street = "Rua Longe, 100",
            number = "100",
            city = "São Paulo",
            state = "SP",
            zipCode = "01000-000",
            latitude = lat,
            longitude = lng,
        });
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient c, Guid addressId)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview",
            new { fulfillment = "delivery", addressId, paymentMethod = "pix" });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }
}

/// <summary>
/// Teste que MUDA o preço do cardápio (US-1002): factory própria p/ não
/// contaminar os outros testes.
/// </summary>
public sealed class Sprint4PriceMutationTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint4PriceMutationTests(BffFactory f) => _f = f;

    [Fact]
    public async Task Admin_muda_preco_e_checkout_usa_novo_preco()
    {
        var adminClient = _f.CreateClient();
        var admin = await AccountTestHelpers.RegisterAsync(adminClient);
        await AccountTestHelpers.PromoteAsync(_f, admin.Id, "network_admin");
        AccountTestHelpers.Authed(adminClient, admin.Access);
        try
        {
            var updated = await adminClient.PutAsJsonAsync("/api/admin/stores/centro/menu/margherita",
                new { price = 59.90m });
            updated.EnsureSuccessStatusCode();
            var item = await updated.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(59.90m, item.GetProperty("price").GetDecimal());

            // Novo carrinho já usa o preço novo (servidor recalcula).
            var c = _f.CreateClient();
            var user = await AccountTestHelpers.RegisterAsync(c);
            AccountTestHelpers.Authed(c, user.Access);
            var add = await c.PostAsJsonAsync("/api/cart/items", new
            {
                storeId = "centro",
                kind = "pizza",
                flavorIds = new[] { "margherita" },
                size = "M",
                quantity = 1,
            });
            add.EnsureSuccessStatusCode();
            var preview = await c.PostAsJsonAsync("/api/checkout/preview",
                new { fulfillment = "pickup", paymentMethod = "pix" });
            preview.EnsureSuccessStatusCode();
            var p = await preview.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(59.90m, p.GetProperty("subtotal").GetDecimal());
        }
        finally
        {
            await adminClient.PutAsJsonAsync("/api/admin/stores/centro/menu/margherita",
                new { price = 49.90m });
        }
    }
}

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
/// Testes de integração da Sprint S5 (US-701/US-702/US-703/US-704):
/// linha do tempo, eventos do parceiro + prova de entrega, Web Push (dev)
/// e notificações transacionais (dev). Validados contra os fakes de dev
/// (sem envio real de push/e-mail/WhatsApp, sem parceiro real).
/// NÃO valida Postgres real nem o cliente SignalR (o hub é verificado pelo
/// negotiate + pelo evento de timeline; o broadcast ao grupo é coberto pelo
/// smoke do coordenador com cliente SignalR real).
/// </summary>
public sealed class Sprint5Tests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint5Tests(BffFactory f) => _f = f;

    private const string WebhookSecret = "dev-only-webhook-secret-change-me";

    private static async Task<HttpClient> CustomerClientAsync(BffFactory f, string? phone = null)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c, phone);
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

    private static async Task<JsonElement> GetTimelineAsync(HttpClient c, string orderId)
    {
        var res = await c.GetAsync($"/api/orders/{orderId}/timeline");
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    // --- US-701: linha do tempo ---

    [Fact]
    public async Task Timeline_registra_criacao_e_cada_mudanca_de_status_em_ordem()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;

        var t1 = await GetTimelineAsync(c, orderId);
        Assert.Equal(order.GetProperty("number").GetString(), t1.GetProperty("number").GetString());
        Assert.Equal("confirmed", t1.GetProperty("status").GetString());
        Assert.Equal("pickup", t1.GetProperty("fulfillment").GetString());
        Assert.Equal(25, t1.GetProperty("etaMinutes").GetInt32());
        Assert.Equal("25 min", t1.GetProperty("etaLabel").GetString());
        Assert.Equal(JsonValueKind.Null, t1.GetProperty("trackingCode").ValueKind);
        var events1 = t1.GetProperty("timeline").EnumerateArray().ToList();
        Assert.Single(events1);
        Assert.Equal("confirmed", events1[0].GetProperty("status").GetString());
        Assert.Equal("Pedido confirmado", events1[0].GetProperty("label").GetString());

        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // preparing → ready

        var t2 = await GetTimelineAsync(c, orderId);
        var events2 = t2.GetProperty("timeline").EnumerateArray()
            .Select(e => e.GetProperty("status").GetString()).ToList();
        Assert.Equal(["confirmed", "preparing", "ready"], events2);
        var labels = t2.GetProperty("timeline").EnumerateArray()
            .Select(e => e.GetProperty("label").GetString()).ToList();
        Assert.Equal(["Pedido confirmado", "Em preparo", "Pronto"], labels);

        // Outro usuário não vê a timeline (404).
        var other = await CustomerClientAsync(_f);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orders/{orderId}/timeline")).StatusCode);

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(3, await db.OrderEvents.CountAsync(e => e.OrderId == Guid.Parse(orderId)));
    }

    [Fact]
    public async Task Timeline_pix_aguardando_e_confirmado_via_webhook()
    {
        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;
        Assert.Equal("awaiting_payment", body.GetProperty("status").GetString());

        var t1 = await GetTimelineAsync(c, orderId);
        Assert.Single(t1.GetProperty("timeline").EnumerateArray());
        Assert.Equal("awaiting_payment", t1.GetProperty("timeline")[0].GetProperty("status").GetString());
        Assert.Equal("Pagamento pendente", t1.GetProperty("timeline")[0].GetProperty("label").GetString());

        await ConfirmPixViaWebhookAsync(c, body.GetProperty("payment").GetProperty("paymentId").GetString()!);

        var t2 = await GetTimelineAsync(c, orderId);
        Assert.Equal(["awaiting_payment", "confirmed"], t2.GetProperty("timeline").EnumerateArray()
            .Select(e => e.GetProperty("status").GetString()).ToList());
    }

    [Fact]
    public async Task Hub_negotiate_exige_auth_e_responde_200_com_jwt()
    {
        var anon = _f.CreateClient();
        var denied = await anon.PostAsync("/hubs/orders/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);

        var c = await CustomerClientAsync(_f);
        var ok = await c.PostAsync("/hubs/orders/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var body = await ok.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("connectionId", out _));
    }

    // --- US-702: eventos do parceiro + prova de entrega ---

    [Fact]
    public async Task DeliveryEvents_collected_e_delivered_com_prova_e_idempotencia()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;

        // Antes de ready: collected → 404 delivery_not_found.
        var early = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "collected" });
        Assert.Equal(HttpStatusCode.NotFound, early.StatusCode);

        await KdsAcceptAsync(admin, orderId);
        var advanced = await KdsAdvanceAsync(admin, orderId); // preparing → ready
        var tracking = advanced.GetProperty("dispatch").GetProperty("trackingCode").GetString()!;

        // Delivered antes de out_for_delivery → 400.
        var tooSoon = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "signature", proofDetail = "Maria" });
        Assert.Equal(HttpStatusCode.BadRequest, tooSoon.StatusCode);
        Assert.Equal("invalid_order_transition",
            (await tooSoon.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Collected: ready → out_for_delivery, dispatch in_transit.
        var collected = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "collected" });
        collected.EnsureSuccessStatusCode();
        var collectedBody = await collected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("out_for_delivery", collectedBody.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal("in_transit", collectedBody.GetProperty("dispatch").GetProperty("status").GetString());
        Assert.Single(collectedBody.GetProperty("events").EnumerateArray());
        Assert.Equal("collected", collectedBody.GetProperty("events")[0].GetProperty("event").GetString());

        // Collected repetido → 200 sem duplicar.
        var collectedAgain = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "collected" });
        collectedAgain.EnsureSuccessStatusCode();
        var againBody = await collectedAgain.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(againBody.GetProperty("events").EnumerateArray());

        // GET delivery passa a incluir eventos (e ainda sem prova).
        var delivery = await (await c.GetAsync($"/api/orders/{orderId}/delivery"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(tracking, delivery.GetProperty("trackingCode").GetString());
        Assert.Single(delivery.GetProperty("events").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, delivery.GetProperty("proofType").ValueKind);

        // Delivered com prova.
        var delivered = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "signature", proofDetail = "Maria Silva" });
        delivered.EnsureSuccessStatusCode();
        var deliveredBody = await delivered.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("delivered", deliveredBody.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal("delivered", deliveredBody.GetProperty("dispatch").GetProperty("status").GetString());
        Assert.Equal("signature", deliveredBody.GetProperty("dispatch").GetProperty("proofType").GetString());
        Assert.Equal("Maria Silva", deliveredBody.GetProperty("dispatch").GetProperty("proofDetail").GetString());
        Assert.False(string.IsNullOrWhiteSpace(deliveredBody.GetProperty("dispatch").GetProperty("deliveredAt").GetString()));
        Assert.Equal(2, deliveredBody.GetProperty("events").GetArrayLength());

        // Delivered repetido → 200 sem duplicar evento nem selo.
        var deliveredAgain = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "signature", proofDetail = "Maria Silva" });
        deliveredAgain.EnsureSuccessStatusCode();
        var again2 = await deliveredAgain.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("delivered", again2.GetProperty("order").GetProperty("status").GetString());
        Assert.Equal(2, again2.GetProperty("events").GetArrayLength());

        // Timeline inclui out_for_delivery e delivered; GET delivery mostra a prova.
        var timeline = await GetTimelineAsync(c, orderId);
        Assert.Contains("delivered", timeline.GetProperty("timeline").EnumerateArray()
            .Select(e => e.GetProperty("status").GetString()));
        Assert.Equal(tracking, timeline.GetProperty("trackingCode").GetString());
        var delivery2 = await (await c.GetAsync($"/api/orders/{orderId}/delivery"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("signature", delivery2.GetProperty("proofType").GetString());
        Assert.Equal(2, delivery2.GetProperty("events").GetArrayLength());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var oid = Guid.Parse(orderId);
        Assert.Equal(1, await db.DeliveryEvents.CountAsync(e => e.OrderId == oid && e.Event == "delivered"));
        Assert.Equal(1, await db.LoyaltyStamps.CountAsync(s => s.OrderId == oid));
        Assert.NotNull(await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "OrderDelivered" && m.Payload.Contains(orderId)));
        Assert.NotNull(await db.OutboxMessages.FirstOrDefaultAsync(m =>
            m.Type == "DeliveryCollected" && m.Payload.Contains(orderId)));
    }

    [Fact]
    public async Task DeliveryEvents_validacao_e_permissao()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // ready

        // Cliente comum não registra evento (403).
        var denied = await c.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "collected" });
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        // Evento inválido → 400.
        var badEvent = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "voando" });
        Assert.Equal(HttpStatusCode.BadRequest, badEvent.StatusCode);
        Assert.Equal("invalid_delivery_event",
            (await badEvent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Prova inválida → 400.
        var badProof = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "collected", proofType = "dna" });
        Assert.Equal(HttpStatusCode.BadRequest, badProof.StatusCode);
        Assert.Equal("invalid_proof_type",
            (await badProof.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        // Pedido de retirada não aceita evento de entrega.
        var pickup = await CreateCashOrderAsync(c, "pickup");
        var pickupId = pickup.GetProperty("orderId").GetString()!;
        var wrongFulfillment = await admin.PostAsJsonAsync($"/api/orders/{pickupId}/delivery/events", new { @event = "collected" });
        Assert.Equal(HttpStatusCode.BadRequest, wrongFulfillment.StatusCode);
        Assert.Equal("invalid_fulfillment",
            (await wrongFulfillment.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    // --- US-703: Web Push (dev) ---

    [Fact]
    public async Task Push_vapid_subscription_e_registro_no_out_for_delivery()
    {
        var anon = _f.CreateClient();
        var key = await (await anon.GetAsync("/api/push/vapid-public-key"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(string.IsNullOrWhiteSpace(key.GetProperty("publicKey").GetString()));

        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);

        var sub = await c.PostAsJsonAsync("/api/push/subscriptions", new
        {
            endpoint = "https://example.com/push/abc",
            p256dh = "p256dh-dev",
            auth = "auth-dev",
        });
        Assert.Equal(HttpStatusCode.Created, sub.StatusCode);

        // Reinscrever o mesmo endpoint atualiza (sem duplicar).
        var subAgain = await c.PostAsJsonAsync("/api/push/subscriptions", new
        {
            endpoint = "https://example.com/push/abc",
            p256dh = "p256dh-dev-2",
            auth = "auth-dev-2",
        });
        Assert.Equal(HttpStatusCode.Created, subAgain.StatusCode);

        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // ready
        await KdsAdvanceAsync(admin, orderId); // ready → out_for_delivery

        var deliveries = await (await c.GetAsync("/api/push/deliveries"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var outForDelivery = deliveries.EnumerateArray()
            .Where(d => d.GetProperty("status").GetString() == "out_for_delivery")
            .ToList();
        Assert.Single(outForDelivery);
        Assert.Equal(orderId, outForDelivery[0].GetProperty("orderId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(outForDelivery[0].GetProperty("title").GetString()));

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        // Reinscrever o mesmo endpoint atualiza, sem duplicar a subscription.
        Assert.Equal(1, await db.PushSubscriptions.CountAsync(s => s.Endpoint == "https://example.com/push/abc"));
        // O pedido gerou 2 registros: confirmed (criação) + out_for_delivery.
        Assert.Equal(2, await db.PushDeliveries.CountAsync(d => d.OrderId == Guid.Parse(orderId)));

        var deleted = await c.DeleteAsync(
            "/api/push/subscriptions?endpoint=" + Uri.EscapeDataString("https://example.com/push/abc"));
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        var deletedAgain = await c.DeleteAsync(
            "/api/push/subscriptions?endpoint=" + Uri.EscapeDataString("https://example.com/push/abc"));
        Assert.Equal(HttpStatusCode.NotFound, deletedAgain.StatusCode);
    }

    // --- US-704: e-mail e WhatsApp transacionais (dev) ---

    [Fact]
    public async Task Notifications_order_confirmed_e_pickup_ready_com_codigo()
    {
        var c = await CustomerClientAsync(_f, phone: "11999999999");
        var admin = await AdminClientAsync(_f);
        var me = await c.GetFromJsonAsync<JsonElement>("/api/account/me");
        var email = me.GetProperty("email").GetString()!;

        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;

        // Criação com pagamento na retirada → order_confirmed nos 2 canais.
        var n1 = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, n1.GetArrayLength());
        var mail = n1.EnumerateArray().First(l => l.GetProperty("channel").GetString() == "email");
        Assert.Equal("order_confirmed", mail.GetProperty("kind").GetString());
        Assert.Equal(email, mail.GetProperty("recipient").GetString());
        var wa = n1.EnumerateArray().First(l => l.GetProperty("channel").GetString() == "whatsapp");
        Assert.Equal("order_confirmed", wa.GetProperty("kind").GetString());
        Assert.Equal("11999999999", wa.GetProperty("recipient").GetString());

        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // ready → pickup_ready

        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var code = detail.GetProperty("pickupCode").GetString()!;
        var n2 = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var ready = n2.EnumerateArray()
            .Where(l => l.GetProperty("kind").GetString() == "pickup_ready").ToList();
        Assert.Equal(2, ready.Count);
        Assert.All(ready, l => Assert.Contains(code, l.GetProperty("content").GetString()));

        // Outro usuário não vê os logs (404).
        var other = await CustomerClientAsync(_f);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"/api/orders/{orderId}/notifications")).StatusCode);
    }

    [Fact]
    public async Task Notifications_whatsapp_sem_telefone_registra_skipped_e_out_for_delivery()
    {
        var c = await CustomerClientAsync(_f); // sem telefone
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;

        var n1 = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var wa = n1.EnumerateArray().First(l => l.GetProperty("channel").GetString() == "whatsapp");
        Assert.Equal("skipped_no_phone", wa.GetProperty("recipient").GetString());

        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // ready
        await KdsAdvanceAsync(admin, orderId); // out_for_delivery

        var n2 = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        var outLogs = n2.EnumerateArray()
            .Where(l => l.GetProperty("kind").GetString() == "out_for_delivery").ToList();
        Assert.Equal(2, outLogs.Count);
    }

    [Fact]
    public async Task Notifications_webhook_confirma_e_dispara_order_confirmed()
    {
        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;

        var before = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(before.EnumerateArray());

        await ConfirmPixViaWebhookAsync(c, body.GetProperty("payment").GetProperty("paymentId").GetString()!);

        var after = await (await c.GetAsync($"/api/orders/{orderId}/notifications"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, after.GetArrayLength());
        Assert.All(after.EnumerateArray(), l => Assert.Equal("order_confirmed", l.GetProperty("kind").GetString()));
    }
}

/// <summary>
/// Testes de promoção automática (S5, US-801): factory própria porque as
/// promoções criadas aqui mudariam os totais dos outros testes da classe
/// principal. Cada teste apaga a promoção criada (finally).
/// </summary>
public sealed class Sprint5PromotionTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint5PromotionTests(BffFactory f) => _f = f;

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

    private static int TodayWeekday() => (int)DateTimeOffset.UtcNow.DayOfWeek;

    private static async Task<string> CreatePromotionAsync(HttpClient admin, object body)
    {
        var res = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions", body);
        res.EnsureSuccessStatusCode();
        var promo = await res.Content.ReadFromJsonAsync<JsonElement>();
        return promo.GetProperty("id").GetString()!;
    }

    private static Task DeletePromotionAsync(HttpClient admin, string promoId) =>
        admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoId}");

    private static object PromoBody(string name, string discountType, decimal discountValue,
        string? weekdays = null, string? size = null, string? category = null) => new
        {
            name,
            discountType,
            discountValue,
            validFrom = DateTimeOffset.UtcNow.AddHours(-1),
            validTo = DateTimeOffset.UtcNow.AddDays(7),
            weekdays,
            size,
            category,
        };

    private static async Task AddPizzaAsync(HttpClient c, string[] flavors, string size = "M")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = flavors,
            size,
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task AddProductAsync(HttpClient c, string productId = "refrigerante-lata")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "product",
            productId,
            quantity = 1,
        });
        res.EnsureSuccessStatusCode();
    }

    private static async Task<JsonElement> PreviewAsync(HttpClient c)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview",
            new { fulfillment = "pickup", paymentMethod = "pix" });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Promocao_percent_aplica_no_preview_e_no_menu_com_preco_riscado()
    {
        var admin = await AdminClientAsync(_f);
        var promoId = await CreatePromotionAsync(admin,
            PromoBody("Terça 10%", "percent", 10, weekdays: TodayWeekday().ToString(), size: "M", category: "vegetariana"));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita"]); // vegetariana M, 49.90
            var p = await PreviewAsync(c);
            Assert.Equal(49.90m, p.GetProperty("subtotal").GetDecimal());
            Assert.Equal(4.99m, p.GetProperty("promotionDiscount").GetDecimal());
            Assert.Equal(0m, p.GetProperty("couponDiscount").GetDecimal());
            Assert.Equal(4.99m, p.GetProperty("discountTotal").GetDecimal());
            Assert.Equal(44.91m, p.GetProperty("total").GetDecimal());
            var discounts = p.GetProperty("discounts").EnumerateArray().ToList();
            Assert.Single(discounts);
            Assert.Equal("promotion", discounts[0].GetProperty("kind").GetString());
            Assert.Equal("Terça 10%", discounts[0].GetProperty("name").GetString());
            Assert.Equal(4.99m, discounts[0].GetProperty("amount").GetDecimal());

            var menu = await (await _f.CreateClient().GetAsync("/api/stores/centro/menu"))
                .Content.ReadFromJsonAsync<JsonElement>();
            var margherita = menu.EnumerateArray()
                .First(i => i.GetProperty("id").GetString() == "margherita");
            Assert.Equal(49.90m, margherita.GetProperty("originalPrice").GetDecimal());
            Assert.Equal(44.91m, margherita.GetProperty("promotionalPrice").GetDecimal());
            Assert.Equal("Terça 10%", margherita.GetProperty("promotionName").GetString());
            var calabresa = menu.EnumerateArray()
                .First(i => i.GetProperty("id").GetString() == "calabresa");
            Assert.Equal(JsonValueKind.Null, calabresa.GetProperty("promotionalPrice").ValueKind);
            Assert.Equal(JsonValueKind.Null, calabresa.GetProperty("promotionName").ValueKind);
        }
        finally
        {
            await DeletePromotionAsync(admin, promoId);
        }
    }

    [Fact]
    public async Task Promocao_melhor_desconto_vence_e_desempate_e_a_mais_antiga()
    {
        var admin = await AdminClientAsync(_f);
        var p10 = await CreatePromotionAsync(admin,
            PromoBody("Promo 10%", "percent", 10, weekdays: TodayWeekday().ToString()));
        var p20 = await CreatePromotionAsync(admin,
            PromoBody("Promo 20%", "percent", 20, weekdays: TodayWeekday().ToString()));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita"]);
            var p = await PreviewAsync(c);
            Assert.Equal(9.98m, p.GetProperty("promotionDiscount").GetDecimal());
            Assert.Equal(39.92m, p.GetProperty("total").GetDecimal());
            Assert.Equal("Promo 20%", p.GetProperty("discounts")[0].GetProperty("name").GetString());
        }
        finally
        {
            await DeletePromotionAsync(admin, p10);
            await DeletePromotionAsync(admin, p20);
        }
    }

    [Fact]
    public async Task Promocao_weekday_size_e_categoria_fora_nao_aplicam()
    {
        var admin = await AdminClientAsync(_f);
        var wrongDay = ((TodayWeekday() + 1) % 7).ToString();
        var pDay = await CreatePromotionAsync(admin,
            PromoBody("Outro dia", "percent", 50, weekdays: wrongDay));
        var pSize = await CreatePromotionAsync(admin,
            PromoBody("Só G", "percent", 50, weekdays: TodayWeekday().ToString(), size: "G"));
        var pCat = await CreatePromotionAsync(admin,
            PromoBody("Só doce", "percent", 50, weekdays: TodayWeekday().ToString(), category: "doce"));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita"]); // vegetariana M
            var p = await PreviewAsync(c);
            Assert.Equal(0m, p.GetProperty("promotionDiscount").GetDecimal());
            Assert.Equal(49.90m, p.GetProperty("total").GetDecimal());
            Assert.Empty(p.GetProperty("discounts").EnumerateArray());
        }
        finally
        {
            await DeletePromotionAsync(admin, pDay);
            await DeletePromotionAsync(admin, pSize);
            await DeletePromotionAsync(admin, pCat);
        }
    }

    [Fact]
    public async Task Promocao_fixed_limitada_ao_subtotal_e_meio_a_meio_por_categoria()
    {
        var admin = await AdminClientAsync(_f);
        var pFixed = await CreatePromotionAsync(admin,
            PromoBody("R$ 60 off", "fixed", 60, weekdays: TodayWeekday().ToString()));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita"]);
            var p = await PreviewAsync(c);
            Assert.Equal(49.90m, p.GetProperty("promotionDiscount").GetDecimal());
            Assert.Equal(0m, p.GetProperty("total").GetDecimal());
        }
        finally
        {
            await DeletePromotionAsync(admin, pFixed);
        }

        // Meio a meio: um sabor da categoria já torna a pizza elegível (D1: maior preço).
        var pCat = await CreatePromotionAsync(admin,
            PromoBody("Salgada 10%", "percent", 10, weekdays: TodayWeekday().ToString(), category: "salgada"));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita", "calabresa"]); // vegetariana + salgada, M = 54.90 (maior)
            var p = await PreviewAsync(c);
            Assert.Equal(54.90m, p.GetProperty("subtotal").GetDecimal());
            Assert.Equal(5.49m, p.GetProperty("promotionDiscount").GetDecimal());
        }
        finally
        {
            await DeletePromotionAsync(admin, pCat);
        }
    }

    [Fact]
    public async Task Promocao_produto_entra_por_categoria_mas_nao_por_size()
    {
        var admin = await AdminClientAsync(_f);
        var pBebida = await CreatePromotionAsync(admin,
            PromoBody("Bebida 10%", "percent", 10, weekdays: TodayWeekday().ToString(), category: "bebida"));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c, ["margherita"]); // 49.90
            await AddProductAsync(c); // refrigerante-lata, 6.00
            var p = await PreviewAsync(c);
            Assert.Equal(55.90m, p.GetProperty("subtotal").GetDecimal());
            Assert.Equal(0.60m, p.GetProperty("promotionDiscount").GetDecimal());
        }
        finally
        {
            await DeletePromotionAsync(admin, pBebida);
        }

        var pSize = await CreatePromotionAsync(admin,
            PromoBody("Bebida M 10%", "percent", 10, weekdays: TodayWeekday().ToString(), size: "M", category: "bebida"));
        try
        {
            var c = await CustomerClientAsync(_f);
            await AddProductAsync(c); // só o produto: sem pizza, a promoção por Size não se aplica
            var p = await PreviewAsync(c);
            Assert.Equal(0m, p.GetProperty("promotionDiscount").GetDecimal());
        }
        finally
        {
            await DeletePromotionAsync(admin, pSize);
        }
    }

    [Fact]
    public async Task Promocao_admin_valida_size_e_weekdays()
    {
        var admin = await AdminClientAsync(_f);
        var badSize = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions",
            PromoBody("Size ruim", "percent", 10, size: "XG"));
        Assert.Equal(HttpStatusCode.BadRequest, badSize.StatusCode);
        Assert.Equal("invalid_size",
            (await badSize.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());

        var badDay = await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions",
            PromoBody("Dia ruim", "percent", 10, weekdays: "7"));
        Assert.Equal(HttpStatusCode.BadRequest, badDay.StatusCode);
        Assert.Equal("invalid_weekdays",
            (await badDay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }
}

/// <summary>
/// Testes de cupons (S5, US-802): factory própria (cupons só se aplicam
/// quando o código é enviado, então não contaminam outros testes).
/// </summary>
public sealed class Sprint5CouponTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint5CouponTests(BffFactory f) => _f = f;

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

    private static async Task<JsonElement> CreateCouponAsync(HttpClient admin, object body)
    {
        var res = await admin.PostAsJsonAsync("/api/admin/coupons", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static object CouponBody(string code, string discountType, decimal discountValue,
        int? maxUses = null, int? maxUsesPerCpf = null,
        DateTimeOffset? validFrom = null, DateTimeOffset? validTo = null) => new
        {
            code,
            discountType,
            discountValue,
            validFrom = validFrom ?? DateTimeOffset.UtcNow.AddHours(-1),
            validTo = validTo ?? DateTimeOffset.UtcNow.AddDays(7),
            maxUses,
            maxUsesPerCpf,
        };

    private static async Task<JsonElement> PreviewAsync(HttpClient c, object body)
    {
        var res = await c.PostAsJsonAsync("/api/checkout/preview", body);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    [Fact]
    public async Task Cupom_percent_e_fixed_aplicam_no_preview_e_no_pedido_e_registram_uso()
    {
        var admin = await AdminClientAsync(_f);
        await CreateCouponAsync(admin, CouponBody("PERC10", "percent", 10));
        await CreateCouponAsync(admin, CouponBody("FIXO5", "fixed", 5));

        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var p = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix", couponCode = "perc10" });
        Assert.Equal(4.99m, p.GetProperty("couponDiscount").GetDecimal());
        Assert.Equal(44.91m, p.GetProperty("total").GetDecimal());
        var discounts = p.GetProperty("discounts").EnumerateArray().ToList();
        Assert.Single(discounts);
        Assert.Equal("coupon", discounts[0].GetProperty("kind").GetString());
        Assert.Equal("PERC10", discounts[0].GetProperty("code").GetString());

        // Validar endpoint.
        var valid = await (await c.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "perc10" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(valid.GetProperty("valid").GetBoolean());
        Assert.Equal("PERC10", valid.GetProperty("code").GetString());
        Assert.Equal("percent", valid.GetProperty("discountType").GetString());

        // Criar o pedido com o cupom: persiste desconto + uso.
        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery", couponCode = "PERC10" });
        res.EnsureSuccessStatusCode();
        var order = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(4.99m, order.GetProperty("couponDiscount").GetDecimal());
        Assert.Equal("PERC10", order.GetProperty("couponCode").GetString());
        Assert.Equal(44.91m, order.GetProperty("total").GetDecimal());

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var oid = Guid.Parse(order.GetProperty("orderId").GetString()!);
        Assert.Equal(1, await db.CouponUses.CountAsync(u => u.OrderId == oid));
    }

    [Fact]
    public async Task Cupom_frete_gratis_zera_a_taxa()
    {
        var admin = await AdminClientAsync(_f);
        await CreateCouponAsync(admin, CouponBody("FRETEGRATIS", "free_shipping", 0));

        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);
        var addressId = await CreateAddressAsync(c);
        var p = await PreviewAsync(c, new
        {
            fulfillment = "delivery",
            addressId,
            paymentMethod = "pix",
            couponCode = "fretegratis",
        });
        Assert.Equal(49.90m, p.GetProperty("subtotal").GetDecimal());
        Assert.Equal(0m, p.GetProperty("deliveryFee").GetDecimal());
        Assert.Equal(0m, p.GetProperty("couponDiscount").GetDecimal());
        Assert.Equal(49.90m, p.GetProperty("total").GetDecimal());
        var discounts = p.GetProperty("discounts").EnumerateArray().ToList();
        Assert.Single(discounts);
        Assert.Equal(5.00m, discounts[0].GetProperty("amount").GetDecimal()); // taxa dispensada
    }

    [Fact]
    public async Task Cupom_expirado_e_inexistente_bloqueiam_preview_e_create()
    {
        var admin = await AdminClientAsync(_f);
        await CreateCouponAsync(admin, CouponBody("VELHO", "percent", 10,
            validFrom: DateTimeOffset.UtcNow.AddDays(-7),
            validTo: DateTimeOffset.UtcNow.AddHours(-1)));

        var c = await CustomerClientAsync(_f);
        await AddPizzaAsync(c);

        var invalid = await (await c.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "VELHO" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(invalid.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_expired", invalid.GetProperty("reason").GetString());

        var missing = await (await c.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "NADA" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(missing.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_not_found", missing.GetProperty("reason").GetString());

        var p = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix", couponCode = "VELHO" });
        Assert.Contains("coupon_invalid", p.GetProperty("blocked").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());

        var res = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "pix", couponCode = "VELHO" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("coupon_invalid",
            (await res.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString());
    }

    [Fact]
    public async Task Cupom_limite_total_e_limite_por_cpf()
    {
        var admin = await AdminClientAsync(_f);
        await CreateCouponAsync(admin, CouponBody("UMSO", "percent", 10, maxUses: 1));
        await CreateCouponAsync(admin, CouponBody("CPF1", "percent", 10, maxUsesPerCpf: 1));

        // Limite total: 1 uso; o segundo já é recusado.
        var c1 = await CustomerClientAsync(_f);
        await AddPizzaAsync(c1);
        var o1 = await c1.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery", couponCode = "UMSO" });
        o1.EnsureSuccessStatusCode();
        var c2 = await CustomerClientAsync(_f);
        var v2 = await (await c2.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "UMSO" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(v2.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_limit_reached", v2.GetProperty("reason").GetString());

        // Limite por CPF: usuário com CPF usa 1x; na 2ª vez, bloqueado.
        var cpfUser = await CustomerClientAsync(_f);
        var setCpf = await cpfUser.PutAsJsonAsync("/api/account/me", new { cpf = "123.456.789-09" });
        setCpf.EnsureSuccessStatusCode();
        var me = await setCpf.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("12345678909", me.GetProperty("cpf").GetString());
        await AddPizzaAsync(cpfUser);
        var ok = await cpfUser.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery", couponCode = "CPF1" });
        ok.EnsureSuccessStatusCode();
        var vCpf = await (await cpfUser.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "CPF1" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(vCpf.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_cpf_limit_reached", vCpf.GetProperty("reason").GetString());

        // Outro CPF pode usar.
        var otherCpf = await CustomerClientAsync(_f);
        await otherCpf.PutAsJsonAsync("/api/account/me", new { cpf = "987.654.321-00" });
        var vOther = await (await otherCpf.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "CPF1" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(vOther.GetProperty("valid").GetBoolean());

        // Sem CPF, o limite por CPF vale por usuário.
        var noCpf = await CustomerClientAsync(_f);
        await AddPizzaAsync(noCpf);
        var ok2 = await noCpf.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "cash_on_delivery", couponCode = "CPF1" });
        ok2.EnsureSuccessStatusCode();
        var vNoCpf = await (await noCpf.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "CPF1" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(vNoCpf.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_cpf_limit_reached", vNoCpf.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Cupom_ordem_promocao_antes_do_cupom()
    {
        var admin = await AdminClientAsync(_f);
        var promoId = await (await admin.PostAsJsonAsync("/api/admin/stores/centro/promotions", new
        {
            name = "Promo 10%",
            discountType = "percent",
            discountValue = 10,
            validFrom = DateTimeOffset.UtcNow.AddHours(-1),
            validTo = DateTimeOffset.UtcNow.AddDays(7),
            weekdays = ((int)DateTimeOffset.UtcNow.DayOfWeek).ToString(),
        })).Content.ReadFromJsonAsync<JsonElement>();
        var promoGuid = promoId.GetProperty("id").GetString()!;
        try
        {
            await CreateCouponAsync(admin, CouponBody("DEZ", "percent", 10));
            var c = await CustomerClientAsync(_f);
            await AddPizzaAsync(c);
            var p = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix", couponCode = "DEZ" });
            // Subtotal 49.90 → promoção 4.99 → cupom 10% de (49.90 − 4.99) = 4.49.
            Assert.Equal(4.99m, p.GetProperty("promotionDiscount").GetDecimal());
            Assert.Equal(4.49m, p.GetProperty("couponDiscount").GetDecimal());
            Assert.Equal(9.48m, p.GetProperty("discountTotal").GetDecimal());
            Assert.Equal(40.42m, p.GetProperty("total").GetDecimal());
        }
        finally
        {
            await admin.DeleteAsync($"/api/admin/stores/centro/promotions/{promoGuid}");
        }
    }

    [Fact]
    public async Task Cupom_admin_cria_lista_e_desativa_e_cliente_nao_cria()
    {
        var admin = await AdminClientAsync(_f);
        var customer = await CustomerClientAsync(_f);

        var denied = await customer.PostAsJsonAsync("/api/admin/coupons", CouponBody("X", "percent", 10));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var bad = await admin.PostAsJsonAsync("/api/admin/coupons", CouponBody("RUIM", "percent", 150));
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);

        var created = await CreateCouponAsync(admin, CouponBody("DESATIVA", "percent", 5));
        var couponId = created.GetProperty("id").GetString()!;

        var list = await (await admin.GetAsync("/api/admin/coupons"))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains(list.EnumerateArray(), cpn => cpn.GetProperty("code").GetString() == "DESATIVA");

        var deactivated = await admin.PostAsJsonAsync($"/api/admin/coupons/{couponId}/deactivate", new { });
        deactivated.EnsureSuccessStatusCode();
        var deactivatedBody = await deactivated.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(deactivatedBody.GetProperty("active").GetBoolean());

        var v = await (await customer.PostAsJsonAsync("/api/checkout/coupons/validate", new { code = "DESATIVA" }))
            .Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(v.GetProperty("valid").GetBoolean());
        Assert.Equal("coupon_inactive", v.GetProperty("reason").GetString());
    }
}

/// <summary>
/// Testes de fidelidade (S5, US-901/US-902): factory própria; cada teste
/// usa um usuário novo (selos não se misturam entre testes).
/// </summary>
public sealed class Sprint5LoyaltyTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public Sprint5LoyaltyTests(BffFactory f) => _f = f;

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

    private static async Task<JsonElement> CreateCashOrderAsync(HttpClient c, string fulfillment, Guid? addressId = null)
    {
        await AddPizzaAsync(c);
        var body = fulfillment == "delivery"
            ? new { fulfillment, addressId, paymentMethod = "cash_on_delivery" } as object
            : new { fulfillment, paymentMethod = "cash_on_delivery" } as object;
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

    /// <summary>Leva um pedido de retirada até picked_up e devolve o pedido.</summary>
    private static async Task<JsonElement> CompletePickupAsync(HttpClient c, HttpClient admin)
    {
        var order = await CreateCashOrderAsync(c, "pickup");
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        var code = detail.GetProperty("pickupCode").GetString()!;
        var done = await admin.PostAsJsonAsync($"/api/stores/centro/kds/orders/{orderId}/confirm-pickup", new { code });
        done.EnsureSuccessStatusCode();
        return order;
    }

    [Fact]
    public async Task Selo_1x_por_pedido_entregue_e_progresso_1_de_10()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;
        var number = order.GetProperty("number").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId); // out_for_delivery
        var delivered = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events",
            new { @event = "delivered", proofType = "code", proofDetail = "1234" });
        delivered.EnsureSuccessStatusCode();

        var me = await (await c.GetAsync("/api/loyalty/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, me.GetProperty("stamps").GetInt32());
        Assert.Equal(10, me.GetProperty("goal").GetInt32());
        Assert.Equal(9, me.GetProperty("remaining").GetInt32());
        Assert.Equal("1/10", me.GetProperty("progressLabel").GetString());
        var list = me.GetProperty("stampsList").EnumerateArray().ToList();
        Assert.Single(list);
        Assert.Equal(number, list[0].GetProperty("orderNumber").GetString());

        var statement = await (await c.GetAsync("/api/loyalty/statement")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, statement.GetProperty("total").GetInt32());
        var stamp = statement.GetProperty("stamps")[0];
        Assert.Equal(orderId, stamp.GetProperty("orderId").GetString());
        Assert.Equal(number, stamp.GetProperty("orderNumber").GetString());
        Assert.Equal("order_completed", stamp.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Selo_duplo_delivered_nao_duplica()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);
        var addressId = await CreateAddressAsync(c);
        var order = await CreateCashOrderAsync(c, "delivery", addressId);
        var orderId = order.GetProperty("orderId").GetString()!;
        await KdsAcceptAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        await KdsAdvanceAsync(admin, orderId);
        var first = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "delivered" });
        first.EnsureSuccessStatusCode();
        var second = await admin.PostAsJsonAsync($"/api/orders/{orderId}/delivery/events", new { @event = "delivered" });
        second.EnsureSuccessStatusCode();

        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.LoyaltyStamps.CountAsync(s => s.OrderId == Guid.Parse(orderId)));
    }

    [Fact]
    public async Task Selo_pedido_retirado_e_progresso_6_de_10()
    {
        var c = await CustomerClientAsync(_f);
        var admin = await AdminClientAsync(_f);

        var first = await CompletePickupAsync(c, admin);
        var me1 = await (await c.GetAsync("/api/loyalty/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, me1.GetProperty("stamps").GetInt32());

        for (var i = 0; i < 5; i++)
            await CompletePickupAsync(c, admin);

        var me = await (await c.GetAsync("/api/loyalty/me")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(6, me.GetProperty("stamps").GetInt32());
        Assert.Equal(10, me.GetProperty("goal").GetInt32());
        Assert.Equal(4, me.GetProperty("remaining").GetInt32());
        Assert.Equal("6/10", me.GetProperty("progressLabel").GetString());
        Assert.Equal(6, me.GetProperty("stampsList").GetArrayLength());

        var statement = await (await c.GetAsync("/api/loyalty/statement")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(6, statement.GetProperty("total").GetInt32());
        var numbers = statement.GetProperty("stamps").EnumerateArray()
            .Select(s => s.GetProperty("orderNumber").GetString()).ToList();
        Assert.Contains(first.GetProperty("number").GetString(), numbers);
        Assert.Equal(6, numbers.Distinct().Count()); // 1 selo por pedido, nunca 2
    }
}

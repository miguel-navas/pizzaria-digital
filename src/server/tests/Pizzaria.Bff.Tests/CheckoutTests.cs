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
/// Testes de integração do checkout e pagamento (S3 — US-402/US-501–US-504).
/// Validados contra o FakeMercadoPagoClient (sem credenciais reais): QR Code
/// e copia-e-cola são fictícios, expiração 30 min, cartão aprovado exceto
/// token "tok_rejected". Cada teste registra seu próprio usuário real (Guid)
/// e usa seu próprio carrinho/endereço. Reutiliza BffFactory (banco InMemory
/// isolado por classe). NÃO valida Postgres real nem a API real do Mercado Pago.
/// </summary>
public sealed class CheckoutTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public CheckoutTests(BffFactory f) => _f = f;

    private static async Task<HttpClient> AuthedClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        // S4 (US-1002/US-1003): pausar item exige admin — promove o usuário.
        await AccountTestHelpers.PromoteAsync(f, user.Id, "network_admin");
        return c;
    }

    private static async Task<JsonElement> AddPizzaAsync(HttpClient c, string[] flavors, string size,
        int quantity = 1, string storeId = "centro")
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId,
            kind = "pizza",
            flavorIds = flavors,
            size,
            quantity,
        });
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AddProductAsync(HttpClient c, string productId, int quantity = 1)
    {
        var res = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "product",
            productId,
            quantity,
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

    private static async Task<Guid> CreateAddressAsync(HttpClient c, double? lat = -23.5505, double? lng = -46.6333)
    {
        var payload = new Dictionary<string, object?>
        {
            ["label"] = "Casa",
            ["street"] = "Rua das Flores, 100",
            ["number"] = "100",
            ["city"] = "São Paulo",
            ["state"] = "SP",
            ["zipCode"] = "01000-000",
        };
        if (lat is not null) payload["latitude"] = lat.Value;
        if (lng is not null) payload["longitude"] = lng.Value;
        var res = await c.PostAsJsonAsync("/api/account/addresses", payload);
        res.EnsureSuccessStatusCode();
        var body = await res.Content.ReadFromJsonAsync<JsonElement>();
        return Guid.Parse(body.GetProperty("id").GetString()!);
    }

    private static bool HasBlock(JsonElement body, string code) =>
        body.GetProperty("blocked").EnumerateArray()
            .Any(b => b.GetProperty("code").GetString() == code);

    // --- Preview: retirada e entrega ---

    [Fact]
    public async Task Preview_pickup_pizza_ok_sem_frete_eta_25min()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M"); // 49,90
        await AddProductAsync(c, "refrigerante-lata", 2); // 12,00

        var p = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });

        Assert.Equal("centro", p.GetProperty("storeId").GetString());
        Assert.Equal(61.90m, p.GetProperty("subtotal").GetDecimal());
        Assert.Equal(0m, p.GetProperty("deliveryFee").GetDecimal());
        Assert.Equal(61.90m, p.GetProperty("total").GetDecimal());
        Assert.True(p.GetProperty("minOrderMet").GetBoolean());
        Assert.Equal(25, p.GetProperty("etaMinutes").GetInt32());
        Assert.Equal("25 min", p.GetProperty("etaLabel").GetString());
        Assert.True(p.GetProperty("canCheckout").GetBoolean());
        Assert.Empty(p.GetProperty("blocked").EnumerateArray());
        var item = p.GetProperty("items")[0];
        Assert.Equal("Pizza M Margherita", item.GetProperty("description").GetString());
        Assert.Equal(49.90m, item.GetProperty("unitPrice").GetDecimal());
    }

    [Fact]
    public async Task Preview_delivery_perto_da_loja_frete_5()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["calabresa"], "M"); // 54,90
        var addressId = await CreateAddressAsync(c); // nas coords da loja (0 km)

        var p = await PreviewAsync(c, new { fulfillment = "delivery", addressId, paymentMethod = "pix" });

        Assert.Equal(54.90m, p.GetProperty("subtotal").GetDecimal());
        Assert.Equal(5.00m, p.GetProperty("deliveryFee").GetDecimal());
        Assert.Equal(59.90m, p.GetProperty("total").GetDecimal());
        Assert.Equal(50, p.GetProperty("etaMinutes").GetInt32());
        Assert.Equal("40–60 min", p.GetProperty("etaLabel").GetString());
        Assert.True(p.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Preview_delivery_longe_bloqueia_fora_da_area()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var addressId = await CreateAddressAsync(c, lat: -23.6500, lng: -46.7500); // ~16 km

        var p = await PreviewAsync(c, new { fulfillment = "delivery", addressId, paymentMethod = "pix" });

        Assert.True(HasBlock(p, "out_of_delivery_area"));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Preview_delivery_sem_endereco_bloqueia_address_required()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");

        var p = await PreviewAsync(c, new { fulfillment = "delivery", paymentMethod = "pix" });

        Assert.True(HasBlock(p, "address_required"));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Preview_delivery_endereco_sem_coordenadas_bloqueia()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var addressId = await CreateAddressAsync(c, lat: null, lng: null);

        var p = await PreviewAsync(c, new { fulfillment = "delivery", addressId, paymentMethod = "pix" });

        Assert.True(HasBlock(p, "address_without_coordinates"));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Preview_abaixo_do_minimo_bloqueia()
    {
        var c = await AuthedClientAsync(_f);
        await AddProductAsync(c, "agua", 1); // 4,00 < 25,00

        var p = await PreviewAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });

        Assert.Equal(4.00m, p.GetProperty("subtotal").GetDecimal());
        Assert.False(p.GetProperty("minOrderMet").GetBoolean());
        Assert.True(HasBlock(p, "below_min_order"));
        Assert.False(p.GetProperty("canCheckout").GetBoolean());
    }

    [Fact]
    public async Task Preview_sem_jwt_401()
    {
        var c = _f.CreateClient();
        var res = await c.PostAsJsonAsync("/api/checkout/preview", new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);
    }

    // --- Create: pix, cartão, pagamento na entrega ---

    [Fact]
    public async Task Create_pix_201_aguardando_pagamento_com_qr_e_copia_e_cola_e_esvazia_carrinho()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var addressId = await CreateAddressAsync(c);

        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "delivery", addressId, paymentMethod = "pix" });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal("awaiting_payment", body.GetProperty("status").GetString());
        Assert.Equal(49.90m, body.GetProperty("subtotal").GetDecimal());
        Assert.Equal(5.00m, body.GetProperty("deliveryFee").GetDecimal());
        Assert.Equal(54.90m, body.GetProperty("total").GetDecimal());
        Assert.Matches(@"^\d{8}-\d{4}$", body.GetProperty("number").GetString());
        var payment = body.GetProperty("payment");
        Assert.Equal("pix", payment.GetProperty("method").GetString());
        Assert.Equal("pending", payment.GetProperty("status").GetString());
        Assert.False(string.IsNullOrWhiteSpace(payment.GetProperty("pixQrCode").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(payment.GetProperty("pixCopyPaste").GetString()));
        Assert.True(payment.GetProperty("pixExpiresAt").ValueKind == JsonValueKind.String);

        // Carrinho consumido.
        var cart = await c.GetFromJsonAsync<JsonElement>("/api/cart");
        Assert.Empty(cart.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Create_cartao_aprovado_fica_aguardando_pagamento_ate_webhook()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");

        var (res, body) = await CreateOrderAsync(c, new
        {
            fulfillment = "pickup",
            paymentMethod = "card",
            cardToken = "tok_aprovado_teste",
        });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        // Mesmo com o cartão aprovado pelo provedor, só o webhook confirma (US-503).
        Assert.Equal("awaiting_payment", body.GetProperty("status").GetString());
        Assert.Equal("approved", body.GetProperty("payment").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Create_cartao_sem_token_400()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");

        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "card" });

        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("missing_card_token", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Create_cartao_recusado_fake_201_pagamento_rejected_pedido_aguardando()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");

        var (res, body) = await CreateOrderAsync(c, new
        {
            fulfillment = "pickup",
            paymentMethod = "card",
            cardToken = "tok_rejected",
        });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal("awaiting_payment", body.GetProperty("status").GetString());
        Assert.Equal("rejected", body.GetProperty("payment").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Create_dinheiro_na_entrega_201_confirmado_com_troco_e_aparece_na_lista()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");

        var (res, body) = await CreateOrderAsync(c, new
        {
            fulfillment = "pickup",
            paymentMethod = "cash_on_delivery",
            changeFor = 100.00m,
        });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal("confirmed", body.GetProperty("status").GetString());
        Assert.Equal(100.00m, body.GetProperty("payment").GetProperty("changeFor").GetDecimal());
        var orderId = body.GetProperty("orderId").GetString()!;

        var list = await c.GetFromJsonAsync<JsonElement>("/api/orders");
        Assert.Single(list.EnumerateArray());
        Assert.Equal(orderId, list[0].GetProperty("orderId").GetString());

        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        Assert.Equal("confirmed", detail.GetProperty("status").GetString());
        Assert.Single(detail.GetProperty("items").EnumerateArray());
        Assert.Equal("Pizza M Margherita", detail.GetProperty("items")[0].GetProperty("description").GetString());
    }

    [Fact]
    public async Task Create_cartao_na_maquininha_201_confirmado()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["calabresa"], "M");

        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "card_on_delivery" });

        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        Assert.Equal("confirmed", body.GetProperty("status").GetString());
        Assert.Equal("card_on_delivery", body.GetProperty("payment").GetProperty("method").GetString());
    }

    [Fact]
    public async Task Create_carrinho_vazio_400()
    {
        var c = await AuthedClientAsync(_f);
        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("empty_cart", body.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Create_abaixo_do_minimo_400_com_mesmo_codigo_do_preview()
    {
        var c = await AuthedClientAsync(_f);
        await AddProductAsync(c, "agua", 1);
        var (res, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("checkout_blocked", body.GetProperty("error").GetString());
        Assert.Contains("below_min_order", body.GetProperty("blocked").EnumerateArray()
            .Select(b => b.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task Get_pedido_de_outro_usuario_404()
    {
        var c1 = await AuthedClientAsync(_f);
        await AddPizzaAsync(c1, ["margherita"], "M");
        var (_, body) = await CreateOrderAsync(c1, new { fulfillment = "pickup", paymentMethod = "cash_on_delivery" });
        var orderId = body.GetProperty("orderId").GetString()!;

        var c2 = await AuthedClientAsync(_f);
        var res = await c2.GetAsync($"/api/orders/{orderId}");
        Assert.Equal(HttpStatusCode.NotFound, res.StatusCode);
    }

    // --- Webhook ---

    private const string WebhookSecret = "dev-only-webhook-secret-change-me";

    private static string Sign(string dataId, string ts, string requestId = "test-request-id")
    {
        var manifest = $"id:{dataId};request-id:{requestId};ts:{ts};";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(WebhookSecret), Encoding.UTF8.GetBytes(manifest));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    private static async Task<HttpResponseMessage> PostWebhookAsync(HttpClient c, string paymentId,
        string? signatureHeader, string type = "payment")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/mercadopago/webhook");
        if (signatureHeader is not null) req.Headers.Add("x-signature", signatureHeader);
        req.Headers.Add("x-request-id", "test-request-id");
        req.Content = JsonContent.Create(new
        {
            action = "payment.updated",
            type,
            data = new { id = paymentId },
        });
        return await c.SendAsync(req);
    }

    [Fact]
    public async Task Webhook_assinatura_invalida_401_e_pedido_segue_aguardando()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;
        var paymentId = body.GetProperty("payment").GetProperty("paymentId").GetString()!;

        var res = await PostWebhookAsync(c, paymentId, "ts=123,v1=assinatura-falsa");
        Assert.Equal(HttpStatusCode.Unauthorized, res.StatusCode);

        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        Assert.Equal("awaiting_payment", detail.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Webhook_aprovado_confirma_pedido_e_idempotente()
    {
        var c = await AuthedClientAsync(_f);
        await AddPizzaAsync(c, ["margherita"], "M");
        var (_, body) = await CreateOrderAsync(c, new { fulfillment = "pickup", paymentMethod = "pix" });
        var orderId = body.GetProperty("orderId").GetString()!;
        var paymentId = body.GetProperty("payment").GetProperty("paymentId").GetString()!;

        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var sig = $"ts={ts},v1={Sign(paymentId, ts)}";

        var res1 = await PostWebhookAsync(c, paymentId, sig);
        Assert.Equal(HttpStatusCode.OK, res1.StatusCode);
        var json1 = await res1.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("confirmed", json1.GetProperty("status").GetString());

        var detail = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        Assert.Equal("confirmed", detail.GetProperty("status").GetString());
        Assert.Equal("approved", detail.GetProperty("payment").GetProperty("status").GetString());

        // Reprocessar o mesmo payment id: 200 sem mudar nada.
        var res2 = await PostWebhookAsync(c, paymentId, sig);
        Assert.Equal(HttpStatusCode.OK, res2.StatusCode);
        var json2 = await res2.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("already_processed", json2.GetProperty("status").GetString());
        var detail2 = await c.GetFromJsonAsync<JsonElement>($"/api/orders/{orderId}");
        Assert.Equal("confirmed", detail2.GetProperty("status").GetString());

        // Só 1 registro de webhook processado.
        using var scope = _f.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(1, await db.ProcessedWebhooks.CountAsync(p => p.MercadoPagoPaymentId == paymentId));
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.Type == "OrderPaid"));
    }

    [Fact]
    public async Task Webhook_payload_sem_data_id_400()
    {
        var c = _f.CreateClient();
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/payments/mercadopago/webhook");
        req.Content = JsonContent.Create(new { type = "payment" });
        var res = await c.SendAsync(req);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
    }

    [Fact]
    public async Task Webhook_pagamento_desconhecido_200_sem_pedido()
    {
        var c = _f.CreateClient();
        var paymentId = "fake-" + Guid.NewGuid().ToString("N");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var res = await PostWebhookAsync(c, paymentId, $"ts={ts},v1={Sign(paymentId, ts)}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("unknown_payment", json.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Webhook_outro_tipo_ignorado_200()
    {
        var c = _f.CreateClient();
        var paymentId = "fake-" + Guid.NewGuid().ToString("N");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
        var res = await PostWebhookAsync(c, paymentId, $"ts={ts},v1={Sign(paymentId, ts)}", type: "subscription");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        var json = await res.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ignored", json.GetProperty("status").GetString());
    }
}

/// <summary>
/// Bloqueios que mutam o catálogo compartilhado da classe (86 e preço):
/// classe própria (factory própria, banco isolado) para não contaminar os
/// outros testes de checkout.
/// </summary>
public sealed class CheckoutBlockingTests : IClassFixture<BffFactory>
{
    private readonly BffFactory _f;
    public CheckoutBlockingTests(BffFactory f) => _f = f;

    private static async Task<HttpClient> AuthedClientAsync(BffFactory f)
    {
        var c = f.CreateClient();
        var user = await AccountTestHelpers.RegisterAsync(c);
        AccountTestHelpers.Authed(c, user.Access);
        // S4 (US-1002/US-1003): pausar item exige admin — promove o usuário.
        await AccountTestHelpers.PromoteAsync(f, user.Id, "network_admin");
        return c;
    }

    private static async Task SetAvailabilityAsync(HttpClient c, string itemId, bool available)
    {
        var res = await c.PostAsJsonAsync($"/api/stores/centro/menu/{itemId}/availability",
            new { available });
        res.EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task Preview_item_86_bloqueia_e_create_recusa_400()
    {
        var c = await AuthedClientAsync(_f);
        var add = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "calabresa" },
            size = "M",
            quantity = 1,
        });
        add.EnsureSuccessStatusCode();

        await SetAvailabilityAsync(c, "calabresa", false);
        try
        {
            var preview = await c.PostAsJsonAsync("/api/checkout/preview",
                new { fulfillment = "pickup", paymentMethod = "pix" });
            preview.EnsureSuccessStatusCode();
            var p = await preview.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Contains("item_unavailable", p.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
            Assert.False(p.GetProperty("canCheckout").GetBoolean());

            var create = await c.PostAsJsonAsync("/api/checkout/orders",
                new { fulfillment = "pickup", paymentMethod = "pix" });
            Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
            var cb = await create.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("checkout_blocked", cb.GetProperty("error").GetString());
            Assert.Contains("item_unavailable", cb.GetProperty("blocked").EnumerateArray()
                .Select(b => b.GetProperty("code").GetString()));
        }
        finally
        {
            await SetAvailabilityAsync(c, "calabresa", true);
        }
    }

    [Fact]
    public async Task Preview_preco_mudado_bloqueia_price_changed_com_novo_total()
    {
        var c = await AuthedClientAsync(_f);
        var add = await c.PostAsJsonAsync("/api/cart/items", new
        {
            storeId = "centro",
            kind = "pizza",
            flavorIds = new[] { "margherita" },
            size = "M",
            quantity = 1,
        });
        add.EnsureSuccessStatusCode();

        // Muda o preço do sabor direto no banco (simula reajuste do cardápio).
        using (var scope = _f.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var item = await db.MenuItems.FirstAsync(m => m.StoreId == "centro" && m.Id == "margherita");
            item.Price = 59.90m;
            await db.SaveChangesAsync();
        }

        var preview = await c.PostAsJsonAsync("/api/checkout/preview",
            new { fulfillment = "pickup", paymentMethod = "pix" });
        preview.EnsureSuccessStatusCode();
        var p = await preview.Content.ReadFromJsonAsync<JsonElement>();
        var block = p.GetProperty("blocked").EnumerateArray()
            .First(b => b.GetProperty("code").GetString() == "price_changed");
        Assert.Contains("59,90", block.GetProperty("detail").GetString());
        Assert.False(p.GetProperty("canCheckout").GetBoolean());

        var create = await c.PostAsJsonAsync("/api/checkout/orders",
            new { fulfillment = "pickup", paymentMethod = "pix" });
        Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
    }
}

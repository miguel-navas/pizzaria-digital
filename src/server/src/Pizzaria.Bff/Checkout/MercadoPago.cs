using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Pizzaria.Bff.Checkout;

/// <summary>Configuração do Mercado Pago (S3, US-501–US-503). Valores em
/// appsettings.json (vazios) ou env MercadoPago__AccessToken /
/// MercadoPago__PublicKey / MercadoPago__WebhookSecret. NÃO existe nenhuma
/// credencial real neste repositório — sem AccessToken o DI registra o fake
/// (dev) e loga aviso; a inicialização nunca falha por falta de credencial.</summary>
public sealed class MercadoPagoOptions
{
    public string? AccessToken { get; set; }
    public string? PublicKey { get; set; }
    public string? WebhookSecret { get; set; }
}

/// <summary>Resultado da criação de um pagamento no Mercado Pago.</summary>
public sealed record MercadoPagoPaymentResult(
    string PaymentId,
    string Status,
    string? PixQrCode,
    string? PixCopyPaste,
    DateTimeOffset? PixExpiresAt,
    string? CardLastFour);

/// <summary>Resultado da consulta de um pagamento no Mercado Pago (fonte de verdade do webhook).</summary>
public sealed record MercadoPagoPaymentStatus(string PaymentId, string Status);

/// <summary>Resultado do estorno de um pagamento no Mercado Pago.</summary>
public sealed record MercadoPagoRefundResult(string RefundId, string Status);

/// <summary>
/// Pagador enviado ao Mercado Pago (S3 — exigido pela API real: sem `payer`
/// a criação do Pix é recusada com `payer_cannot_be_nil`). E-mail sempre
/// presente (cadastro); CPF só quando o cliente informou (11 dígitos).
/// </summary>
public sealed record MercadoPagoPayer(string Email, string? Cpf);

/// <summary>
/// Cliente do Mercado Pago (S3, US-501/US-502; S4, US-505 estorno). O BFF nunca toca em dados
/// de cartão: o front tokeniza via MercadoPago.js e só envia o token.
/// Status do provedor: "approved" | "pending" | "rejected" | "cancelled" | "in_process".
/// </summary>
public interface IMercadoPagoClient
{
    Task<MercadoPagoPaymentResult> CreatePixPaymentAsync(
        decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct);
    Task<MercadoPagoPaymentResult> CreateCardPaymentAsync(
        string cardToken, decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct);
    Task<MercadoPagoPaymentStatus?> GetPaymentAsync(string paymentId, CancellationToken ct);
    /// <summary>Estorna integralmente um pagamento aprovado (S4, US-505). Status: "approved" | "rejected".</summary>
    Task<MercadoPagoRefundResult> RefundPaymentAsync(string paymentId, decimal amount, CancellationToken ct);
}

/// <summary>
/// Cliente fake do Mercado Pago (dev, sem credenciais). Gera payment id
/// "fake-&lt;guid&gt;", QR Code e copia-e-cola FICTÍCIOS marcados como fake,
/// expiração de 30 min; cartão aprovado exceto token "tok_rejected"
/// (→ recusado). Consulta: "fake-..." → approved, exceto ids contendo
/// "rejected" → rejected. NUNCA usar fora de dev: nenhum pagamento real é
/// criado e nenhum dinheiro se move.
/// </summary>
public sealed class FakeMercadoPagoClient : IMercadoPagoClient
{
    public Task<MercadoPagoPaymentResult> CreatePixPaymentAsync(
        decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct)
    {
        var id = "fake-" + Guid.NewGuid().ToString("N");
        return Task.FromResult(new MercadoPagoPaymentResult(
            id,
            "pending",
            PixQrCode: "fake-qr-code-base64-" + id,
            PixCopyPaste: "00020126580014BR.GOV.BCB.PIX0136fake-pix-copia-e-cola-" + id + "520400005303986540" + amount.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "5802BR5913PIZZARIA FAKE6008SAO PAULO62070503***6304FAKE",
            PixExpiresAt: DateTimeOffset.UtcNow.AddMinutes(30),
            CardLastFour: null));
    }

    public Task<MercadoPagoPaymentResult> CreateCardPaymentAsync(
        string cardToken, decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct)
    {
        var id = "fake-" + Guid.NewGuid().ToString("N");
        if (string.Equals(cardToken, "tok_rejected", StringComparison.Ordinal))
            return Task.FromResult(new MercadoPagoPaymentResult(id, "rejected", null, null, null, null));
        return Task.FromResult(new MercadoPagoPaymentResult(id, "approved", null, null, null, "4242"));
    }

    public Task<MercadoPagoPaymentStatus?> GetPaymentAsync(string paymentId, CancellationToken ct)
    {
        if (!paymentId.StartsWith("fake-", StringComparison.Ordinal)) return Task.FromResult<MercadoPagoPaymentStatus?>(null);
        var status = paymentId.Contains("rejected", StringComparison.OrdinalIgnoreCase) ? "rejected" : "approved";
        return Task.FromResult<MercadoPagoPaymentStatus?>(new MercadoPagoPaymentStatus(paymentId, status));
    }

    /// <summary>Estorno fake (S4, US-505): sempre aprovado, sem mover dinheiro real.</summary>
    public Task<MercadoPagoRefundResult> RefundPaymentAsync(string paymentId, decimal amount, CancellationToken ct) =>
        Task.FromResult(new MercadoPagoRefundResult("fake-refund-" + Guid.NewGuid().ToString("N"), "approved"));
}

/// <summary>
/// Cliente real do Mercado Pago (US-501/US-502), via API REST
/// (https://api.mercadopago.com/v1/payments). NÃO VALIDADO: não existe
/// AccessToken/PublicKey neste repositório, então este cliente nunca foi
/// exercido contra a API real — só valida com credenciais sandbox/produção.
/// Pix: payment_method_id "pix" (o QR Code vem em
/// point_of_interaction.transaction_data). Cartão: token do MercadoPago.js,
/// installments 1; o payment_method_id é inferido do token pelo provedor.
/// </summary>
public sealed class MercadoPagoHttpClient(HttpClient http, IOptions<MercadoPagoOptions> options, ILogger<MercadoPagoHttpClient> logger)
    : IMercadoPagoClient
{
    private const string BaseUrl = "https://api.mercadopago.com";

    public async Task<MercadoPagoPaymentResult> CreatePixPaymentAsync(
        decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["transaction_amount"] = amount,
            ["description"] = description,
            ["payment_method_id"] = "pix",
            ["external_reference"] = externalReference,
            ["payer"] = PayerBody(payer),
        };
        var json = await PostPaymentAsync(body, ct);
        var id = json.GetProperty("id").GetRawText().Trim('"');
        var status = json.GetProperty("status").GetString()!;
        string? qr = null, copyPaste = null;
        DateTimeOffset? expires = null;
        if (json.TryGetProperty("point_of_interaction", out var poi)
            && poi.TryGetProperty("transaction_data", out var td))
        {
            if (td.TryGetProperty("qr_code_base64", out var q)) qr = q.GetString();
            if (td.TryGetProperty("qr_code", out var c)) copyPaste = c.GetString();
            if (td.TryGetProperty("date_of_expiration", out var e)
                && DateTimeOffset.TryParse(e.GetString(), out var exp)) expires = exp;
        }
        return new MercadoPagoPaymentResult(id, status, qr, copyPaste, expires, null);
    }

    public async Task<MercadoPagoPaymentResult> CreateCardPaymentAsync(
        string cardToken, decimal amount, string description, string externalReference, MercadoPagoPayer payer, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["transaction_amount"] = amount,
            ["description"] = description,
            ["token"] = cardToken,
            ["installments"] = 1,
            ["external_reference"] = externalReference,
            ["payer"] = PayerBody(payer),
        };
        var json = await PostPaymentAsync(body, ct);
        var id = json.GetProperty("id").GetRawText().Trim('"');
        var status = json.GetProperty("status").GetString()!;
        string? lastFour = null;
        if (json.TryGetProperty("card", out var card) && card.TryGetProperty("last_four_digits", out var lf))
            lastFour = lf.GetString();
        return new MercadoPagoPaymentResult(id, status, null, null, null, lastFour);
    }

    public async Task<MercadoPagoPaymentStatus?> GetPaymentAsync(string paymentId, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, $"{BaseUrl}/v1/payments/{Uri.EscapeDataString(paymentId)}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.AccessToken);
        using var res = await http.SendAsync(req, ct);
        if (res.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        var json = await res.Content.ReadFromJsonAsync<JsonElement>(ct);
        var id = json.GetProperty("id").GetRawText().Trim('"');
        return new MercadoPagoPaymentStatus(id, json.GetProperty("status").GetString()!);
    }

    /// <summary>
    /// Estorno real (S4, US-505): POST /v1/payments/{id}/refunds. NÃO VALIDADO
    /// (sem credenciais — ver o cabeçalho da classe): só valida com AccessToken
    /// sandbox/produção. Estorno integral (amount = total do pedido).
    /// </summary>
    public async Task<MercadoPagoRefundResult> RefundPaymentAsync(string paymentId, decimal amount, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v1/payments/{Uri.EscapeDataString(paymentId)}/refunds");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.AccessToken);
        req.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString("N"));
        req.Content = JsonContent.Create(new Dictionary<string, object?> { ["amount"] = amount });
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogWarning("Mercado Pago recusou o estorno de {PaymentId} ({Status}): {Body}", paymentId, (int)res.StatusCode, text);
            throw new MercadoPagoException($"Mercado Pago retornou {(int)res.StatusCode}: {text}");
        }
        var json = JsonSerializer.Deserialize<JsonElement>(text);
        var id = json.TryGetProperty("id", out var idProp) ? idProp.GetRawText().Trim('"') : paymentId;
        var status = json.TryGetProperty("status", out var st) ? st.GetString()! : "approved";
        return new MercadoPagoRefundResult(id, status);
    }

    /// <summary>Monta o `payer` da API: e-mail sempre; identificação CPF só
    /// quando o cliente informou um CPF válido (11 dígitos).</summary>
    private static Dictionary<string, object?> PayerBody(MercadoPagoPayer payer)
    {
        var body = new Dictionary<string, object?> { ["email"] = payer.Email };
        var cpf = payer.Cpf is null ? null : new string(payer.Cpf.Where(char.IsDigit).ToArray());
        if (cpf?.Length == 11)
            body["identification"] = new Dictionary<string, object?> { ["type"] = "CPF", ["number"] = cpf };
        return body;
    }

    private async Task<JsonElement> PostPaymentAsync(Dictionary<string, object?> body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/v1/payments");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.Value.AccessToken);
        req.Headers.Add("X-Idempotency-Key", Guid.NewGuid().ToString("N"));
        req.Content = JsonContent.Create(body);
        using var res = await http.SendAsync(req, ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (!res.IsSuccessStatusCode)
        {
            logger.LogWarning("Mercado Pago recusou a criação do pagamento ({Status}): {Body}", (int)res.StatusCode, text);
            throw new MercadoPagoException($"Mercado Pago retornou {(int)res.StatusCode}: {text}");
        }
        return JsonSerializer.Deserialize<JsonElement>(text);
    }
}

/// <summary>Falha ao falar com a API do Mercado Pago (ex.: credencial inválida, token recusado).</summary>
public sealed class MercadoPagoException(string message) : Exception(message);

/// <summary>
/// Verificação da assinatura do webhook do Mercado Pago (US-503).
/// Header x-signature no formato "ts=...,v1=..."; o manifesto assinado é
/// "id:{data.id};request-id:{x-request-id};ts:{ts};" e a assinatura é
/// HMAC-SHA256 (hex, minúsculo) com o WebhookSecret. Comparação em tempo
/// constante. Sem segredo configurado, NADA é aceito (401) — o webhook sem
/// verificação não é fonte de verdade.
/// </summary>
public static class MercadoPagoSignature
{
    public static bool TryParseHeader(string? header, out string ts, out string v1)
    {
        ts = v1 = "";
        if (string.IsNullOrWhiteSpace(header)) return false;
        foreach (var part in header.Split(',', StringSplitOptions.TrimEntries))
        {
            var kv = part.Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] == "ts") ts = kv[1];
            else if (kv[0] == "v1") v1 = kv[1];
        }
        return ts.Length > 0 && v1.Length > 0;
    }

    public static string Compute(string secret, string dataId, string? requestId, string ts)
    {
        var manifest = $"id:{dataId};request-id:{requestId ?? ""};ts:{ts};";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(manifest));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool Verify(string? secret, string? signatureHeader, string? requestId, string dataId)
    {
        if (string.IsNullOrWhiteSpace(secret)) return false;
        if (!TryParseHeader(signatureHeader, out var ts, out var v1)) return false;
        var expected = Compute(secret, dataId, requestId, ts);
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(v1.ToLowerInvariant()));
    }
}

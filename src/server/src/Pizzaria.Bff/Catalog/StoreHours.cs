using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Pizzaria.Bff.Checkout;
using Pizzaria.Bff.Infrastructure.Data;

namespace Pizzaria.Bff.Catalog;

/// <summary>
/// Horário de funcionamento e fila da loja (S6, US-1004).
///
/// ABERTA EFETIVAMENTE (openNow): IsOpen && !IsPaused && (HoursJson null OU
/// agora dentro da janela de HOJE, avaliada no fuso America/Sao_Paulo).
/// HoursJson é JSON por dia da semana: {"0":{"open":"18:00","close":"23:00"},
/// ...} com 0=domingo; dia sem janela = fechado naquele dia; null = sem
/// janelas por dia (vale só IsOpen/IsPaused e Hours é só texto de exibição).
/// A janela é [open, close): abre às open, fecha às close.
///
/// PICO (provisório, a confirmar com a operação): fila (pedidos ativos da
/// loja: confirmed/preparing/ready/out_for_delivery) >= 5 → o ETA ganha
/// +15 min (ver CheckoutService.DeliveryForAsync).
/// </summary>
public static class StoreHours
{
    /// <summary>Limiar PROVISÓRIO de pico: fila >= 5 pedidos ativos = pico. A confirmar com a operação.</summary>
    public const int PeakQueueThreshold = 5;
    /// <summary>Minutos extras no ETA quando a loja está em pico (provisório).</summary>
    public const int PeakExtraMinutes = 15;

    private static readonly TimeZoneInfo SaoPauloZone = ResolveSaoPauloZone();

    private static TimeZoneInfo ResolveSaoPauloZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            // Fallback: o Brasil não tem horário de verão desde 2019 — UTC-3 fixo.
            return TimeZoneInfo.CreateCustomTimeZone(
                "America/Sao_Paulo", TimeSpan.FromHours(-3),
                "America/Sao_Paulo", "America/Sa_Paulo");
        }
    }

    /// <summary>Converte um instante p/ o horário de São Paulo.</summary>
    public static DateTimeOffset NowInSaoPaulo(DateTimeOffset now) =>
        TimeZoneInfo.ConvertTime(now, SaoPauloZone);

    /// <summary>
    /// Loja efetivamente aberta agora. JSON inválido em HoursJson = fechada
    /// (não abrir por erro de dado; a escrita valida o formato — ver
    /// ValidateHoursJson).
    /// </summary>
    public static bool IsEffectivelyOpen(Store store, DateTimeOffset now)
    {
        if (!store.IsOpen || store.IsPaused) return false;
        if (string.IsNullOrWhiteSpace(store.HoursJson)) return true;
        if (!TryParseHours(store.HoursJson, out var hours)) return false;
        var local = NowInSaoPaulo(now);
        if (!hours.TryGetValue((int)local.DayOfWeek, out var window)) return false;
        var time = TimeOnly.FromTimeSpan(local.TimeOfDay);
        return time >= window.Open && time < window.Close;
    }

    /// <summary>
    /// Parse do HoursJson. Null/vazio = sem janelas (dicionário vazio, válido).
    /// Retorna false quando o JSON é inválido (formato, dia fora de 0–6,
    /// horário fora de HH:mm ou open >= close).
    /// </summary>
    public static bool TryParseHours(string? json, out Dictionary<int, (TimeOnly Open, TimeOnly Close)> hours)
    {
        hours = [];
        if (string.IsNullOrWhiteSpace(json)) return true;
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return false;
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!int.TryParse(prop.Name, out var day) || day < 0 || day > 6) return false;
                if (!TryParseWindow(prop.Value, out var window)) return false;
                hours[day] = window;
            }
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Valida UM dia {"open":"HH:mm","close":"HH:mm"} com open &lt; close.</summary>
    private static bool TryParseWindow(JsonElement el, out (TimeOnly Open, TimeOnly Close) window)
    {
        window = default;
        if (el.ValueKind != JsonValueKind.Object) return false;
        if (!el.TryGetProperty("open", out var openEl) || !el.TryGetProperty("close", out var closeEl)) return false;
        if (openEl.ValueKind != JsonValueKind.String || closeEl.ValueKind != JsonValueKind.String) return false;
        if (!TimeOnly.TryParseExact(openEl.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var open)) return false;
        if (!TimeOnly.TryParseExact(closeEl.GetString(), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var close)) return false;
        if (open >= close) return false;
        window = (open, close);
        return true;
    }

    /// <summary>Chaves de dia por nome (formato do front) → número 0–6 (0=domingo).</summary>
    private static readonly Dictionary<string, int> NamedDays = new(StringComparer.OrdinalIgnoreCase)
    {
        ["domingo"] = 0,
        ["segunda"] = 1,
        ["terca"] = 2,
        ["terça"] = 2,
        ["quarta"] = 3,
        ["quinta"] = 4,
        ["sexta"] = 5,
        ["sabado"] = 6,
        ["sábado"] = 6,
    };

    private static readonly string[] DayNames =
        ["domingo", "segunda", "terca", "quarta", "quinta", "sexta", "sabado"];

    /// <summary>
    /// Normaliza o hoursJson recebido no PUT (S6, integração front↔BFF).
    /// O front envia hoursJson como OBJETO com chaves por nome
    /// ({"domingo":null, "segunda":{"open":"18:00","close":"23:00"}, ...});
    /// o armazenamento canônico usa chaves numéricas {"0":{...},...}.
    /// Aceita também a string canônica (formato dos testes e do PUT direto).
    /// Retorna (Normalized, Error): Normalized null = campo ausente (não
    /// altera); "" = limpar (objeto vazio ou todos os dias null = sem janelas,
    /// vale só IsOpen/IsPaused); string canônica = gravar. Error != null →
    /// 400 invalid_hours.
    /// </summary>
    public static (string? Normalized, string? Error) NormalizeHoursJson(JsonElement? element)
    {
        if (element is null || element.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return (null, null);
        if (element.Value.ValueKind == JsonValueKind.String)
        {
            var s = element.Value.GetString();
            if (string.IsNullOrWhiteSpace(s)) return ("", null);
            var err = ValidateHoursJson(s);
            return err is null ? (s.Trim(), null) : (null, err);
        }
        if (element.Value.ValueKind != JsonValueKind.Object)
            return (null, "hoursJson inválido: use string {\"0\":{\"open\":\"18:00\",\"close\":\"23:00\"},...} ou objeto {\"domingo\":{\"open\":\"18:00\",\"close\":\"23:00\"},...}.");
        var hours = new Dictionary<int, (TimeOnly Open, TimeOnly Close)>();
        foreach (var prop in element.Value.EnumerateObject())
        {
            if (!int.TryParse(prop.Name, out var day) && !NamedDays.TryGetValue(prop.Name, out day))
                return (null, $"hoursJson inválido: dia desconhecido \"{prop.Name}\".");
            if (day < 0 || day > 6)
                return (null, $"hoursJson inválido: dia fora de 0–6 (\"{prop.Name}\").");
            if (prop.Value.ValueKind == JsonValueKind.Null) continue; // dia fechado
            if (!TryParseWindow(prop.Value, out var window))
                return (null, "hoursJson inválido: cada dia é {\"open\":\"HH:mm\",\"close\":\"HH:mm\"} ou null, com open < close.");
            hours[day] = window;
        }
        if (hours.Count == 0) return ("", null); // sem janelas = limpar
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (day, window) in hours.OrderBy(kv => kv.Key))
            {
                writer.WritePropertyName(day.ToString(CultureInfo.InvariantCulture));
                writer.WriteStartObject();
                writer.WriteString("open", window.Open.ToString("HH:mm", CultureInfo.InvariantCulture));
                writer.WriteString("close", window.Close.ToString("HH:mm", CultureInfo.InvariantCulture));
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }
        return (Encoding.UTF8.GetString(stream.ToArray()), null);
    }

    /// <summary>
    /// Converte o HoursJson armazenado (chaves numéricas) p/ o formato por nome
    /// do front ({"domingo":{"open":"18:00","close":"23:00"}, "segunda":null, ...}).
    /// Null quando a loja não tem janelas por dia.
    /// </summary>
    public static Dictionary<string, Dictionary<string, string>?>? ToNamedHoursJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        if (!TryParseHours(json, out var hours)) return null;
        var result = new Dictionary<string, Dictionary<string, string>?>();
        for (var day = 0; day < 7; day++)
        {
            result[DayNames[day]] = hours.TryGetValue(day, out var w)
                ? new Dictionary<string, string>
                {
                    ["open"] = w.Open.ToString("HH:mm", CultureInfo.InvariantCulture),
                    ["close"] = w.Close.ToString("HH:mm", CultureInfo.InvariantCulture),
                }
                : null;
        }
        return result;
    }

    /// <summary>
    /// Valida o HoursJson p/ escrita: null/vazio = sem janelas (ok — limpa);
    /// senão exige o formato {"0":{"open":"18:00","close":"23:00"},...} com
    /// dias 0–6 (0=domingo), horários HH:mm e open &lt; close.
    /// Retorna a mensagem de erro ou null (válido).
    /// </summary>
    public static string? ValidateHoursJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        return TryParseHours(json, out _)
            ? null
            : "hoursJson inválido: use {\"0\":{\"open\":\"18:00\",\"close\":\"23:00\"},...} com dias 0–6 (0=domingo), horários HH:mm e open < close.";
    }

    /// <summary>Fila da loja: pedidos ativos (confirmed/preparing/ready/out_for_delivery).</summary>
    public static Task<int> QueueLengthAsync(AppDbContext db, string storeId, CancellationToken ct) =>
        db.Orders.CountAsync(o => o.StoreId == storeId
            && (o.Status == OrderStatuses.Confirmed || o.Status == OrderStatuses.Preparing
                || o.Status == OrderStatuses.Ready || o.Status == OrderStatuses.OutForDelivery), ct);

    /// <summary>Loja em pico (fila >= limiar provisório).</summary>
    public static bool IsPeak(int queueLength) => queueLength >= PeakQueueThreshold;
}

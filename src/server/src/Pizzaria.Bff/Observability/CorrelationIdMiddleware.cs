using Serilog.Context;

namespace Pizzaria.Bff.Observability;

/// <summary>
/// Middleware de CorrelationId (US-006 / PIZ-19): lê X-Correlation-Id ou gera um GUID,
/// propaga no escopo de log (Serilog LogContext) e devolve o mesmo valor no response.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers.TryGetValue(HeaderName, out var value)
            && !string.IsNullOrWhiteSpace(value)
            ? value.ToString() : Guid.NewGuid().ToString();
        context.Items[HeaderName] = correlationId;
        context.Response.Headers[HeaderName] = correlationId;
        using (LogContext.PushProperty("CorrelationId", correlationId))
        {
            logger.LogDebug("Request {Method} {Path} CorrelationId={CorrelationId}",
                context.Request.Method, context.Request.Path, correlationId);
            await next(context);
        }
    }
}

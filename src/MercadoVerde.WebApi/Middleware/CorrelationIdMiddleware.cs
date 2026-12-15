using System.Diagnostics;
using System.Text.RegularExpressions;

namespace MercadoVerde.WebApi.Middleware;

/// <summary>
/// Asigna un identificador de correlación (<c>X-Correlation-Id</c>) a cada petición HTTP
/// para correlacionar todos los logs generados durante su procesamiento y devolverlo al cliente.
/// </summary>
public partial class CorrelationIdMiddleware
{
    public const string HeaderName = "X-Correlation-Id";
    private const int MaxLength = 64;

    private readonly RequestDelegate _next;
    private readonly ILogger<CorrelationIdMiddleware> _logger;

    public CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ObtenerOGenerarCorrelationId(context.Request.Headers);

        context.TraceIdentifier = correlationId;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using var scope = _logger.BeginScope(new Dictionary<string, object>
        {
            ["CorrelationId"] = correlationId
        });

        var inicio = Stopwatch.GetTimestamp();
        _logger.LogInformation(
            "Inicio petición {Method} {Path} CorrelationId={CorrelationId}",
            context.Request.Method,
            context.Request.Path,
            correlationId);

        try
        {
            await _next(context);

            var duracionMs = Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;
            _logger.LogInformation(
                "Fin petición {Method} {Path} Status={StatusCode} DuracionMs={DuracionMs:0.0} CorrelationId={CorrelationId}",
                context.Request.Method,
                context.Request.Path,
                context.Response.StatusCode,
                duracionMs,
                correlationId);
        }
        catch (Exception ex)
        {
            var duracionMs = Stopwatch.GetElapsedTime(inicio).TotalMilliseconds;
            _logger.LogError(
                ex,
                "Error no controlado en {Method} {Path} DuracionMs={DuracionMs:0.0} CorrelationId={CorrelationId}",
                context.Request.Method,
                context.Request.Path,
                duracionMs,
                correlationId);
            throw;
        }
    }

    private static string ObtenerOGenerarCorrelationId(IHeaderDictionary headers)
    {
        var recibido = headers[HeaderName].FirstOrDefault()?.Trim();
        if (!string.IsNullOrEmpty(recibido)
            && recibido.Length <= MaxLength
            && FormatoSeguroRegex().IsMatch(recibido))
        {
            return recibido;
        }

        return Guid.NewGuid().ToString("N");
    }

    // Previene inyección de logs (CRLF) y caracteres de control en headers entrantes.
    [GeneratedRegex("^[a-zA-Z0-9._-]+$")]
    private static partial Regex FormatoSeguroRegex();
}

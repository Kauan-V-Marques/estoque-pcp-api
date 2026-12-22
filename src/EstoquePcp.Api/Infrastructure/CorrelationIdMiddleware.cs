using System.Diagnostics;
using Microsoft.Extensions.Primitives;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>
/// Propaga o cabeçalho X-Correlation-Id (ou gera um), devolve na resposta, coloca no escopo dos logs
/// e registra um log estruturado por requisição com método, rota, status e duração.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-Id";
    private const string ItemKey = "CorrelationId";

    public static string? Get(HttpContext context) => context.Items[ItemKey] as string;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = Sanitize(context.Request.Headers[HeaderName])
                            ?? Activity.Current?.TraceId.ToHexString()
                            ?? Guid.NewGuid().ToString("N");
        context.Items[ItemKey] = correlationId;
        // OnStarting: o tratador de exceções limpa os cabeçalhos antes de escrever o erro
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using var scope = logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId });
        var started = Stopwatch.GetTimestamp();
        try
        {
            await next(context);
        }
        finally
        {
            logger.LogInformation(
                "HTTP {Method} {Path} responded {StatusCode} in {ElapsedMs} ms",
                context.Request.Method,
                context.Request.Path.Value,
                context.Response.StatusCode,
                Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1));
        }
    }

    /// <summary>Aceita só ids curtos com letras, dígitos, '-', '_' e '.', para não abrir espaço a injeção em logs.</summary>
    public static string? Sanitize(StringValues values)
    {
        var value = values.ToString().Trim();
        if (value.Length is 0 or > 64)
            return null;
        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.'))
                return null;
        }
        return value;
    }
}

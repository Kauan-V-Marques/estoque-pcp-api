using EstoquePcp.Api.Domain;
using Microsoft.Extensions.Primitives;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>ETags fortes a partir da coluna version ("3"), usados em If-Match (PUT) e If-None-Match (GET).</summary>
public static class ETags
{
    public static string For(int version) => $"\"{version}\"";

    /// <summary>True quando algum valor do If-None-Match corresponde ao ETag atual (ou é "*").</summary>
    public static bool Matches(StringValues header, string etag) =>
        header
            .SelectMany(value => (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            .Any(candidate => candidate == "*" || candidate == etag || candidate == $"W/{etag}");

    /// <summary>Versão esperada informada em If-Match; null quando o cabeçalho não foi enviado.</summary>
    public static int? ParseVersion(StringValues ifMatch)
    {
        var text = ifMatch.ToString().Trim();
        if (text.Length == 0)
            return null;
        if (text.StartsWith("W/", StringComparison.Ordinal))
            text = text[2..];

        if (int.TryParse(text.Trim('"'), out var version) && version > 0)
            return version;

        throw new RequestValidationException(new Dictionary<string, string[]>
        {
            ["If-Match"] = ["Send the ETag returned by GET, e.g. If-Match: \"3\"."]
        });
    }
}

namespace EstoquePcp.Api.Domain;

/// <summary>
/// Ordenação vinda da query string ("name" ou "-name" para decrescente), validada contra uma lista
/// de campos permitidos e convertida para SQL. Nunca concatena texto do cliente na consulta.
/// </summary>
public static class SortSpec
{
    public static string ToOrderBy(string? sort, string defaultSort, IReadOnlyDictionary<string, string> columns, string tieBreaker)
    {
        var text = string.IsNullOrWhiteSpace(sort) ? defaultSort : sort.Trim();
        var descending = text.StartsWith('-');
        var field = descending ? text[1..] : text;

        if (!columns.TryGetValue(field, out var column))
        {
            var allowed = string.Join(", ", columns.Keys.Order(StringComparer.Ordinal));
            throw new RequestValidationException(new Dictionary<string, string[]>
            {
                ["sort"] = [$"Unsupported sort '{text}'. Allowed: {allowed} (prefix with '-' for descending)."]
            });
        }

        var direction = descending ? "DESC" : "ASC";
        return $"{column} {direction}, {tieBreaker} {direction}";
    }
}

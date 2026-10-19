using System.Text.Json;

namespace EstoquePcp.Api.Domain;

public enum ProductType { RawMaterial, FinishedGood }

public enum MovementType { In, Out }

public enum ProductionOrderStatus { Planned, InProgress, Completed, Cancelled }

/// <summary>Converte enums para o formato usado no banco e no JSON (snake_case: "raw_material").</summary>
public static class EnumText
{
    public static string ToText<T>(T value) where T : struct, Enum =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());

    public static T Parse<T>(string text) where T : struct, Enum =>
        Enum.Parse<T>(text.Replace("_", string.Empty), ignoreCase: true);

    /// <summary>Lê um filtro opcional da query string ("in_progress"); texto inválido gera erro 400.</summary>
    public static T? ParseFilter<T>(string? text, string field) where T : struct, Enum
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = text.Trim().ToLowerInvariant();
        foreach (var value in Enum.GetValues<T>())
        {
            if (ToText(value) == normalized)
                return value;
        }

        var allowed = string.Join(", ", Enum.GetValues<T>().Select(ToText));
        throw new RequestValidationException(new Dictionary<string, string[]>
        {
            [field] = [$"Invalid value. Allowed: {allowed}."]
        });
    }
}

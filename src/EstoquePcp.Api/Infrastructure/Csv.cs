using System.Globalization;
using System.Text;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>Monta arquivos CSV (RFC 4180) com números no formato invariável, prontos para Excel, Power BI ou pandas.</summary>
public static class Csv
{
    public static string Build(IEnumerable<string> header, IEnumerable<IEnumerable<object?>> rows)
    {
        var builder = new StringBuilder();
        AppendLine(builder, header);
        foreach (var row in rows)
            AppendLine(builder, row);
        return builder.ToString();
    }

    public static string Escape(object? value)
    {
        var text = value switch
        {
            null => string.Empty,
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty
        };

        return text.IndexOfAny([',', '"', '\n', '\r']) >= 0
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;
    }

    private static void AppendLine(StringBuilder builder, IEnumerable<object?> values)
    {
        builder.AppendJoin(',', values.Select(Escape));
        builder.Append("\r\n");
    }
}

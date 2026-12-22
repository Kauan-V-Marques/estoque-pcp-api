namespace EstoquePcp.Api.Domain;

public sealed record ConsumptionLine(int ProductId, string Sku, string Name, decimal ConsumedQuantity, decimal ConsumptionValue);

public sealed record AbcItem(
    int ProductId,
    string Sku,
    string Name,
    decimal ConsumedQuantity,
    decimal ConsumptionValue,
    decimal SharePercent,
    decimal CumulativePercent,
    string Class);

/// <summary>Cálculos dos relatórios de estoque, sem acesso a banco (fáceis de testar).</summary>
public static class InventoryAnalytics
{
    /// <summary>Itens que, somados, chegam a 80% do valor consumido são classe A; até 95%, classe B; o resto, C.</summary>
    public const decimal ClassALimit = 0.80m;
    public const decimal ClassBLimit = 0.95m;

    /// <summary>
    /// Curva ABC por valor consumido. Um item é classificado pela participação acumulada dos itens
    /// <em>antes</em> dele, então o item de maior valor é sempre A, mesmo que sozinho passe de 80%.
    /// Itens sem consumo ficam de fora.
    /// </summary>
    public static IReadOnlyList<AbcItem> ClassifyAbc(IEnumerable<ConsumptionLine> lines)
    {
        var ordered = lines
            .Where(l => l.ConsumptionValue > 0)
            .OrderByDescending(l => l.ConsumptionValue)
            .ThenBy(l => l.Sku, StringComparer.Ordinal)
            .ToList();

        var total = ordered.Sum(l => l.ConsumptionValue);
        var result = new List<AbcItem>(ordered.Count);
        var cumulative = 0m;

        foreach (var line in ordered)
        {
            var shareBefore = cumulative / total;
            cumulative += line.ConsumptionValue;
            var abcClass = shareBefore < ClassALimit ? "A" : shareBefore < ClassBLimit ? "B" : "C";

            result.Add(new AbcItem(
                line.ProductId, line.Sku, line.Name, line.ConsumedQuantity, line.ConsumptionValue,
                SharePercent: Math.Round(line.ConsumptionValue / total * 100, 2),
                CumulativePercent: Math.Round(cumulative / total * 100, 2),
                abcClass));
        }
        return result;
    }

    /// <summary>
    /// Cobertura do estoque em dias: saldo atual dividido pelo consumo médio diário do período.
    /// Sem consumo no período a cobertura é indefinida (null).
    /// </summary>
    public static decimal? DaysOfCover(decimal onHand, decimal consumedInPeriod, int periodDays)
    {
        if (periodDays <= 0)
            throw new ArgumentOutOfRangeException(nameof(periodDays), "The period must have at least one day.");
        if (consumedInPeriod <= 0)
            return null;

        return Math.Round(Math.Max(onHand, 0) / (consumedInPeriod / periodDays), 1);
    }

    /// <summary>
    /// Sugestão de compra do relatório de estoque baixo: repor até o dobro do mínimo.
    /// Produto sem mínimo configurado (0) não tem ponto de reposição, então não há sugestão.
    /// </summary>
    public static decimal ReorderSuggestion(decimal onHand, decimal minQuantity) =>
        minQuantity <= 0 ? 0 : Math.Max(minQuantity * 2 - Math.Max(onHand, 0), 0);
}

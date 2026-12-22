namespace EstoquePcp.Api.Domain;

public sealed record BomLine(int ComponentId, string Sku, string Name, decimal QuantityPerUnit, decimal Available, decimal UnitCost);

public sealed record MaterialRequirement(int ComponentId, string Sku, string Name, decimal Required, decimal Available, decimal Shortage);

/// <summary>Regras de ciclo de vida e de consumo de materiais da ordem de produção.</summary>
public static class ProductionOrderRules
{
    public static void EnsureCanStart(ProductionOrderStatus status)
    {
        if (status != ProductionOrderStatus.Planned)
            throw new BusinessRuleException($"Only planned orders can be started (current status: {EnumText.ToText(status)}).");
    }

    public static void EnsureCanComplete(ProductionOrderStatus status)
    {
        if (status != ProductionOrderStatus.InProgress)
            throw new BusinessRuleException($"Only orders in progress can be completed (current status: {EnumText.ToText(status)}).");
    }

    public static void EnsureCanCancel(ProductionOrderStatus status)
    {
        if (status is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled)
            throw new BusinessRuleException($"Order is already {EnumText.ToText(status)} and cannot be cancelled.");
    }

    public static IReadOnlyList<MaterialRequirement> CalculateRequirements(decimal orderQuantity, IEnumerable<BomLine> bom) =>
        bom.Select(line =>
            {
                var required = line.QuantityPerUnit * orderQuantity;
                return new MaterialRequirement(
                    line.ComponentId, line.Sku, line.Name, required, line.Available,
                    Shortage: Math.Max(0, required - line.Available));
            })
            .ToList();

    public static decimal MaterialCost(decimal orderQuantity, IEnumerable<BomLine> bom) =>
        Math.Round(bom.Sum(line => line.QuantityPerUnit * orderQuantity * line.UnitCost), 2);

    /// <summary>
    /// Custo médio ponderado depois de uma entrada: (estoque atual x custo atual + custo do lote) / estoque final.
    /// Sem estoque anterior (ou com saldo zerado), o custo passa a ser simplesmente o do lote.
    /// </summary>
    public static decimal WeightedAverageCost(decimal currentQuantity, decimal currentUnitCost, decimal addedQuantity, decimal addedTotalCost)
    {
        if (addedQuantity <= 0)
            throw new ArgumentOutOfRangeException(nameof(addedQuantity), "Added quantity must be positive.");

        var stock = Math.Max(currentQuantity, 0m);
        return Math.Round((stock * currentUnitCost + addedTotalCost) / (stock + addedQuantity), 4);
    }
}

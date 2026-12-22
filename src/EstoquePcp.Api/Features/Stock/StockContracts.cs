using EstoquePcp.Api.Domain;

namespace EstoquePcp.Api.Features.Stock;

/// <summary>
/// Entrada ou saída de estoque. Em entradas, <paramref name="UnitCost"/> (opcional) é o preço pago por unidade
/// e atualiza o custo médio ponderado do produto; sem ele, a entrada é valorizada pelo custo atual.
/// </summary>
public sealed record MovementRequest(int ProductId, MovementType? Type, decimal Quantity, string? Reason, decimal? UnitCost = null);

public sealed record MovementResult(
    long MovementId,
    int ProductId,
    MovementType Type,
    decimal Quantity,
    decimal NewQuantity,
    decimal UnitCost);

public sealed record LowStockItem(
    int Id,
    string Sku,
    string Name,
    string Unit,
    decimal Quantity,
    decimal MinQuantity,
    decimal SuggestedPurchase);

public sealed record ValuationLine(ProductType Type, int Products, decimal TotalValue);

public sealed record ValuationReport(IReadOnlyList<ValuationLine> ByType, decimal TotalValue);

public sealed record LedgerEntry(
    long Id,
    int ProductId,
    string ProductSku,
    string ProductName,
    MovementType Type,
    decimal Quantity,
    decimal UnitCost,
    decimal TotalCost,
    string Reason,
    int? ProductionOrderId,
    DateTime CreatedAt);

/// <summary>Filtros da consulta de movimentos (todos opcionais).</summary>
public sealed record LedgerFilter(int? ProductId, MovementType? Type, int? ProductionOrderId, DateOnly? From, DateOnly? To);

public sealed record MaterialRequirementLine(
    int ComponentId,
    string Sku,
    string Name,
    string Unit,
    decimal GrossRequirement,
    decimal OnHand,
    decimal NetRequirement,
    int OpenOrders,
    decimal EstimatedPurchaseCost);

public sealed record MaterialRequirementsReport(
    IReadOnlyList<MaterialRequirementLine> Components,
    int ComponentsShort,
    decimal EstimatedPurchaseCost);

public sealed record AbcReport(DateOnly From, DateOnly To, decimal TotalConsumptionValue, IReadOnlyList<AbcItem> Items);

public sealed record TurnoverLine(
    int ProductId,
    string Sku,
    string Name,
    string Unit,
    decimal QuantityIn,
    decimal QuantityOut,
    decimal OnHand,
    decimal AverageDailyConsumption,
    decimal? DaysOfCover);

public sealed record TurnoverReport(DateOnly From, DateOnly To, int Days, IReadOnlyList<TurnoverLine> Products);

internal sealed class LedgerRow
{
    public long Id { get; init; }
    public int ProductId { get; init; }
    public string ProductSku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public string Type { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
    public string Reason { get; init; } = "";
    public int? ProductionOrderId { get; init; }
    public DateTime CreatedAt { get; init; }

    public LedgerEntry ToEntry() =>
        new(Id, ProductId, ProductSku, ProductName, EnumText.Parse<MovementType>(Type), Quantity, UnitCost,
            Math.Round(Quantity * UnitCost, 2), Reason, ProductionOrderId, CreatedAt);
}

internal sealed class LowStockRow
{
    public int Id { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal MinQuantity { get; init; }
}

internal sealed class RequirementRow
{
    public int ComponentId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal GrossRequirement { get; init; }
    public decimal OnHand { get; init; }
    public decimal UnitCost { get; init; }
    public long OpenOrders { get; init; }
}

internal sealed class ConsumptionRow
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public decimal ConsumedQuantity { get; init; }
    public decimal ConsumptionValue { get; init; }
}

internal sealed class TurnoverRow
{
    public int ProductId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal QuantityIn { get; init; }
    public decimal QuantityOut { get; init; }
    public decimal OnHand { get; init; }
}

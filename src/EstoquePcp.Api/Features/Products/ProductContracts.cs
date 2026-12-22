using EstoquePcp.Api.Domain;

namespace EstoquePcp.Api.Features.Products;

public sealed record CreateProductRequest(
    string? Sku,
    string? Name,
    ProductType? Type,
    string? Unit,
    decimal UnitCost,
    decimal MinQuantity);

public sealed record UpdateProductRequest(string? Name, string? Unit, decimal UnitCost, decimal MinQuantity);

public sealed record ProductResponse(
    int Id,
    string Sku,
    string Name,
    ProductType Type,
    string Unit,
    decimal UnitCost,
    decimal Quantity,
    decimal MinQuantity,
    bool BelowMinimum,
    int Version,
    DateTime CreatedAt,
    DateTime UpdatedAt);

/// <summary>Filtros da listagem de produtos (todos opcionais).</summary>
public sealed record ProductListQuery(ProductType? Type, string? Search, bool BelowMinimum, string? Sort);

public sealed record BomItemRequest(int ComponentId, decimal Quantity);

public sealed record BomItemResponse(int ComponentId, string Sku, string Name, string Unit, decimal Quantity, decimal UnitCost);

public sealed record MovementResponse(
    long Id,
    MovementType Type,
    decimal Quantity,
    decimal UnitCost,
    string Reason,
    int? ProductionOrderId,
    DateTime CreatedAt);

internal sealed class ProductRow
{
    public int Id { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Type { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal UnitCost { get; init; }
    public decimal Quantity { get; init; }
    public decimal MinQuantity { get; init; }
    public int Version { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime UpdatedAt { get; init; }

    public ProductType ProductType => EnumText.Parse<ProductType>(Type);

    public ProductResponse ToResponse() =>
        new(Id, Sku, Name, ProductType, Unit, UnitCost, Quantity, MinQuantity, MinQuantity > 0 && Quantity <= MinQuantity,
            Version, CreatedAt, UpdatedAt);
}

internal sealed class MovementRow
{
    public long Id { get; init; }
    public string Type { get; init; } = "";
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
    public string Reason { get; init; } = "";
    public int? ProductionOrderId { get; init; }
    public DateTime CreatedAt { get; init; }

    public MovementResponse ToResponse() =>
        new(Id, EnumText.Parse<MovementType>(Type), Quantity, UnitCost, Reason, ProductionOrderId, CreatedAt);
}

using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.Products;
using MySqlConnector;

namespace EstoquePcp.Api.Features.Stock;

public sealed record MovementRequest(int ProductId, MovementType? Type, decimal Quantity, string? Reason);

public sealed record MovementResult(long MovementId, int ProductId, MovementType Type, decimal Quantity, decimal NewQuantity);

public sealed record LowStockItem(int Id, string Sku, string Name, string Unit, decimal Quantity, decimal MinQuantity, decimal SuggestedPurchase);

public sealed record ValuationLine(ProductType Type, int Products, decimal TotalValue);

public sealed record ValuationReport(IReadOnlyList<ValuationLine> ByType, decimal TotalValue);

public sealed class StockService(Db db)
{
    public async Task<MovementResult> RegisterMovementAsync(MovementRequest request, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var current = await LockQuantityAsync(connection, transaction, request.ProductId)
                      ?? throw new NotFoundException($"Product {request.ProductId} not found.");

        var type = request.Type!.Value;
        var delta = type == MovementType.In ? request.Quantity : -request.Quantity;

        if (current + delta < 0)
            throw new BusinessRuleException(
                "Insufficient stock for this movement.",
                new { available = current, requested = request.Quantity });

        var movementId = await ApplyMovementAsync(connection, transaction, request.ProductId, delta, request.Reason!.Trim(), null);
        await transaction.CommitAsync(ct);

        return new MovementResult(movementId, request.ProductId, type, request.Quantity, current + delta);
    }

    public async Task<IReadOnlyList<LowStockItem>> LowStockAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var items = await connection.QueryAsync<LowStockItem>(
            """
            SELECT id, sku, name, unit, quantity, min_quantity AS MinQuantity,
                   GREATEST(min_quantity * 2 - quantity, 0) AS SuggestedPurchase
              FROM products
             WHERE quantity <= min_quantity
             ORDER BY (quantity / NULLIF(min_quantity, 0)), name
            """);
        return items.ToList();
    }

    public async Task<ValuationReport> ValuationAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<(string Type, long Products, decimal TotalValue)>(
            """
            SELECT type, COUNT(*), COALESCE(ROUND(SUM(quantity * unit_cost), 2), 0)
              FROM products
             GROUP BY type
             ORDER BY type
            """);

        var lines = rows.Select(r => new ValuationLine(EnumText.Parse<ProductType>(r.Type), (int)r.Products, r.TotalValue)).ToList();
        return new ValuationReport(lines, lines.Sum(l => l.TotalValue));
    }

    /// <summary>Lê a quantidade travando a linha até o fim da transação (evita duas saídas simultâneas).</summary>
    internal static Task<decimal?> LockQuantityAsync(MySqlConnection connection, MySqlTransaction transaction, int productId) =>
        connection.QuerySingleOrDefaultAsync<decimal?>(
            "SELECT quantity FROM products WHERE id = @productId FOR UPDATE", new { productId }, transaction);

    /// <summary>Atualiza o saldo e grava o histórico. delta positivo = entrada, negativo = saída.</summary>
    internal static async Task<long> ApplyMovementAsync(
        MySqlConnection connection, MySqlTransaction transaction,
        int productId, decimal delta, string reason, int? productionOrderId)
    {
        await connection.ExecuteAsync(
            "UPDATE products SET quantity = quantity + @delta WHERE id = @productId",
            new { productId, delta }, transaction);

        return await connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO stock_movements (product_id, type, quantity, reason, production_order_id)
            VALUES (@productId, @type, @quantity, @reason, @productionOrderId);
            SELECT LAST_INSERT_ID();
            """,
            new
            {
                productId,
                type = EnumText.ToText(delta > 0 ? MovementType.In : MovementType.Out),
                quantity = Math.Abs(delta),
                reason,
                productionOrderId
            },
            transaction);
    }
}

public static class StockEndpoints
{
    public static IEndpointRouteBuilder MapStockEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stock").WithTags("Stock");

        group.MapPost("/movements", async (MovementRequest request, StockService service, CancellationToken ct) =>
            {
                new Validator()
                    .Check(request.ProductId > 0, "productId", "Product is required.")
                    .Check(request.Type is not null, "type", "Type must be 'in' or 'out'.")
                    .Check(request.Quantity > 0, "quantity", "Quantity must be positive.")
                    .Check(!string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Trim().Length <= 200, "reason", "Reason is required (max 200 characters).")
                    .ThrowIfInvalid();

                return TypedResults.Ok(await service.RegisterMovementAsync(request, ct));
            })
            .WithSummary("Registers a stock entry or exit (purchase, sale, adjustment, scrap...).");

        group.MapGet("/low", async (StockService service, CancellationToken ct) =>
                TypedResults.Ok(await service.LowStockAsync(ct)))
            .WithSummary("Products at or below the minimum quantity, with a purchase suggestion.");

        group.MapGet("/valuation", async (StockService service, CancellationToken ct) =>
                TypedResults.Ok(await service.ValuationAsync(ct)))
            .WithSummary("Inventory value (quantity x unit cost) by product type.");

        return app;
    }
}

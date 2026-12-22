using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Infrastructure;
using MySqlConnector;

namespace EstoquePcp.Api.Features.Stock;

/// <summary>Saldo e custo de um produto lidos com a linha travada.</summary>
internal sealed class StockSnapshot
{
    public decimal Quantity { get; init; }
    public decimal UnitCost { get; init; }
}

public sealed class StockService(Db db, EstoqueMetrics metrics)
{
    public async Task<MovementResult> RegisterMovementAsync(MovementRequest request, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var stock = await LockStockAsync(connection, transaction, request.ProductId)
                    ?? throw new NotFoundException($"Product {request.ProductId} not found.");

        var type = request.Type!.Value;
        var delta = type == MovementType.In ? request.Quantity : -request.Quantity;

        if (stock.Quantity + delta < 0)
            throw new BusinessRuleException(
                "Insufficient stock for this movement.",
                new { available = stock.Quantity, requested = request.Quantity });

        // Entrada com preço de compra: o custo do produto vira a média ponderada entre o saldo e o lote comprado
        var movementCost = stock.UnitCost;
        var productCost = stock.UnitCost;
        if (type == MovementType.In && request.UnitCost is { } purchaseCost)
        {
            movementCost = Math.Round(purchaseCost, 4);
            productCost = ProductionOrderRules.WeightedAverageCost(
                stock.Quantity, stock.UnitCost, request.Quantity, request.Quantity * movementCost);
            await connection.ExecuteAsync(
                "UPDATE products SET unit_cost = @productCost, version = version + 1 WHERE id = @productId",
                new { productCost, productId = request.ProductId }, transaction);
        }

        var movementId = await ApplyMovementAsync(
            connection, transaction, request.ProductId, delta, request.Reason!.Trim(), null, movementCost);
        await transaction.CommitAsync(ct);
        metrics.MovementRegistered(type, "manual");

        return new MovementResult(movementId, request.ProductId, type, request.Quantity, stock.Quantity + delta, productCost);
    }

    /// <summary>
    /// Produtos no ponto de reposição ou abaixo dele. Só entram produtos com mínimo configurado:
    /// sem mínimo (0) não existe ponto de reposição, e a necessidade desses itens para ordens abertas
    /// aparece no relatório de necessidade de materiais.
    /// </summary>
    public async Task<IReadOnlyList<LowStockItem>> LowStockAsync(CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<LowStockRow>(
            """
            SELECT id, sku, name, unit, quantity, min_quantity
              FROM products
             WHERE min_quantity > 0
               AND quantity <= min_quantity
             ORDER BY quantity / min_quantity, name
            """);

        return rows
            .Select(r => new LowStockItem(r.Id, r.Sku, r.Name, r.Unit, r.Quantity, r.MinQuantity,
                InventoryAnalytics.ReorderSuggestion(r.Quantity, r.MinQuantity)))
            .ToList();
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

    /// <summary>Lê saldo e custo travando a linha até o fim da transação (evita duas saídas simultâneas).</summary>
    internal static Task<StockSnapshot?> LockStockAsync(MySqlConnection connection, MySqlTransaction transaction, int productId) =>
        connection.QuerySingleOrDefaultAsync<StockSnapshot?>(
            "SELECT quantity, unit_cost FROM products WHERE id = @productId FOR UPDATE", new { productId }, transaction);

    /// <summary>
    /// Atualiza o saldo e grava o histórico com o custo unitário do movimento.
    /// delta positivo = entrada, negativo = saída.
    /// </summary>
    internal static async Task<long> ApplyMovementAsync(
        MySqlConnection connection, MySqlTransaction transaction,
        int productId, decimal delta, string reason, int? productionOrderId, decimal unitCost)
    {
        await connection.ExecuteAsync(
            "UPDATE products SET quantity = quantity + @delta, version = version + 1 WHERE id = @productId",
            new { productId, delta }, transaction);

        return await connection.ExecuteScalarAsync<long>(
            """
            INSERT INTO stock_movements (product_id, type, quantity, unit_cost, reason, production_order_id)
            VALUES (@productId, @type, @quantity, @unitCost, @reason, @productionOrderId);
            SELECT LAST_INSERT_ID();
            """,
            new
            {
                productId,
                type = EnumText.ToText(delta > 0 ? MovementType.In : MovementType.Out),
                quantity = Math.Abs(delta),
                unitCost = Math.Round(unitCost, 4),
                reason,
                productionOrderId
            },
            transaction);
    }
}

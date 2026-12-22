using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Infrastructure;

namespace EstoquePcp.Api.Features.Stock;

/// <summary>Consultas analíticas sobre o histórico de movimentos e as ordens de produção abertas.</summary>
public sealed class StockReportService(Db db)
{
    /// <summary>Limite de linhas da exportação CSV (o filtro por período deve ser usado para recortes maiores).</summary>
    public const int MaxExportRows = 50_000;

    private const string LedgerFrom = """
          FROM stock_movements m
          JOIN products p ON p.id = m.product_id
         WHERE (@productId IS NULL OR m.product_id = @productId)
           AND (@type IS NULL OR m.type = @type)
           AND (@orderId IS NULL OR m.production_order_id = @orderId)
           AND (@start IS NULL OR m.created_at >= @start)
           AND (@end IS NULL OR m.created_at < @end)
        """;

    private const string LedgerColumns = """
        SELECT m.id, m.product_id, p.sku AS ProductSku, p.name AS ProductName, m.type, m.quantity,
               m.unit_cost, m.reason, m.production_order_id, m.created_at
        """;

    public async Task<PagedResult<LedgerEntry>> LedgerAsync(LedgerFilter filter, PageRequest page, CancellationToken ct)
    {
        var parameters = LedgerParameters(filter);
        parameters.Add("limit", page.PageSize);
        parameters.Add("offset", page.Offset);

        await using var connection = await db.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            $"""
             {LedgerColumns}
             {LedgerFrom}
              ORDER BY m.created_at DESC, m.id DESC
              LIMIT @limit OFFSET @offset;
             SELECT COUNT(*)
             {LedgerFrom};
             """,
            parameters, cancellationToken: ct));

        var items = (await results.ReadAsync<LedgerRow>()).Select(r => r.ToEntry()).ToList();
        var total = await results.ReadSingleAsync<long>();
        return PagedResult<LedgerEntry>.Create(items, page, total);
    }

    /// <summary>Movimentos em CSV, do mais antigo para o mais novo (ordem natural para carga em planilha ou BI).</summary>
    public async Task<string> LedgerCsvAsync(LedgerFilter filter, CancellationToken ct)
    {
        var parameters = LedgerParameters(filter);
        parameters.Add("limit", MaxExportRows);

        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<LedgerRow>(new CommandDefinition(
            $"""
             {LedgerColumns}
             {LedgerFrom}
              ORDER BY m.created_at, m.id
              LIMIT @limit
             """,
            parameters, cancellationToken: ct));

        return Csv.Build(
            ["id", "created_at", "product_id", "sku", "product_name", "type", "quantity", "unit_cost", "total_cost", "reason", "production_order_id"],
            rows.Select(r => r.ToEntry()).Select(e => new object?[]
            {
                e.Id, e.CreatedAt, e.ProductId, e.ProductSku, e.ProductName, EnumText.ToText(e.Type),
                e.Quantity, e.UnitCost, e.TotalCost, e.Reason, e.ProductionOrderId
            }));
    }

    /// <summary>
    /// Necessidade de materiais (MRP simplificado): soma o consumo previsto de todas as ordens planejadas
    /// e em andamento, compara com o saldo e calcula a necessidade líquida de compra.
    /// </summary>
    public async Task<MaterialRequirementsReport> MaterialRequirementsAsync(bool shortagesOnly, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<RequirementRow>(new CommandDefinition(
            """
            SELECT p.id AS ComponentId, p.sku, p.name, p.unit,
                   SUM(b.quantity * o.quantity) AS GrossRequirement,
                   p.quantity AS OnHand, p.unit_cost AS UnitCost,
                   COUNT(DISTINCT o.id) AS OpenOrders
              FROM production_orders o
              JOIN bom_items b ON b.product_id = o.product_id
              JOIN products p ON p.id = b.component_id
             WHERE o.status IN ('planned', 'in_progress')
             GROUP BY p.id, p.sku, p.name, p.unit, p.quantity, p.unit_cost
             ORDER BY p.name
            """,
            cancellationToken: ct));

        var lines = rows
            .Select(r =>
            {
                var net = Math.Max(r.GrossRequirement - r.OnHand, 0);
                return new MaterialRequirementLine(r.ComponentId, r.Sku, r.Name, r.Unit, r.GrossRequirement, r.OnHand,
                    net, (int)r.OpenOrders, Math.Round(net * r.UnitCost, 2));
            })
            .Where(l => !shortagesOnly || l.NetRequirement > 0)
            .ToList();

        return new MaterialRequirementsReport(
            lines, lines.Count(l => l.NetRequirement > 0), lines.Sum(l => l.EstimatedPurchaseCost));
    }

    /// <summary>Curva ABC dos produtos pelo valor consumido (saídas x custo do movimento) no período.</summary>
    public async Task<AbcReport> AbcAsync(ReportPeriod period, ProductType? type, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<ConsumptionRow>(new CommandDefinition(
            """
            SELECT p.id AS ProductId, p.sku, p.name,
                   SUM(m.quantity) AS ConsumedQuantity,
                   ROUND(SUM(m.quantity * m.unit_cost), 2) AS ConsumptionValue
              FROM stock_movements m
              JOIN products p ON p.id = m.product_id
             WHERE m.type = 'out'
               AND m.created_at >= @start AND m.created_at < @end
               AND (@type IS NULL OR p.type = @type)
             GROUP BY p.id, p.sku, p.name
            """,
            new { start = period.Start, end = period.EndExclusive, type = TypeText(type) },
            cancellationToken: ct));

        var items = InventoryAnalytics.ClassifyAbc(
            rows.Select(r => new ConsumptionLine(r.ProductId, r.Sku, r.Name, r.ConsumedQuantity, r.ConsumptionValue)));
        return new AbcReport(period.From, period.To, items.Sum(i => i.ConsumptionValue), items);
    }

    /// <summary>Giro do estoque no período: entradas, saídas, consumo médio diário e cobertura em dias.</summary>
    public async Task<TurnoverReport> TurnoverAsync(ReportPeriod period, ProductType? type, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<TurnoverRow>(new CommandDefinition(
            """
            SELECT p.id AS ProductId, p.sku, p.name, p.unit,
                   COALESCE(SUM(CASE WHEN m.type = 'in' THEN m.quantity END), 0) AS QuantityIn,
                   COALESCE(SUM(CASE WHEN m.type = 'out' THEN m.quantity END), 0) AS QuantityOut,
                   p.quantity AS OnHand
              FROM products p
              JOIN stock_movements m ON m.product_id = p.id
                                    AND m.created_at >= @start AND m.created_at < @end
             WHERE (@type IS NULL OR p.type = @type)
             GROUP BY p.id, p.sku, p.name, p.unit, p.quantity
            """,
            new { start = period.Start, end = period.EndExclusive, type = TypeText(type) },
            cancellationToken: ct));

        var lines = rows
            .Select(r => new TurnoverLine(
                r.ProductId, r.Sku, r.Name, r.Unit, r.QuantityIn, r.QuantityOut, r.OnHand,
                Math.Round(r.QuantityOut / period.Days, 3),
                InventoryAnalytics.DaysOfCover(r.OnHand, r.QuantityOut, period.Days)))
            // Menor cobertura primeiro: são os itens que acabam antes; sem consumo vai para o fim
            .OrderBy(l => l.DaysOfCover is null)
            .ThenBy(l => l.DaysOfCover)
            .ThenBy(l => l.Name, StringComparer.Ordinal)
            .ToList();

        return new TurnoverReport(period.From, period.To, period.Days, lines);
    }

    private static DynamicParameters LedgerParameters(LedgerFilter filter) =>
        new(new
        {
            productId = filter.ProductId,
            type = filter.Type is null ? null : EnumText.ToText(filter.Type.Value),
            orderId = filter.ProductionOrderId,
            start = filter.From?.ToDateTime(TimeOnly.MinValue),
            end = filter.To?.AddDays(1).ToDateTime(TimeOnly.MinValue)
        });

    private static string? TypeText(ProductType? type) => type is null ? null : EnumText.ToText(type.Value);
}

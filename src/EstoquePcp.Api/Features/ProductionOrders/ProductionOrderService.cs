using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.Stock;
using EstoquePcp.Api.Infrastructure;
using MySqlConnector;

namespace EstoquePcp.Api.Features.ProductionOrders;

public sealed record CreateProductionOrderRequest(int ProductId, decimal Quantity, DateOnly? DueDate);

public sealed record ProductionOrderResponse(
    int Id,
    int ProductId,
    string ProductSku,
    string ProductName,
    decimal Quantity,
    ProductionOrderStatus Status,
    DateOnly? DueDate,
    decimal? MaterialCost,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    IReadOnlyList<MaterialRequirement> Materials,
    bool MaterialsAvailable,
    DateTime? CancelledAt,
    DateTime UpdatedAt,
    bool Overdue);

/// <summary>Filtros da listagem de ordens (todos opcionais).</summary>
public sealed record ProductionOrderListQuery(ProductionOrderStatus? Status, int? ProductId, bool Overdue, string? Sort);

internal sealed class BomRow
{
    public int ProductId { get; init; }
    public int ComponentId { get; init; }
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public decimal QuantityPerUnit { get; init; }
    public decimal Available { get; init; }
    public decimal UnitCost { get; init; }

    public BomLine ToLine() => new(ComponentId, Sku, Name, QuantityPerUnit, Available, UnitCost);
}

internal sealed class OrderRow
{
    public int Id { get; init; }
    public int ProductId { get; init; }
    public string ProductSku { get; init; } = "";
    public string ProductName { get; init; } = "";
    public decimal Quantity { get; init; }
    public string Status { get; init; } = "";
    public DateTime? DueDate { get; init; }
    public decimal? MaterialCost { get; init; }
    public DateTime CreatedAt { get; init; }
    public DateTime? StartedAt { get; init; }
    public DateTime? CompletedAt { get; init; }
    public DateTime? CancelledAt { get; init; }
    public DateTime UpdatedAt { get; init; }

    public ProductionOrderStatus OrderStatus => EnumText.Parse<ProductionOrderStatus>(Status);
}

public sealed class ProductionOrderService(Db db, TimeProvider clock, EstoqueMetrics metrics)
{
    private const string SelectOrder = """
        SELECT o.id, o.product_id, p.sku AS ProductSku, p.name AS ProductName, o.quantity, o.status,
               o.due_date, o.material_cost, o.created_at, o.started_at, o.completed_at, o.cancelled_at, o.updated_at
          FROM production_orders o
          JOIN products p ON p.id = o.product_id
        """;

    private const string ListWhere = """
         WHERE (@status IS NULL OR o.status = @status)
           AND (@productId IS NULL OR o.product_id = @productId)
           AND (@overdue = 0 OR (o.due_date < @today AND o.status IN ('planned', 'in_progress')))
        """;

    private static readonly Dictionary<string, string> SortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["createdAt"] = "o.created_at",
        ["dueDate"] = "o.due_date",
        ["quantity"] = "o.quantity",
        ["updatedAt"] = "o.updated_at"
    };

    private DateOnly Today => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

    /// <summary>
    /// Lista paginada. As listas de materiais de todas as ordens da página são lidas em uma única consulta
    /// (antes era uma consulta por ordem).
    /// </summary>
    public async Task<PagedResult<ProductionOrderResponse>> ListAsync(
        ProductionOrderListQuery query, PageRequest page, CancellationToken ct)
    {
        var orderBy = SortSpec.ToOrderBy(query.Sort, "-createdAt", SortColumns, "o.id");
        var today = Today;

        await using var connection = await db.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            $"""
             {SelectOrder}
             {ListWhere}
              ORDER BY {orderBy}
              LIMIT @limit OFFSET @offset;
             SELECT COUNT(*) FROM production_orders o
             {ListWhere};
             """,
            new
            {
                status = query.Status is null ? null : EnumText.ToText(query.Status.Value),
                productId = query.ProductId,
                overdue = query.Overdue,
                today = today.ToDateTime(TimeOnly.MinValue),
                limit = page.PageSize,
                offset = page.Offset
            },
            cancellationToken: ct));

        var rows = (await results.ReadAsync<OrderRow>()).ToList();
        var total = await results.ReadSingleAsync<long>();
        var boms = await LoadBomsAsync(connection, rows.Select(r => r.ProductId));

        var items = rows
            .Select(row => ToResponse(row, boms.TryGetValue(row.ProductId, out var bom) ? bom : [], today))
            .ToList();
        return PagedResult<ProductionOrderResponse>.Create(items, page, total);
    }

    public async Task<ProductionOrderResponse> GetAsync(int id, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<OrderRow>($"{SelectOrder} WHERE o.id = @id", new { id })
                  ?? throw new NotFoundException($"Production order {id} not found.");
        return ToResponse(row, await LoadBomAsync(connection, null, row.ProductId), Today);
    }

    public async Task<ProductionOrderResponse> CreateAsync(CreateProductionOrderRequest request, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);

        var type = await connection.QuerySingleOrDefaultAsync<string>(
                       "SELECT type FROM products WHERE id = @ProductId", request)
                   ?? throw new NotFoundException($"Product {request.ProductId} not found.");
        if (EnumText.Parse<ProductType>(type) != ProductType.FinishedGood)
            throw new BusinessRuleException("Production orders can only be created for finished goods.");
        if ((await LoadBomAsync(connection, null, request.ProductId)).Count == 0)
            throw new BusinessRuleException("The product has no bill of materials yet.");

        var id = await connection.ExecuteScalarAsync<int>(
            """
            INSERT INTO production_orders (product_id, quantity, due_date)
            VALUES (@ProductId, @Quantity, @dueDate);
            SELECT LAST_INSERT_ID();
            """,
            new { request.ProductId, request.Quantity, dueDate = request.DueDate?.ToDateTime(TimeOnly.MinValue) });

        return await GetAsync(id, ct);
    }

    public async Task<ProductionOrderResponse> StartAsync(int id, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var order = await LockOrderAsync(connection, transaction, id);
        ProductionOrderRules.EnsureCanStart(order.OrderStatus);

        await connection.ExecuteAsync(
            "UPDATE production_orders SET status = 'in_progress', started_at = NOW(6) WHERE id = @id",
            new { id }, transaction);
        await transaction.CommitAsync(ct);

        return await GetAsync(id, ct);
    }

    /// <summary>
    /// Conclui a ordem em uma única transação: consome as matérias-primas da lista de materiais,
    /// dá entrada no produto acabado e grava o custo de material. O custo unitário do produto passa a ser
    /// a média ponderada entre o estoque que já existia e o lote produzido. Se faltar qualquer item, nada muda.
    /// </summary>
    public async Task<ProductionOrderResponse> CompleteAsync(int id, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var order = await LockOrderAsync(connection, transaction, id);
        ProductionOrderRules.EnsureCanComplete(order.OrderStatus);

        var bom = await LoadBomAsync(connection, transaction, order.ProductId, lockComponents: true);
        var requirements = ProductionOrderRules.CalculateRequirements(order.Quantity, bom);
        var shortages = requirements.Where(r => r.Shortage > 0).ToList();
        if (shortages.Count > 0)
        {
            metrics.OrderBlockedByShortage();
            throw new BusinessRuleException("Not enough raw material to complete the order.", new { shortages });
        }

        var reason = $"Production order #{id}";
        var costs = bom.ToDictionary(line => line.ComponentId, line => line.UnitCost);
        foreach (var requirement in requirements)
            await StockService.ApplyMovementAsync(
                connection, transaction, requirement.ComponentId, -requirement.Required, reason, id, costs[requirement.ComponentId]);

        // O lote produzido entra valorizado pelo custo de material por unidade
        var materialCost = ProductionOrderRules.MaterialCost(order.Quantity, bom);
        var before = await StockService.LockStockAsync(connection, transaction, order.ProductId)
                     ?? throw new NotFoundException($"Product {order.ProductId} not found.");
        await StockService.ApplyMovementAsync(
            connection, transaction, order.ProductId, order.Quantity, reason, id, materialCost / order.Quantity);

        var unitCost = ProductionOrderRules.WeightedAverageCost(before.Quantity, before.UnitCost, order.Quantity, materialCost);
        await connection.ExecuteAsync(
            """
            UPDATE production_orders
               SET status = 'completed', completed_at = NOW(6), material_cost = @materialCost
             WHERE id = @id;
            UPDATE products SET unit_cost = @unitCost, version = version + 1 WHERE id = @productId;
            """,
            new { id, materialCost, unitCost, productId = order.ProductId },
            transaction);

        await transaction.CommitAsync(ct);

        metrics.OrderCompleted(materialCost);
        metrics.MovementRegistered(MovementType.Out, "production", requirements.Count);
        metrics.MovementRegistered(MovementType.In, "production");

        return await GetAsync(id, ct);
    }

    public async Task<ProductionOrderResponse> CancelAsync(int id, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);

        var order = await LockOrderAsync(connection, transaction, id);
        ProductionOrderRules.EnsureCanCancel(order.OrderStatus);

        await connection.ExecuteAsync(
            "UPDATE production_orders SET status = 'cancelled', cancelled_at = NOW(6) WHERE id = @id", new { id }, transaction);
        await transaction.CommitAsync(ct);

        return await GetAsync(id, ct);
    }

    private static async Task<OrderRow> LockOrderAsync(MySqlConnection connection, MySqlTransaction transaction, int id) =>
        await connection.QuerySingleOrDefaultAsync<OrderRow>(
            $"{SelectOrder} WHERE o.id = @id FOR UPDATE", new { id }, transaction)
        ?? throw new NotFoundException($"Production order {id} not found.");

    private static async Task<IReadOnlyList<BomLine>> LoadBomAsync(
        MySqlConnection connection, MySqlTransaction? transaction, int productId, bool lockComponents = false)
    {
        var lines = await connection.QueryAsync<BomLine>(
            $"""
             SELECT p.id AS ComponentId, p.sku, p.name, b.quantity AS QuantityPerUnit,
                    p.quantity AS Available, p.unit_cost AS UnitCost
               FROM bom_items b
               JOIN products p ON p.id = b.component_id
              WHERE b.product_id = @productId
              ORDER BY p.id
              {(lockComponents ? "FOR UPDATE" : "")}
             """,
            new { productId }, transaction);
        return lines.ToList();
    }

    private static async Task<Dictionary<int, IReadOnlyList<BomLine>>> LoadBomsAsync(
        MySqlConnection connection, IEnumerable<int> productIds)
    {
        var ids = productIds.Distinct().ToArray();
        if (ids.Length == 0)
            return new Dictionary<int, IReadOnlyList<BomLine>>();

        var rows = await connection.QueryAsync<BomRow>(
            """
            SELECT b.product_id AS ProductId, p.id AS ComponentId, p.sku, p.name, b.quantity AS QuantityPerUnit,
                   p.quantity AS Available, p.unit_cost AS UnitCost
              FROM bom_items b
              JOIN products p ON p.id = b.component_id
             WHERE b.product_id IN @ids
             ORDER BY b.product_id, p.id
            """,
            new { ids });

        return rows
            .GroupBy(r => r.ProductId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<BomLine>)g.Select(r => r.ToLine()).ToList());
    }

    private static ProductionOrderResponse ToResponse(OrderRow row, IReadOnlyList<BomLine> bom, DateOnly today)
    {
        var finished = row.OrderStatus is ProductionOrderStatus.Completed or ProductionOrderStatus.Cancelled;
        IReadOnlyList<MaterialRequirement> materials =
            finished ? [] : ProductionOrderRules.CalculateRequirements(row.Quantity, bom);
        DateOnly? dueDate = row.DueDate is null ? null : DateOnly.FromDateTime(row.DueDate.Value);

        return new ProductionOrderResponse(
            row.Id, row.ProductId, row.ProductSku, row.ProductName, row.Quantity, row.OrderStatus,
            dueDate, row.MaterialCost, row.CreatedAt, row.StartedAt, row.CompletedAt,
            materials, materials.All(m => m.Shortage == 0),
            row.CancelledAt, row.UpdatedAt,
            Overdue: !finished && dueDate < today);
    }
}

public static class ProductionOrderEndpoints
{
    public static IEndpointRouteBuilder MapProductionOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/production-orders").WithTags("Production orders");

        group.MapGet("/", async (
                string? status, int? productId, bool? overdue, int? page, int? pageSize, string? sort,
                ProductionOrderService service, CancellationToken ct) =>
            {
                var query = new ProductionOrderListQuery(
                    EnumText.ParseFilter<ProductionOrderStatus>(status, "status"), productId, overdue ?? false, sort);
                return TypedResults.Ok(await service.ListAsync(query, PageRequest.From(page, pageSize), ct));
            })
            .WithSummary("Lists production orders with filters (status, product, overdue), sorting and pagination.")
            .WithDescription("`sort` accepts createdAt, dueDate, quantity or updatedAt; prefix with '-' for descending (default: -createdAt).");

        group.MapGet("/{id:int}", async (int id, ProductionOrderService service, CancellationToken ct) =>
                TypedResults.Ok(await service.GetAsync(id, ct)))
            .WithSummary("Gets an order with the raw materials it needs and what is available.");

        group.MapPost("/", async (
                CreateProductionOrderRequest request, ProductionOrderService service, TimeProvider clock, CancellationToken ct) =>
            {
                new Validator()
                    .Check(request.ProductId > 0, "productId", "Product is required.")
                    .Check(request.Quantity > 0, "quantity", "Quantity must be positive.")
                    .Check(request.DueDate is null || request.DueDate >= DateOnly.FromDateTime(clock.GetLocalNow().DateTime), "dueDate", "Due date cannot be in the past.")
                    .ThrowIfInvalid();

                var order = await service.CreateAsync(request, ct);
                return TypedResults.Created($"/api/production-orders/{order.Id}", order);
            })
            .WithSummary("Plans a new production order for a finished good.");

        group.MapPost("/{id:int}/start", async (int id, ProductionOrderService service, CancellationToken ct) =>
                TypedResults.Ok(await service.StartAsync(id, ct)))
            .WithSummary("Moves a planned order to in progress.");

        group.MapPost("/{id:int}/complete", async (int id, ProductionOrderService service, CancellationToken ct) =>
                TypedResults.Ok(await service.CompleteAsync(id, ct)))
            .WithSummary("Completes the order: consumes raw materials and adds the finished goods to stock.");

        group.MapPost("/{id:int}/cancel", async (int id, ProductionOrderService service, CancellationToken ct) =>
                TypedResults.Ok(await service.CancelAsync(id, ct)))
            .WithSummary("Cancels an order that has not been completed.");

        return app;
    }
}

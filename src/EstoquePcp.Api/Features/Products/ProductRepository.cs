using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using MySqlConnector;

namespace EstoquePcp.Api.Features.Products;

public sealed class ProductRepository(Db db)
{
    private const string SelectProduct = """
        SELECT id, sku, name, type, unit, unit_cost, quantity, min_quantity, version, created_at, updated_at
          FROM products
        """;

    private const string ListWhere = """
         WHERE (@type IS NULL OR type = @type)
           AND (@search IS NULL OR sku LIKE @search OR name LIKE @search)
           AND (@belowMinimum = 0 OR (min_quantity > 0 AND quantity <= min_quantity))
        """;

    private static readonly Dictionary<string, string> SortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        ["name"] = "name",
        ["sku"] = "sku",
        ["quantity"] = "quantity",
        ["unitCost"] = "unit_cost",
        ["updatedAt"] = "updated_at"
    };

    public async Task<PagedResult<ProductResponse>> ListAsync(ProductListQuery query, PageRequest page, CancellationToken ct)
    {
        var orderBy = SortSpec.ToOrderBy(query.Sort, "name", SortColumns, "id");

        await using var connection = await db.OpenAsync(ct);
        using var results = await connection.QueryMultipleAsync(new CommandDefinition(
            $"""
             {SelectProduct}
             {ListWhere}
              ORDER BY {orderBy}
              LIMIT @limit OFFSET @offset;
             SELECT COUNT(*) FROM products
             {ListWhere};
             """,
            new
            {
                type = query.Type is null ? null : EnumText.ToText(query.Type.Value),
                search = string.IsNullOrWhiteSpace(query.Search) ? null : $"%{query.Search.Trim()}%",
                belowMinimum = query.BelowMinimum,
                limit = page.PageSize,
                offset = page.Offset
            },
            cancellationToken: ct));

        var items = (await results.ReadAsync<ProductRow>()).Select(r => r.ToResponse()).ToList();
        return PagedResult<ProductResponse>.Create(items, page, await results.ReadSingleAsync<long>());
    }

    public async Task<ProductResponse> GetAsync(int id, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var row = await connection.QuerySingleOrDefaultAsync<ProductRow>($"{SelectProduct} WHERE id = @id", new { id });
        return row?.ToResponse() ?? throw new NotFoundException($"Product {id} not found.");
    }

    public async Task<ProductResponse> CreateAsync(CreateProductRequest request, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        try
        {
            var id = await connection.ExecuteScalarAsync<int>(
                """
                INSERT INTO products (sku, name, type, unit, unit_cost, min_quantity)
                VALUES (@sku, @name, @type, @unit, @unitCost, @minQuantity);
                SELECT LAST_INSERT_ID();
                """,
                new
                {
                    sku = request.Sku!.Trim().ToUpperInvariant(),
                    name = request.Name!.Trim(),
                    type = EnumText.ToText(request.Type!.Value),
                    unit = request.Unit!.Trim(),
                    unitCost = request.UnitCost,
                    minQuantity = request.MinQuantity
                });
            return await GetAsync(id, ct);
        }
        catch (MySqlException ex) when (ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry)
        {
            throw new ConflictException($"SKU '{request.Sku}' is already registered.");
        }
    }

    /// <summary>
    /// Atualiza os dados cadastrais. Com <paramref name="expectedVersion"/> (vindo do If-Match), só grava se
    /// ninguém alterou o produto desde a leitura; senão responde 412 com a versão atual.
    /// </summary>
    public async Task<ProductResponse> UpdateAsync(int id, UpdateProductRequest request, int? expectedVersion, CancellationToken ct)
    {
        await using var connection = await db.OpenAsync(ct);
        var affected = await connection.ExecuteAsync(
            """
            UPDATE products
               SET name = @name, unit = @unit, unit_cost = @unitCost, min_quantity = @minQuantity, version = version + 1
             WHERE id = @id
               AND (@expectedVersion IS NULL OR version = @expectedVersion)
            """,
            new { id, name = request.Name!.Trim(), unit = request.Unit!.Trim(), request.UnitCost, request.MinQuantity, expectedVersion });

        if (affected == 0)
        {
            var current = await connection.QuerySingleOrDefaultAsync<int?>(
                "SELECT version FROM products WHERE id = @id", new { id });
            if (current is null)
                throw new NotFoundException($"Product {id} not found.");
            throw new PreconditionFailedException(
                $"Product {id} was changed by someone else (current version {current}). Reload it and try again.", current.Value);
        }
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<MovementResponse>> ListMovementsAsync(int productId, int limit, CancellationToken ct)
    {
        await GetAsync(productId, ct);
        await using var connection = await db.OpenAsync(ct);
        var rows = await connection.QueryAsync<MovementRow>(
            """
            SELECT id, type, quantity, unit_cost, reason, production_order_id, created_at
              FROM stock_movements
             WHERE product_id = @productId
             ORDER BY created_at DESC, id DESC
             LIMIT @limit
            """,
            new { productId, limit });
        return rows.Select(r => r.ToResponse()).ToList();
    }

    public async Task<IReadOnlyList<BomItemResponse>> GetBomAsync(int productId, CancellationToken ct)
    {
        await GetAsync(productId, ct);
        await using var connection = await db.OpenAsync(ct);
        var items = await connection.QueryAsync<BomItemResponse>(
            """
            SELECT b.component_id AS ComponentId, p.sku, p.name, p.unit, b.quantity, p.unit_cost AS UnitCost
              FROM bom_items b
              JOIN products p ON p.id = b.component_id
             WHERE b.product_id = @productId
             ORDER BY p.name
            """,
            new { productId });
        return items.ToList();
    }

    public async Task<IReadOnlyList<BomItemResponse>> ReplaceBomAsync(
        int productId, IReadOnlyList<BomItemRequest> items, CancellationToken ct)
    {
        var product = await GetAsync(productId, ct);
        if (product.Type != ProductType.FinishedGood)
            throw new BusinessRuleException("Only finished goods can have a bill of materials.");

        await using var connection = await db.OpenAsync(ct);
        var componentIds = items.Select(i => i.ComponentId).ToArray();
        var components = (await connection.QueryAsync<ProductRow>(
                $"{SelectProduct} WHERE id IN @componentIds", new { componentIds }))
            .ToDictionary(c => c.Id);

        foreach (var item in items)
        {
            if (!components.TryGetValue(item.ComponentId, out var component))
                throw new NotFoundException($"Component {item.ComponentId} not found.");
            if (component.ProductType != ProductType.RawMaterial)
                throw new BusinessRuleException($"Component '{component.Sku}' is not a raw material.");
        }

        await using var transaction = await connection.BeginTransactionAsync(ct);
        await connection.ExecuteAsync("DELETE FROM bom_items WHERE product_id = @productId", new { productId }, transaction);
        await connection.ExecuteAsync(
            "INSERT INTO bom_items (product_id, component_id, quantity) VALUES (@productId, @ComponentId, @Quantity)",
            items.Select(i => new { productId, i.ComponentId, i.Quantity }),
            transaction);
        await transaction.CommitAsync(ct);

        return await GetBomAsync(productId, ct);
    }
}

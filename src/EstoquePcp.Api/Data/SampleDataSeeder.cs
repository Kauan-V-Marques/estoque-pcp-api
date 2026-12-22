using Dapper;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;

namespace EstoquePcp.Api.Data;

/// <summary>
/// Dados de exemplo (fictícios) de uma pequena serralheria: matérias-primas compradas com preço, listas de
/// materiais, uma ordem concluída, uma em andamento, uma planejada com falta de material e uma venda.
/// Usa os próprios serviços da API, então tudo passa pelas mesmas regras de negócio.
/// Só roda com Seed:SampleData=true e com a tabela de produtos vazia.
/// </summary>
public sealed class SampleDataSeeder(
    Db db,
    ProductRepository products,
    StockService stock,
    ProductionOrderService orders,
    TimeProvider clock,
    ILogger<SampleDataSeeder> logger)
{
    public async Task<bool> SeedAsync(CancellationToken ct = default)
    {
        await using (var connection = await db.OpenAsync(ct))
        {
            if (await connection.ExecuteScalarAsync<long>("SELECT COUNT(*) FROM products") > 0)
            {
                logger.LogInformation("Sample data skipped: the database already has products.");
                return false;
            }
        }

        var sheet = await RawMaterialAsync("CHAPA-2MM", "Steel sheet 2mm", "kg", 100m, 300m, 12.5m, "Invoice 1001", ct);
        var screw = await RawMaterialAsync("PARAF-M6", "M6 screw", "un", 500m, 1000m, 0.35m, "Invoice 1002", ct);
        var paint = await RawMaterialAsync("TINTA-PO", "Black powder paint", "kg", 20m, 25m, 38m, "Invoice 1003", ct);
        var plug = await RawMaterialAsync("BUCHA-8", "8mm wall plug", "un", 300m, 1000m, 0.12m, "Invoice 1004", ct);
        var box = await RawMaterialAsync("EMBAL-CX", "Cardboard box", "un", 200m, 200m, 1.8m, "Invoice 1005", ct);

        var bracket = await products.CreateAsync(
            new CreateProductRequest("SUP-01", "Wall bracket", ProductType.FinishedGood, "un", 0m, 20m), ct);
        var shelf = await products.CreateAsync(
            new CreateProductRequest("PRAT-60", "Steel shelf 60cm", ProductType.FinishedGood, "un", 0m, 10m), ct);

        await products.ReplaceBomAsync(bracket.Id,
        [
            new BomItemRequest(sheet.Id, 1.2m), new BomItemRequest(screw.Id, 4m), new BomItemRequest(paint.Id, 0.05m),
            new BomItemRequest(plug.Id, 4m), new BomItemRequest(box.Id, 1m)
        ], ct);
        await products.ReplaceBomAsync(shelf.Id,
        [
            new BomItemRequest(sheet.Id, 2.5m), new BomItemRequest(screw.Id, 6m), new BomItemRequest(paint.Id, 0.1m),
            new BomItemRequest(box.Id, 1m)
        ], ct);

        var today = DateOnly.FromDateTime(clock.GetLocalNow().DateTime);

        // 50 suportes produzidos e 30 vendidos
        var done = await orders.CreateAsync(new CreateProductionOrderRequest(bracket.Id, 50m, today.AddDays(2)), ct);
        await orders.StartAsync(done.Id, ct);
        await orders.CompleteAsync(done.Id, ct);
        await stock.RegisterMovementAsync(new MovementRequest(bracket.Id, MovementType.Out, 30m, "Sales order 501"), ct);

        // 20 prateleiras em produção e um pedido grande de suportes ainda sem material suficiente
        var running = await orders.CreateAsync(new CreateProductionOrderRequest(shelf.Id, 20m, today.AddDays(7)), ct);
        await orders.StartAsync(running.Id, ct);
        await orders.CreateAsync(new CreateProductionOrderRequest(bracket.Id, 300m, today.AddDays(14)), ct);

        logger.LogInformation("Sample data created: {Products} products and 3 production orders.", 7);
        return true;
    }

    private async Task<ProductResponse> RawMaterialAsync(
        string sku, string name, string unit, decimal minQuantity, decimal purchased, decimal price, string invoice,
        CancellationToken ct)
    {
        var product = await products.CreateAsync(
            new CreateProductRequest(sku, name, ProductType.RawMaterial, unit, 0m, minQuantity), ct);
        await stock.RegisterMovementAsync(new MovementRequest(product.Id, MovementType.In, purchased, invoice, price), ct);
        return product;
    }
}

using System.Net;
using System.Text.Json;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;
using EstoquePcp.Tests.Infrastructure;

namespace EstoquePcp.Tests;

public class StockApiTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Entries_and_exits_update_quantity_and_history()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);

        (await MoveAsync(product.Id, MovementType.In, 10m)).EnsureSuccessStatusCode();
        var exit = await MoveAsync(product.Id, MovementType.Out, 3m);

        exit.EnsureSuccessStatusCode();
        Assert.Equal(7m, (await ReadAsync<MovementResult>(exit)).NewQuantity);
        Assert.Equal(7m, (await GetProductAsync(product.Id)).Quantity);

        var history = await ReadAsync<List<MovementResponse>>(await Client.GetAsync($"/api/products/{product.Id}/movements"));
        Assert.Equal([MovementType.Out, MovementType.In], history.Select(m => m.Type));
    }

    [Fact]
    public async Task Exit_above_available_is_refused_and_stock_is_kept()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);
        await MoveAsync(product.Id, MovementType.In, 5m);

        var response = await MoveAsync(product.Id, MovementType.Out, 8m);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(5m, (await GetProductAsync(product.Id)).Quantity);
    }

    [Fact]
    public async Task Movement_needs_positive_quantity()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);

        var response = await MoveAsync(product.Id, MovementType.In, 0m);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Low_stock_report_lists_products_at_or_below_minimum()
    {
        var low = await CreateProductAsync(ProductType.RawMaterial, minQuantity: 20m);
        var ok = await CreateProductAsync(ProductType.RawMaterial, minQuantity: 5m);
        await MoveAsync(low.Id, MovementType.In, 8m);
        await MoveAsync(ok.Id, MovementType.In, 50m);

        var report = await ReadAsync<List<LowStockItem>>(await Client.GetAsync("/api/stock/low"));

        var item = Assert.Single(report, i => i.Id == low.Id);
        Assert.Equal(32m, item.SuggestedPurchase); // 2 x 20 - 8
        Assert.DoesNotContain(report, i => i.Id == ok.Id);
    }

    [Fact]
    public async Task Valuation_multiplies_quantity_by_unit_cost()
    {
        var before = await ReadAsync<ValuationReport>(await Client.GetAsync("/api/stock/valuation"));
        var product = await CreateProductAsync(ProductType.RawMaterial, unitCost: 2.5m);
        await MoveAsync(product.Id, MovementType.In, 40m);

        var after = await ReadAsync<ValuationReport>(await Client.GetAsync("/api/stock/valuation"));

        Assert.Equal(100m, after.TotalValue - before.TotalValue);
    }
}

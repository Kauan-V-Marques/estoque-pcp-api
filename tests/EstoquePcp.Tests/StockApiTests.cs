using System.Net;
using System.Net.Http.Json;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.ProductionOrders;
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

    [Fact]
    public async Task Low_stock_report_ignores_products_without_a_minimum()
    {
        // Antes: sem mínimo e sem saldo, o produto aparecia com sugestão de compra 0
        var noMinimum = await CreateProductAsync(ProductType.RawMaterial, minQuantity: 0m);
        var empty = await CreateProductAsync(ProductType.RawMaterial, minQuantity: 15m);

        var report = await ReadAsync<List<LowStockItem>>(await Client.GetAsync("/api/stock/low"));

        Assert.DoesNotContain(report, i => i.Id == noMinimum.Id);
        Assert.All(report, i => Assert.True(i.SuggestedPurchase > 0));
        Assert.Equal(30m, Assert.Single(report, i => i.Id == empty.Id).SuggestedPurchase);
        Assert.False((await GetProductAsync(noMinimum.Id)).BelowMinimum);
    }

    [Fact]
    public async Task Purchase_entry_with_unit_cost_updates_the_weighted_average_cost()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial, unitCost: 10m);
        (await MoveAsync(product.Id, MovementType.In, 10m)).EnsureSuccessStatusCode(); // 10 un a 10,00

        var purchase = await Client.PostAsJsonAsync("/api/stock/movements",
            new MovementRequest(product.Id, MovementType.In, 30m, "Invoice 4321", UnitCost: 14m), Json);

        purchase.EnsureSuccessStatusCode();
        Assert.Equal(13m, (await ReadAsync<MovementResult>(purchase)).UnitCost); // (10 x 10 + 30 x 14) / 40
        Assert.Equal(13m, (await GetProductAsync(product.Id)).UnitCost);

        var history = await ReadAsync<List<MovementResponse>>(await Client.GetAsync($"/api/products/{product.Id}/movements"));
        Assert.Equal([14m, 10m], history.Select(m => m.UnitCost));
    }

    [Fact]
    public async Task Unit_cost_is_only_accepted_on_entries()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);
        await MoveAsync(product.Id, MovementType.In, 10m);

        var exit = await Client.PostAsJsonAsync("/api/stock/movements",
            new MovementRequest(product.Id, MovementType.Out, 1m, "Venda", UnitCost: 5m), Json);
        var negative = await Client.PostAsJsonAsync("/api/stock/movements",
            new MovementRequest(product.Id, MovementType.In, 1m, "Compra", UnitCost: -1m), Json);

        Assert.Equal(HttpStatusCode.BadRequest, exit.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, negative.StatusCode);
        Assert.Equal(10m, (await GetProductAsync(product.Id)).Quantity);
    }

    [Fact]
    public async Task Ledger_filters_by_product_and_paginates_newest_first()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial, unitCost: 2m);
        foreach (var quantity in new[] { 1m, 2m, 3m, 4m, 5m })
            (await MoveAsync(product.Id, MovementType.In, quantity)).EnsureSuccessStatusCode();
        (await MoveAsync(product.Id, MovementType.Out, 6m)).EnsureSuccessStatusCode();

        var firstPage = await ReadAsync<PagedResult<LedgerEntry>>(
            await Client.GetAsync($"/api/stock/movements?productId={product.Id}&type=in&pageSize=2"));
        var lastPage = await ReadAsync<PagedResult<LedgerEntry>>(
            await Client.GetAsync($"/api/stock/movements?productId={product.Id}&type=in&pageSize=2&page=3"));

        Assert.Equal(5, firstPage.TotalItems);
        Assert.Equal(3, firstPage.TotalPages);
        Assert.Equal([5m, 4m], firstPage.Items.Select(i => i.Quantity));
        Assert.All(firstPage.Items, i => Assert.Equal(product.Sku, i.ProductSku));
        Assert.Equal(10m, firstPage.Items[0].TotalCost); // 5 x 2,00
        Assert.Equal(1m, Assert.Single(lastPage.Items).Quantity);
    }

    [Theory]
    [InlineData("/api/stock/movements?pageSize=500")]
    [InlineData("/api/stock/movements?page=0")]
    [InlineData("/api/stock/movements?type=transfer")]
    [InlineData("/api/stock/movements?from=2026-05-02&to=2026-05-01")]
    [InlineData("/api/stock/abc?from=2026-05-02&to=2026-05-01")]
    [InlineData("/api/stock/turnover?from=2024-01-01&to=2026-01-01")]
    public async Task Invalid_report_parameters_return_bad_request(string url)
    {
        var response = await Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Ledger_exports_csv_oldest_first()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial, unitCost: 1.5m);
        await MoveAsync(product.Id, MovementType.In, 10m);
        await MoveAsync(product.Id, MovementType.Out, 4m);

        var response = await Client.GetAsync($"/api/stock/movements.csv?productId={product.Id}");

        response.EnsureSuccessStatusCode();
        Assert.Equal("text/csv", response.Content.Headers.ContentType!.MediaType);
        var lines = (await response.Content.ReadAsStringAsync()).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("id,created_at,product_id,sku", lines[0]);
        Assert.Contains($",{product.Sku},", lines[1]);
        Assert.Contains(",in,10.000,1.5000,15.00,", lines[1]);
        Assert.Contains(",out,4.000,", lines[2]);
    }

    [Fact]
    public async Task Requirements_report_sums_open_orders_and_shows_the_net_purchase_need()
    {
        // Matéria-prima sem mínimo e sem saldo: fora do relatório de estoque baixo, mas precisa ser comprada
        var sheet = await CreateProductAsync(ProductType.RawMaterial, unitCost: 3m);
        var screw = await CreateProductAsync(ProductType.RawMaterial, unitCost: 0.1m);
        var finished = await CreateProductAsync(ProductType.FinishedGood);
        await MoveAsync(screw.Id, MovementType.In, 100m);
        (await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(sheet.Id, 2m), new BomItemRequest(screw.Id, 4m) }, Json)).EnsureSuccessStatusCode();

        var planned = await CreateOrderAsync(finished.Id, 5m);
        var started = await CreateOrderAsync(finished.Id, 10m);
        var cancelled = await CreateOrderAsync(finished.Id, 50m);
        await Client.PostAsync($"/api/production-orders/{started.Id}/start", null);
        await Client.PostAsync($"/api/production-orders/{cancelled.Id}/cancel", null);

        var report = await ReadAsync<MaterialRequirementsReport>(await Client.GetAsync("/api/stock/requirements"));

        var sheetLine = Assert.Single(report.Components, c => c.ComponentId == sheet.Id);
        Assert.Equal(30m, sheetLine.GrossRequirement); // (5 + 10) x 2; a ordem cancelada não conta
        Assert.Equal(30m, sheetLine.NetRequirement);
        Assert.Equal(2, sheetLine.OpenOrders);
        Assert.Equal(90m, sheetLine.EstimatedPurchaseCost);

        var screwLine = Assert.Single(report.Components, c => c.ComponentId == screw.Id);
        Assert.Equal(60m, screwLine.GrossRequirement);
        Assert.Equal(0m, screwLine.NetRequirement);

        var shortages = await ReadAsync<MaterialRequirementsReport>(await Client.GetAsync("/api/stock/requirements?shortagesOnly=true"));
        Assert.Contains(shortages.Components, c => c.ComponentId == sheet.Id);
        Assert.DoesNotContain(shortages.Components, c => c.ComponentId == screw.Id);
        Assert.Equal(ProductionOrderStatus.Planned, planned.Status);
    }

    [Fact]
    public async Task Abc_report_ranks_products_by_consumption_value()
    {
        // Valores bem maiores que os dos outros testes para dominar a curva
        var a = await CreateProductAsync(ProductType.RawMaterial, unitCost: 90_000m);
        var b = await CreateProductAsync(ProductType.RawMaterial, unitCost: 9_000m);
        var c = await CreateProductAsync(ProductType.RawMaterial, unitCost: 1_000m);
        foreach (var product in new[] { a, b, c })
        {
            await MoveAsync(product.Id, MovementType.In, 150m);
            (await MoveAsync(product.Id, MovementType.Out, 100m)).EnsureSuccessStatusCode();
        }

        var report = await ReadAsync<AbcReport>(await Client.GetAsync($"/api/stock/abc?type=raw_material&{Around(DateTime.Today)}"));

        Assert.Equal(a.Id, report.Items[0].ProductId);
        Assert.Equal(9_000_000m, report.Items[0].ConsumptionValue);
        Assert.Equal("A", report.Items[0].Class);
        Assert.Equal("B", Assert.Single(report.Items, i => i.ProductId == b.Id).Class);
        Assert.Equal("C", Assert.Single(report.Items, i => i.ProductId == c.Id).Class);
    }

    [Fact]
    public async Task Turnover_report_shows_consumption_and_days_of_cover()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);
        await MoveAsync(product.Id, MovementType.In, 100m);
        await MoveAsync(product.Id, MovementType.Out, 30m);
        var idle = await CreateProductAsync(ProductType.RawMaterial);
        await MoveAsync(idle.Id, MovementType.In, 5m);

        // período de 3 dias: 30 / 3 = 10 por dia; 70 em estoque = 7 dias de cobertura
        var report = await ReadAsync<TurnoverReport>(await Client.GetAsync($"/api/stock/turnover?{Around(DateTime.Today)}"));

        Assert.Equal(3, report.Days);
        var line = Assert.Single(report.Products, p => p.ProductId == product.Id);
        Assert.Equal(100m, line.QuantityIn);
        Assert.Equal(30m, line.QuantityOut);
        Assert.Equal(70m, line.OnHand);
        Assert.Equal(10m, line.AverageDailyConsumption);
        Assert.Equal(7m, line.DaysOfCover);
        Assert.Null(Assert.Single(report.Products, p => p.ProductId == idle.Id).DaysOfCover);
    }

    /// <summary>Período de três dias em volta da data (evita depender do fuso do servidor de banco).</summary>
    private static string Around(DateTime day) =>
        $"from={day.AddDays(-1):yyyy-MM-dd}&to={day.AddDays(1):yyyy-MM-dd}";

    private async Task<ProductionOrderResponse> CreateOrderAsync(int productId, decimal quantity)
    {
        var response = await Client.PostAsJsonAsync("/api/production-orders",
            new CreateProductionOrderRequest(productId, quantity, null), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadAsync<ProductionOrderResponse>(response);
    }
}

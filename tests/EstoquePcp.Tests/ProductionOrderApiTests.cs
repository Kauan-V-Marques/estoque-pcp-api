using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Tests.Infrastructure;

namespace EstoquePcp.Tests;

public class ProductionOrderApiTests(ApiFactory factory) : ApiTestBase(factory)
{
    /// <summary>Produto acabado feito de 4 x MP A (R$ 2,50) + 1 x MP B (R$ 10,00).</summary>
    private async Task<(ProductResponse Finished, ProductResponse A, ProductResponse B)> CreateBracketAsync(
        decimal stockA, decimal stockB)
    {
        var a = await CreateProductAsync(ProductType.RawMaterial, unitCost: 2.5m);
        var b = await CreateProductAsync(ProductType.RawMaterial, unitCost: 10m);
        var finished = await CreateProductAsync(ProductType.FinishedGood);
        await MoveAsync(a.Id, MovementType.In, stockA);
        await MoveAsync(b.Id, MovementType.In, stockB);

        var bom = await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(a.Id, 4m), new BomItemRequest(b.Id, 1m) }, Json);
        bom.EnsureSuccessStatusCode();
        return (finished, a, b);
    }

    private async Task<ProductionOrderResponse> CreateOrderAsync(int productId, decimal quantity)
    {
        var response = await Client.PostAsJsonAsync("/api/production-orders",
            new CreateProductionOrderRequest(productId, quantity, null), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadAsync<ProductionOrderResponse>(response);
    }

    [Fact]
    public async Task Completing_an_order_consumes_materials_and_adds_finished_goods()
    {
        var (finished, a, b) = await CreateBracketAsync(stockA: 100m, stockB: 20m);
        var order = await CreateOrderAsync(finished.Id, 5m);
        Assert.True(order.MaterialsAvailable);

        (await Client.PostAsync($"/api/production-orders/{order.Id}/start", null)).EnsureSuccessStatusCode();
        var response = await Client.PostAsync($"/api/production-orders/{order.Id}/complete", null);

        response.EnsureSuccessStatusCode();
        var completed = await ReadAsync<ProductionOrderResponse>(response);
        Assert.Equal(ProductionOrderStatus.Completed, completed.Status);
        Assert.Equal(100m, completed.MaterialCost); // 5 x (4 x 2,50 + 1 x 10,00)
        Assert.NotNull(completed.CompletedAt);

        Assert.Equal(80m, (await GetProductAsync(a.Id)).Quantity);
        Assert.Equal(15m, (await GetProductAsync(b.Id)).Quantity);
        var product = await GetProductAsync(finished.Id);
        Assert.Equal(5m, product.Quantity);
        Assert.Equal(20m, product.UnitCost);

        var history = await ReadAsync<List<MovementResponse>>(await Client.GetAsync($"/api/products/{a.Id}/movements"));
        Assert.Contains(history, m => m.Type == MovementType.Out && m.ProductionOrderId == order.Id && m.Quantity == 20m && m.UnitCost == 2.5m);

        // o lote produzido entra valorizado pelo custo de material por unidade (100,00 / 5)
        var finishedHistory = await ReadAsync<List<MovementResponse>>(await Client.GetAsync($"/api/products/{finished.Id}/movements"));
        Assert.Equal(20m, Assert.Single(finishedHistory).UnitCost);
    }

    [Fact]
    public async Task Completing_a_second_batch_averages_the_unit_cost_instead_of_replacing_it()
    {
        var (finished, a, _) = await CreateBracketAsync(stockA: 100m, stockB: 20m);

        // 1º lote: 5 un a 20,00 cada (5 x (4 x 2,50 + 1 x 10,00) = 100,00)
        var first = await CreateOrderAsync(finished.Id, 5m);
        (await Client.PostAsync($"/api/production-orders/{first.Id}/start", null)).EnsureSuccessStatusCode();
        (await Client.PostAsync($"/api/production-orders/{first.Id}/complete", null)).EnsureSuccessStatusCode();
        Assert.Equal(20m, (await GetProductAsync(finished.Id)).UnitCost);

        // a MP A sobe de 2,50 para 5,00: o 2º lote custa 5 x (4 x 5,00 + 1 x 10,00) = 150,00, ou 30,00 por unidade
        var priceUpdate = await Client.PutAsJsonAsync($"/api/products/{a.Id}",
            new UpdateProductRequest(a.Name, a.Unit, 5m, a.MinQuantity), Json);
        priceUpdate.EnsureSuccessStatusCode();

        var second = await CreateOrderAsync(finished.Id, 5m);
        (await Client.PostAsync($"/api/production-orders/{second.Id}/start", null)).EnsureSuccessStatusCode();
        var completed = await ReadAsync<ProductionOrderResponse>(
            await Client.PostAsync($"/api/production-orders/{second.Id}/complete", null));

        Assert.Equal(150m, completed.MaterialCost);
        var product = await GetProductAsync(finished.Id);
        Assert.Equal(10m, product.Quantity);
        Assert.Equal(25m, product.UnitCost); // (5 x 20,00 + 150,00) / 10 un, não 30,00
    }

    [Fact]
    public async Task Shortage_blocks_completion_and_changes_nothing()
    {
        var (finished, a, b) = await CreateBracketAsync(stockA: 100m, stockB: 2m);
        var order = await CreateOrderAsync(finished.Id, 5m);
        Assert.False(order.MaterialsAvailable);
        await Client.PostAsync($"/api/production-orders/{order.Id}/start", null);

        var response = await Client.PostAsync($"/api/production-orders/{order.Id}/complete", null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        var problem = await ReadAsync<JsonElement>(response);
        var shortage = problem.GetProperty("details").GetProperty("shortages")[0];
        Assert.Equal(b.Id, shortage.GetProperty("componentId").GetInt32());
        Assert.Equal(3m, shortage.GetProperty("shortage").GetDecimal());

        Assert.Equal(100m, (await GetProductAsync(a.Id)).Quantity);
        Assert.Equal(2m, (await GetProductAsync(b.Id)).Quantity);
        Assert.Equal(0m, (await GetProductAsync(finished.Id)).Quantity);
        var current = await ReadAsync<ProductionOrderResponse>(await Client.GetAsync($"/api/production-orders/{order.Id}"));
        Assert.Equal(ProductionOrderStatus.InProgress, current.Status);
    }

    [Fact]
    public async Task Planned_order_cannot_be_completed_without_starting()
    {
        var (finished, _, _) = await CreateBracketAsync(100m, 100m);
        var order = await CreateOrderAsync(finished.Id, 1m);

        var response = await Client.PostAsync($"/api/production-orders/{order.Id}/complete", null);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Cancelled_order_cannot_be_started()
    {
        var (finished, _, _) = await CreateBracketAsync(100m, 100m);
        var order = await CreateOrderAsync(finished.Id, 1m);

        var cancel = await Client.PostAsync($"/api/production-orders/{order.Id}/cancel", null);
        var start = await Client.PostAsync($"/api/production-orders/{order.Id}/start", null);

        Assert.Equal(ProductionOrderStatus.Cancelled, (await ReadAsync<ProductionOrderResponse>(cancel)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, start.StatusCode);
    }

    [Fact]
    public async Task Order_requires_a_finished_good_with_bill_of_materials()
    {
        var raw = await CreateProductAsync(ProductType.RawMaterial);
        var withoutBom = await CreateProductAsync(ProductType.FinishedGood);

        var forRaw = await Client.PostAsJsonAsync("/api/production-orders",
            new CreateProductionOrderRequest(raw.Id, 1m, null), Json);
        var forNoBom = await Client.PostAsJsonAsync("/api/production-orders",
            new CreateProductionOrderRequest(withoutBom.Id, 1m, null), Json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, forRaw.StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forNoBom.StatusCode);
    }

    [Fact]
    public async Task Listing_by_status_filters_orders()
    {
        var (finished, _, _) = await CreateBracketAsync(100m, 100m);
        var order = await CreateOrderAsync(finished.Id, 2m);
        await Client.PostAsync($"/api/production-orders/{order.Id}/start", null);

        var inProgress = await ReadAsync<PagedResult<ProductionOrderResponse>>(
            await Client.GetAsync("/api/production-orders?status=in_progress"));

        Assert.Contains(inProgress.Items, o => o.Id == order.Id);
        Assert.All(inProgress.Items, o => Assert.Equal(ProductionOrderStatus.InProgress, o.Status));
        Assert.Equal(2, inProgress.Items.First(o => o.Id == order.Id).Materials.Count); // listas de materiais carregadas em lote
    }

    [Fact]
    public async Task Unknown_status_filter_returns_bad_request()
    {
        var response = await Client.GetAsync("/api/production-orders?status=finished");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
}

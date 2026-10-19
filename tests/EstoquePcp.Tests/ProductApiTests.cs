using System.Net;
using System.Net.Http.Json;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Tests.Infrastructure;
using Microsoft.AspNetCore.Mvc;

namespace EstoquePcp.Tests;

public class ProductApiTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Created_product_starts_with_zero_stock_and_can_be_read()
    {
        var request = new CreateProductRequest(NewSku("mp"), "Chapa de aco 2mm", ProductType.RawMaterial, "kg", 12.5m, 50m);

        var response = await Client.PostAsJsonAsync("/api/products", request, Json);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await ReadAsync<ProductResponse>(response);
        Assert.Equal(request.Sku!.ToUpperInvariant(), created.Sku);
        Assert.Equal(0m, created.Quantity);
        Assert.True(created.BelowMinimum);

        var fetched = await GetProductAsync(created.Id);
        Assert.Equal("Chapa de aco 2mm", fetched.Name);
        Assert.Equal(response.Headers.Location!.ToString(), $"/api/products/{created.Id}");
    }

    [Fact]
    public async Task Duplicate_sku_returns_conflict()
    {
        var request = new CreateProductRequest(NewSku("dup"), "Produto", ProductType.RawMaterial, "un", 1m, 0m);
        (await Client.PostAsJsonAsync("/api/products", request, Json)).EnsureSuccessStatusCode();

        var second = await Client.PostAsJsonAsync("/api/products", request, Json);

        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Invalid_product_returns_field_errors()
    {
        var request = new CreateProductRequest("", "", null, "un", -1m, 0m);

        var response = await Client.PostAsJsonAsync("/api/products", request, Json);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync<ValidationProblemDetails>(response);
        Assert.Contains("sku", problem.Errors.Keys);
        Assert.Contains("name", problem.Errors.Keys);
        Assert.Contains("type", problem.Errors.Keys);
        Assert.Contains("unitCost", problem.Errors.Keys);
    }

    [Fact]
    public async Task Unknown_product_returns_not_found()
    {
        var response = await Client.GetAsync("/api/products/999999");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Bill_of_materials_only_accepts_raw_materials()
    {
        var finished = await CreateProductAsync(ProductType.FinishedGood);
        var otherFinished = await CreateProductAsync(ProductType.FinishedGood);

        var response = await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(otherFinished.Id, 1m) }, Json);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
    }

    [Fact]
    public async Task Bill_of_materials_is_replaced_and_listed()
    {
        var finished = await CreateProductAsync(ProductType.FinishedGood);
        var steel = await CreateProductAsync(ProductType.RawMaterial, unitCost: 8m);
        var screw = await CreateProductAsync(ProductType.RawMaterial, unitCost: 0.2m);

        await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(steel.Id, 1m) }, Json);
        var response = await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(steel.Id, 2.5m), new BomItemRequest(screw.Id, 4m) }, Json);

        response.EnsureSuccessStatusCode();
        var bom = await ReadAsync<List<BomItemResponse>>(response);
        Assert.Equal(2, bom.Count);
        Assert.Equal(2.5m, bom.Single(b => b.ComponentId == steel.Id).Quantity);
    }
}

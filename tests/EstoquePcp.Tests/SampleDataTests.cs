using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;
using EstoquePcp.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace EstoquePcp.Tests;

/// <summary>Dados de exemplo carregados na inicialização, em um banco só deles.</summary>
public class SampleDataTests(SeededApiFactory factory) : IClassFixture<SeededApiFactory>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    private readonly HttpClient _client = factory.CreateClient();

    private async Task<T> GetAsync<T>(string url) => (await _client.GetFromJsonAsync<T>(url, Json))!;

    [Fact]
    public async Task Sample_factory_has_products_boms_orders_and_history()
    {
        var products = await GetAsync<PagedResult<ProductResponse>>("/api/products?pageSize=200");
        Assert.Equal(7, products.TotalItems);

        // 50 suportes produzidos (custo de material 20,58 por unidade) e 30 vendidos
        var bracket = Assert.Single(products.Items, p => p.Sku == "SUP-01");
        Assert.Equal(20m, bracket.Quantity);
        Assert.Equal(20.58m, bracket.UnitCost);
        Assert.Equal(5, (await GetAsync<List<BomItemResponse>>($"/api/products/{bracket.Id}/bom")).Count);

        var orders = await GetAsync<PagedResult<ProductionOrderResponse>>("/api/production-orders");
        Assert.Equal(
            [ProductionOrderStatus.Planned, ProductionOrderStatus.InProgress, ProductionOrderStatus.Completed],
            orders.Items.Select(o => o.Status).Order());
        Assert.False(orders.Items.Single(o => o.Status == ProductionOrderStatus.Planned).MaterialsAvailable);
    }

    [Fact]
    public async Task Sample_data_feeds_every_report()
    {
        var requirements = await GetAsync<MaterialRequirementsReport>("/api/stock/requirements?shortagesOnly=true");
        var sheet = Assert.Single(requirements.Components, c => c.Sku == "CHAPA-2MM");
        Assert.Equal(410m, sheet.GrossRequirement); // 300 x 1,2 + 20 x 2,5
        Assert.Equal(170m, sheet.NetRequirement);   // 300 comprados - 60 consumidos = 240 em estoque

        var low = await GetAsync<List<LowStockItem>>("/api/stock/low");
        Assert.Equal(250m, Assert.Single(low, i => i.Sku == "EMBAL-CX").SuggestedPurchase);
        Assert.Contains(low, i => i.Sku == "SUP-01");

        var abc = await GetAsync<AbcReport>("/api/stock/abc");
        Assert.Equal("CHAPA-2MM", abc.Items[0].Sku);
        var ledger = await GetAsync<PagedResult<LedgerEntry>>("/api/stock/movements?pageSize=1");
        Assert.True(ledger.TotalItems >= 12);
    }

    [Fact]
    public async Task Seeding_is_skipped_when_the_database_already_has_products()
    {
        await using var scope = factory.Services.CreateAsyncScope();

        var seeded = await scope.ServiceProvider.GetRequiredService<SampleDataSeeder>().SeedAsync();

        Assert.False(seeded);
        Assert.Equal(7, (await GetAsync<PagedResult<ProductResponse>>("/api/products")).TotalItems);
    }
}

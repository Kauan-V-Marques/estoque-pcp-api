using EstoquePcp.Api.Domain;

namespace EstoquePcp.Tests;

public class ProductionOrderRulesTests
{
    [Fact]
    public void Planned_order_can_start()
    {
        ProductionOrderRules.EnsureCanStart(ProductionOrderStatus.Planned);
    }

    [Theory]
    [InlineData(ProductionOrderStatus.InProgress)]
    [InlineData(ProductionOrderStatus.Completed)]
    [InlineData(ProductionOrderStatus.Cancelled)]
    public void Only_planned_orders_can_start(ProductionOrderStatus status)
    {
        Assert.Throws<BusinessRuleException>(() => ProductionOrderRules.EnsureCanStart(status));
    }

    [Theory]
    [InlineData(ProductionOrderStatus.Planned)]
    [InlineData(ProductionOrderStatus.Completed)]
    [InlineData(ProductionOrderStatus.Cancelled)]
    public void Only_orders_in_progress_can_complete(ProductionOrderStatus status)
    {
        Assert.Throws<BusinessRuleException>(() => ProductionOrderRules.EnsureCanComplete(status));
    }

    [Theory]
    [InlineData(ProductionOrderStatus.Completed)]
    [InlineData(ProductionOrderStatus.Cancelled)]
    public void Finished_orders_cannot_be_cancelled(ProductionOrderStatus status)
    {
        Assert.Throws<BusinessRuleException>(() => ProductionOrderRules.EnsureCanCancel(status));
    }

    [Fact]
    public void Requirements_multiply_bom_by_order_quantity_and_report_shortage()
    {
        var bom = new[]
        {
            new BomLine(1, "ACO", "Chapa de aco", QuantityPerUnit: 2.5m, Available: 100m, UnitCost: 8m),
            new BomLine(2, "PAR", "Parafuso", QuantityPerUnit: 4m, Available: 30m, UnitCost: 0.25m)
        };

        var requirements = ProductionOrderRules.CalculateRequirements(10m, bom);

        Assert.Equal(25m, requirements[0].Required);
        Assert.Equal(0m, requirements[0].Shortage);
        Assert.Equal(40m, requirements[1].Required);
        Assert.Equal(10m, requirements[1].Shortage);
    }

    [Fact]
    public void Material_cost_is_sum_of_components_rounded_to_cents()
    {
        var bom = new[]
        {
            new BomLine(1, "ACO", "Chapa de aco", 2.5m, 100m, 8.1234m),
            new BomLine(2, "PAR", "Parafuso", 4m, 100m, 0.25m)
        };

        // 3 x (2.5 x 8.1234 + 4 x 0.25) = 3 x 21.3085 = 63.9255
        Assert.Equal(63.93m, ProductionOrderRules.MaterialCost(3m, bom));
    }

    [Theory]
    [InlineData(ProductType.RawMaterial, "raw_material")]
    [InlineData(ProductType.FinishedGood, "finished_good")]
    public void Enum_text_round_trips(ProductType type, string text)
    {
        Assert.Equal(text, EnumText.ToText(type));
        Assert.Equal(type, EnumText.Parse<ProductType>(text));
    }

    [Theory]
    // sem estoque anterior: custo do lote
    [InlineData(0, 0, 5, 100, 20)]
    // 10 un a 30,00 + 5 un produzidas por 100,00 = 400,00 / 15 un
    [InlineData(10, 30, 5, 100, 26.6667)]
    // mesmo custo antes e depois: não muda
    [InlineData(8, 20, 2, 40, 20)]
    // saldo negativo não distorce a média
    [InlineData(-3, 50, 4, 60, 15)]
    public void Weighted_average_cost_blends_existing_stock_with_the_new_batch(
        double currentQuantity, double currentCost, double addedQuantity, double addedTotal, double expected)
    {
        var cost = ProductionOrderRules.WeightedAverageCost(
            (decimal)currentQuantity, (decimal)currentCost, (decimal)addedQuantity, (decimal)addedTotal);

        Assert.Equal((decimal)expected, cost);
    }

    [Fact]
    public void Weighted_average_cost_requires_a_positive_batch()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => ProductionOrderRules.WeightedAverageCost(10m, 5m, 0m, 0m));
    }
}

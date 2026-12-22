using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Infrastructure;

namespace EstoquePcp.Tests;

public class InventoryAnalyticsTests
{
    private static ConsumptionLine Line(string sku, decimal value) => new(sku.GetHashCode(), sku, sku, 1m, value);

    [Fact]
    public void Abc_classifies_by_the_cumulative_share_of_the_items_before_each_one()
    {
        var items = InventoryAnalytics.ClassifyAbc(
        [
            Line("E", 4m), Line("A", 50m), Line("C", 10m), Line("B", 30m), Line("D", 6m)
        ]);

        Assert.Equal(["A", "B", "C", "D", "E"], items.Select(i => i.Sku));
        // acumulado antes de cada item: 0%, 50%, 80%, 90%, 96%
        Assert.Equal(["A", "A", "B", "B", "C"], items.Select(i => i.Class));
        Assert.Equal(50m, items[0].SharePercent);
        Assert.Equal(90m, items[2].CumulativePercent);
        Assert.Equal(100m, items[^1].CumulativePercent);
    }

    [Fact]
    public void Abc_top_item_is_always_class_a_even_when_it_alone_exceeds_80_percent()
    {
        var items = InventoryAnalytics.ClassifyAbc([Line("BIG", 900m), Line("MID", 90m), Line("LOW", 10m)]);

        Assert.Equal(["A", "B", "C"], items.Select(i => i.Class));
    }

    [Fact]
    public void Abc_ignores_items_without_consumption_and_handles_an_empty_period()
    {
        Assert.Empty(InventoryAnalytics.ClassifyAbc([]));
        Assert.Empty(InventoryAnalytics.ClassifyAbc([Line("ZERO", 0m)]));

        var single = Assert.Single(InventoryAnalytics.ClassifyAbc([Line("ONE", 12m), Line("ZERO", 0m)]));
        Assert.Equal("A", single.Class);
        Assert.Equal(100m, single.SharePercent);
    }

    [Theory]
    // 30 consumidos em 30 dias = 1/dia; 45 em estoque = 45 dias
    [InlineData(45, 30, 30, 45.0)]
    // 10 consumidos em 4 dias = 2,5/dia; 7 em estoque = 2,8 dias
    [InlineData(7, 10, 4, 2.8)]
    // estoque zerado: cobertura zero
    [InlineData(0, 10, 10, 0.0)]
    public void Days_of_cover_divides_stock_by_average_daily_consumption(
        double onHand, double consumed, int days, double expected)
    {
        Assert.Equal((decimal)expected, InventoryAnalytics.DaysOfCover((decimal)onHand, (decimal)consumed, days));
    }

    [Fact]
    public void Days_of_cover_is_undefined_without_consumption_and_needs_a_valid_period()
    {
        Assert.Null(InventoryAnalytics.DaysOfCover(100m, 0m, 30));
        Assert.Throws<ArgumentOutOfRangeException>(() => InventoryAnalytics.DaysOfCover(100m, 10m, 0));
    }

    [Theory]
    // repõe até o dobro do mínimo
    [InlineData(8, 20, 32)]
    [InlineData(0, 20, 40)]
    [InlineData(20, 20, 20)]
    // acima do dobro: nada a comprar
    [InlineData(50, 20, 0)]
    // sem mínimo configurado não há ponto de reposição (antes sugeria 0 e listava o produto)
    [InlineData(0, 0, 0)]
    public void Reorder_suggestion_restocks_up_to_twice_the_minimum(double onHand, double min, double expected)
    {
        Assert.Equal((decimal)expected, InventoryAnalytics.ReorderSuggestion((decimal)onHand, (decimal)min));
    }

    [Fact]
    public void Report_period_defaults_to_the_last_30_days()
    {
        var today = new DateOnly(2026, 12, 22);

        var period = ReportPeriod.Resolve(null, null, today);

        Assert.Equal(new DateOnly(2026, 11, 23), period.From);
        Assert.Equal(today, period.To);
        Assert.Equal(30, period.Days);
        Assert.Equal(new DateTime(2026, 12, 23), period.EndExclusive);
    }

    [Fact]
    public void Report_period_completes_a_missing_bound_with_30_days()
    {
        var today = new DateOnly(2026, 12, 22);

        Assert.Equal(new DateOnly(2026, 1, 30), ReportPeriod.Resolve(new DateOnly(2026, 1, 1), null, today).To);
        Assert.Equal(new DateOnly(2026, 2, 1), ReportPeriod.Resolve(null, new DateOnly(2026, 3, 2), today).From);
    }

    [Fact]
    public void Report_period_rejects_inverted_or_too_long_ranges()
    {
        var today = new DateOnly(2026, 12, 22);

        var inverted = Assert.Throws<RequestValidationException>(() =>
            ReportPeriod.Resolve(new DateOnly(2026, 5, 2), new DateOnly(2026, 5, 1), today));
        Assert.Contains("from", inverted.Errors.Keys);

        var tooLong = Assert.Throws<RequestValidationException>(() =>
            ReportPeriod.Resolve(new DateOnly(2025, 1, 1), new DateOnly(2026, 6, 1), today));
        Assert.Contains("to", tooLong.Errors.Keys);
    }

    [Theory]
    [InlineData(0, 50)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    public void Page_request_validates_bounds(int page, int pageSize)
    {
        Assert.Throws<RequestValidationException>(() => PageRequest.From(page, pageSize));
    }

    [Fact]
    public void Page_request_defaults_and_total_pages()
    {
        var page = PageRequest.From(null, null);
        Assert.Equal(new PageRequest(1, 50), page);

        var result = PagedResult<int>.Create([1, 2], PageRequest.From(3, 2), totalItems: 5);
        Assert.Equal(3, result.TotalPages);
        Assert.Equal(4, PageRequest.From(3, 2).Offset);
    }

    [Fact]
    public void Csv_escapes_separators_quotes_and_uses_invariant_numbers()
    {
        var csv = Csv.Build(["sku", "reason", "quantity"],
        [
            new object?[] { "MP-01", "Invoice 12, supplier \"ACME\"", 1234.5m },
            new object?[] { "MP-02", null, 0.125m }
        ]);

        Assert.Equal(
            "sku,reason,quantity\r\n" +
            "MP-01,\"Invoice 12, supplier \"\"ACME\"\"\",1234.5\r\n" +
            "MP-02,,0.125\r\n",
            csv);
    }
}

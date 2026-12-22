using System.Text;
using EstoquePcp.Api.Domain;

namespace EstoquePcp.Api.Features.Stock;

public static class StockEndpoints
{
    public static IEndpointRouteBuilder MapStockEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/stock").WithTags("Stock");

        group.MapPost("/movements", async (MovementRequest request, StockService service, CancellationToken ct) =>
            {
                new Validator()
                    .Check(request.ProductId > 0, "productId", "Product is required.")
                    .Check(request.Type is not null, "type", "Type must be 'in' or 'out'.")
                    .Check(request.Quantity > 0, "quantity", "Quantity must be positive.")
                    .Check(!string.IsNullOrWhiteSpace(request.Reason) && request.Reason.Trim().Length <= 200, "reason", "Reason is required (max 200 characters).")
                    .Check(request.UnitCost is null || request.Type == MovementType.In, "unitCost", "Unit cost can only be informed on entries.")
                    .Check(request.UnitCost is null or >= 0m, "unitCost", "Unit cost cannot be negative.")
                    .ThrowIfInvalid();

                return TypedResults.Ok(await service.RegisterMovementAsync(request, ct));
            })
            .WithSummary("Registers a stock entry or exit (purchase, sale, adjustment, scrap...).")
            .WithDescription("Entries may carry the purchase `unitCost`, which updates the product's weighted average cost.");

        group.MapGet("/movements", async (
                int? productId, string? type, int? productionOrderId, DateOnly? from, DateOnly? to, int? page, int? pageSize,
                StockReportService reports, CancellationToken ct) =>
            {
                var filter = LedgerFilterFrom(productId, type, productionOrderId, from, to);
                return TypedResults.Ok(await reports.LedgerAsync(filter, PageRequest.From(page, pageSize), ct));
            })
            .WithSummary("Stock ledger: every movement, newest first, filtered and paginated.");

        group.MapGet("/movements.csv", async (
                int? productId, string? type, int? productionOrderId, DateOnly? from, DateOnly? to,
                StockReportService reports, CancellationToken ct) =>
            {
                var filter = LedgerFilterFrom(productId, type, productionOrderId, from, to);
                var csv = await reports.LedgerCsvAsync(filter, ct);
                return TypedResults.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", "stock-movements.csv");
            })
            .WithSummary("Exports the stock ledger as CSV (same filters as the JSON listing, oldest first).");

        group.MapGet("/low", async (StockService service, CancellationToken ct) =>
                TypedResults.Ok(await service.LowStockAsync(ct)))
            .WithSummary("Products with a minimum quantity that are at or below it, with a purchase suggestion.")
            .WithDescription("The suggestion restocks up to twice the minimum. Products without a minimum (0) are not listed; " +
                             "their needs for open production orders are in `/api/stock/requirements`.");

        group.MapGet("/valuation", async (StockService service, CancellationToken ct) =>
                TypedResults.Ok(await service.ValuationAsync(ct)))
            .WithSummary("Inventory value (quantity x unit cost) by product type.");

        group.MapGet("/requirements", async (bool? shortagesOnly, StockReportService reports, CancellationToken ct) =>
                TypedResults.Ok(await reports.MaterialRequirementsAsync(shortagesOnly ?? false, ct)))
            .WithSummary("Material requirements of all planned and in-progress orders versus stock on hand (net purchase need).");

        group.MapGet("/abc", async (
                DateOnly? from, DateOnly? to, string? type, StockReportService reports, TimeProvider clock, CancellationToken ct) =>
            {
                var period = ReportPeriod.Resolve(from, to, Today(clock));
                return TypedResults.Ok(await reports.AbcAsync(period, EnumText.ParseFilter<ProductType>(type, "type"), ct));
            })
            .WithSummary("ABC curve of products by consumption value in the period (default: last 30 days).");

        group.MapGet("/turnover", async (
                DateOnly? from, DateOnly? to, string? type, StockReportService reports, TimeProvider clock, CancellationToken ct) =>
            {
                var period = ReportPeriod.Resolve(from, to, Today(clock));
                return TypedResults.Ok(await reports.TurnoverAsync(period, EnumText.ParseFilter<ProductType>(type, "type"), ct));
            })
            .WithSummary("Stock turnover in the period: entries, exits, average daily consumption and days of cover.");

        return app;
    }

    private static LedgerFilter LedgerFilterFrom(int? productId, string? type, int? productionOrderId, DateOnly? from, DateOnly? to)
    {
        var movementType = EnumText.ParseFilter<MovementType>(type, "type");
        new Validator()
            .Check(from is null || to is null || from <= to, "from", "'from' must be on or before 'to'.")
            .ThrowIfInvalid();
        return new LedgerFilter(productId, movementType, productionOrderId, from, to);
    }

    private static DateOnly Today(TimeProvider clock) => DateOnly.FromDateTime(clock.GetLocalNow().DateTime);
}

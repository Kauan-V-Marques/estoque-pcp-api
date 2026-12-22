using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Infrastructure;
using EstoquePcp.Tests.Infrastructure;
using MySqlConnector;

namespace EstoquePcp.Tests;

/// <summary>Contrato HTTP: concorrência otimista, paginação, erros, correlação, health checks e métricas.</summary>
public class ApiContractTests(ApiFactory factory) : ApiTestBase(factory)
{
    [Fact]
    public async Task Product_update_with_a_stale_etag_returns_412_and_keeps_the_data()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial, unitCost: 5m);
        var read = await Client.GetAsync($"/api/products/{product.Id}");
        var etag = read.Headers.ETag!.Tag;
        Assert.Equal("\"1\"", etag);

        var first = await PutWithIfMatchAsync(product, "First change", etag);
        var second = await PutWithIfMatchAsync(product, "Lost update", etag);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("\"2\"", first.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, second.StatusCode);
        var problem = await ReadAsync<JsonElement>(second);
        Assert.Equal(2, problem.GetProperty("currentVersion").GetInt32());

        var current = await GetProductAsync(product.Id);
        Assert.Equal("First change", current.Name);
        Assert.Equal(2, current.Version);
        Assert.True(current.UpdatedAt >= current.CreatedAt);
    }

    [Fact]
    public async Task Stock_movements_change_the_version_and_if_none_match_returns_304()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);

        var unchanged = await GetWithIfNoneMatchAsync(product.Id, "\"1\"");
        (await MoveAsync(product.Id, MovementType.In, 3m)).EnsureSuccessStatusCode();
        var changed = await GetWithIfNoneMatchAsync(product.Id, "\"1\"");

        Assert.Equal(HttpStatusCode.NotModified, unchanged.StatusCode);
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        Assert.Equal("\"2\"", changed.Headers.ETag!.Tag);
    }

    [Fact]
    public async Task Invalid_if_match_header_returns_bad_request()
    {
        var product = await CreateProductAsync(ProductType.RawMaterial);

        var response = await PutWithIfMatchAsync(product, "Name", "\"abc\"", validateTag: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Product_list_is_filtered_sorted_and_paginated()
    {
        var prefix = $"PG{Guid.NewGuid():N}"[..10].ToUpperInvariant();
        foreach (var (suffix, minimum) in new[] { ("A", 0m), ("B", 5m), ("C", 0m) })
        {
            var response = await Client.PostAsJsonAsync("/api/products",
                new CreateProductRequest($"{prefix}-{suffix}", $"{prefix} item {suffix}", ProductType.RawMaterial, "un", 1m, minimum), Json);
            response.EnsureSuccessStatusCode();
        }

        var page = await ReadAsync<PagedResult<ProductResponse>>(
            await Client.GetAsync($"/api/products?search={prefix}&sort=-name&pageSize=2"));
        var below = await ReadAsync<PagedResult<ProductResponse>>(
            await Client.GetAsync($"/api/products?search={prefix}&belowMinimum=true"));

        Assert.Equal(3, page.TotalItems);
        Assert.Equal(2, page.TotalPages);
        Assert.Equal([$"{prefix}-C", $"{prefix}-B"], page.Items.Select(p => p.Sku));
        Assert.Equal($"{prefix}-B", Assert.Single(below.Items).Sku);
    }

    [Theory]
    [InlineData("/api/products?sort=password")]
    [InlineData("/api/products?sort=-")]
    [InlineData("/api/production-orders?sort=status")]
    [InlineData("/api/production-orders?pageSize=0")]
    public async Task Unsupported_sorting_or_paging_returns_field_errors(string url)
    {
        var response = await Client.GetAsync(url);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await ReadAsync<JsonElement>(response);
        Assert.True(problem.TryGetProperty("errors", out _));
    }

    [Fact]
    public async Task Overdue_filter_lists_open_orders_past_their_due_date()
    {
        var steel = await CreateProductAsync(ProductType.RawMaterial);
        var finished = await CreateProductAsync(ProductType.FinishedGood);
        (await Client.PutAsJsonAsync($"/api/products/{finished.Id}/bom",
            new[] { new BomItemRequest(steel.Id, 1m) }, Json)).EnsureSuccessStatusCode();

        var late = await CreateOrderAsync(finished.Id, DateOnly.FromDateTime(DateTime.Today.AddDays(1)));
        var onTime = await CreateOrderAsync(finished.Id, DateOnly.FromDateTime(DateTime.Today.AddDays(10)));
        var lateButCancelled = await CreateOrderAsync(finished.Id, DateOnly.FromDateTime(DateTime.Today.AddDays(1)));
        await MoveDueDateAsync(DateTime.Today.AddDays(-3), late.Id, lateButCancelled.Id);
        var cancelled = await ReadAsync<ProductionOrderResponse>(
            await Client.PostAsync($"/api/production-orders/{lateButCancelled.Id}/cancel", null));

        var overdue = await ReadAsync<PagedResult<ProductionOrderResponse>>(
            await Client.GetAsync($"/api/production-orders?overdue=true&productId={finished.Id}"));
        var all = await ReadAsync<PagedResult<ProductionOrderResponse>>(
            await Client.GetAsync($"/api/production-orders?productId={finished.Id}&sort=dueDate"));

        var item = Assert.Single(overdue.Items);
        Assert.Equal(late.Id, item.Id);
        Assert.True(item.Overdue);
        Assert.Equal(3, all.TotalItems);
        Assert.False(all.Items.Single(o => o.Id == onTime.Id).Overdue);
        Assert.False(cancelled.Overdue);
        Assert.NotNull(cancelled.CancelledAt);
    }

    [Fact]
    public async Task Correlation_id_is_echoed_and_added_to_problem_details()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/products/999999");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "order-sync-42");

        var response = await Client.SendAsync(request);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("order-sync-42", response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());
        var problem = await ReadAsync<JsonElement>(response);
        Assert.Equal("order-sync-42", problem.GetProperty("correlationId").GetString());
        Assert.Equal("GET /api/products/999999", problem.GetProperty("instance").GetString());
        Assert.True(problem.TryGetProperty("traceId", out _));
    }

    [Fact]
    public async Task Unsafe_correlation_id_is_replaced_by_a_generated_one()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, "bad id\twith spaces");

        var response = await Client.SendAsync(request);

        var generated = response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        Assert.NotEqual("bad id\twith spaces", generated);
        Assert.Equal(generated, CorrelationIdMiddleware.Sanitize(generated));
    }

    [Fact]
    public async Task Malformed_json_returns_a_problem_details_400()
    {
        var response = await Client.PostAsync("/api/products",
            new StringContent("{\"sku\": \"X\", \"unitCost\": \"cheap\"", Encoding.UTF8, "application/json"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
    }

    [Fact]
    public async Task Readiness_reports_database_details_and_liveness_is_always_up()
    {
        var ready = await Client.GetAsync("/health/ready");
        var live = await Client.GetAsync("/health/live");
        var legacy = await Client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        var report = await ReadAsync<JsonElement>(ready);
        Assert.Equal("healthy", report.GetProperty("status").GetString());
        var database = report.GetProperty("checks").GetProperty("database");
        Assert.Equal("003_audit_and_concurrency", database.GetProperty("data").GetProperty("schemaVersion").GetString());
        Assert.Contains("MariaDB", database.GetProperty("data").GetProperty("serverVersion").GetString());

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal("healthy", (await ReadAsync<JsonElement>(legacy)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Stock_movements_are_counted_in_the_business_metrics()
    {
        long movements = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Name == EstoqueMetrics.MeterName && instrument.Name == "estoque.stock.movements")
                meterListener.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => Interlocked.Add(ref movements, value));
        listener.Start();

        var product = await CreateProductAsync(ProductType.RawMaterial);
        (await MoveAsync(product.Id, MovementType.In, 10m)).EnsureSuccessStatusCode();
        (await MoveAsync(product.Id, MovementType.Out, 4m)).EnsureSuccessStatusCode();

        Assert.True(Interlocked.Read(ref movements) >= 2);
    }

    private async Task<HttpResponseMessage> PutWithIfMatchAsync(
        ProductResponse product, string name, string etag, bool validateTag = true)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/products/{product.Id}")
        {
            Content = JsonContent.Create(new UpdateProductRequest(name, product.Unit, product.UnitCost, product.MinQuantity), options: Json)
        };
        if (validateTag)
            request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(etag));
        else
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await Client.SendAsync(request);
    }

    private async Task<HttpResponseMessage> GetWithIfNoneMatchAsync(int productId, string etag)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/products/{productId}");
        request.Headers.IfNoneMatch.Add(EntityTagHeaderValue.Parse(etag));
        return await Client.SendAsync(request);
    }

    private async Task<ProductionOrderResponse> CreateOrderAsync(int productId, DateOnly dueDate)
    {
        var response = await Client.PostAsJsonAsync("/api/production-orders",
            new CreateProductionOrderRequest(productId, 1m, dueDate), Json);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await ReadAsync<ProductionOrderResponse>(response);
    }

    /// <summary>A API não aceita prazo no passado, então o atraso é simulado direto no banco.</summary>
    private async Task MoveDueDateAsync(DateTime dueDate, params int[] orderIds)
    {
        await using var connection = new MySqlConnection(Factory.ConnectionString);
        await connection.ExecuteAsync(
            "UPDATE production_orders SET due_date = @dueDate WHERE id IN @orderIds", new { dueDate, orderIds });
    }
}

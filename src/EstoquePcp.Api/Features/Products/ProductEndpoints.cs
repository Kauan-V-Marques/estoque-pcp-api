using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EstoquePcp.Api.Features.Products;

public static class ProductEndpoints
{
    public static IEndpointRouteBuilder MapProductEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/products").WithTags("Products");

        group.MapGet("/", async (
                string? type, string? search, bool? belowMinimum, int? page, int? pageSize, string? sort,
                ProductRepository repository, CancellationToken ct) =>
            {
                var query = new ProductListQuery(EnumText.ParseFilter<ProductType>(type, "type"), search, belowMinimum ?? false, sort);
                return TypedResults.Ok(await repository.ListAsync(query, PageRequest.From(page, pageSize), ct));
            })
            .WithSummary("Lists products with filters (type, SKU/name, below minimum), sorting and pagination.")
            .WithDescription("`sort` accepts name, sku, quantity, unitCost or updatedAt; prefix with '-' for descending (default: name).");

        group.MapGet("/{id:int}", async Task<Results<Ok<ProductResponse>, StatusCodeHttpResult>> (
                int id, HttpContext http, ProductRepository repository, CancellationToken ct) =>
            {
                var product = await repository.GetAsync(id, ct);
                var etag = ETags.For(product.Version);
                http.Response.Headers.ETag = etag;
                return ETags.Matches(http.Request.Headers.IfNoneMatch, etag)
                    ? TypedResults.StatusCode(StatusCodes.Status304NotModified)
                    : TypedResults.Ok(product);
            })
            .WithSummary("Gets a product with its current stock.")
            .WithDescription("Returns an `ETag` with the product version; send it back in `If-None-Match` to get 304 when nothing changed.");

        group.MapPost("/", async (CreateProductRequest request, ProductRepository repository, CancellationToken ct) =>
            {
                new Validator()
                    .Check(!string.IsNullOrWhiteSpace(request.Sku) && request.Sku.Trim().Length <= 30, "sku", "SKU is required (max 30 characters).")
                    .Check(!string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 120, "name", "Name is required (max 120 characters).")
                    .Check(request.Type is not null, "type", "Type must be 'raw_material' or 'finished_good'.")
                    .Check(!string.IsNullOrWhiteSpace(request.Unit) && request.Unit.Trim().Length <= 10, "unit", "Unit is required (e.g. 'kg', 'un').")
                    .Check(request.UnitCost >= 0, "unitCost", "Unit cost cannot be negative.")
                    .Check(request.MinQuantity >= 0, "minQuantity", "Minimum quantity cannot be negative.")
                    .ThrowIfInvalid();

                var product = await repository.CreateAsync(request, ct);
                return TypedResults.Created($"/api/products/{product.Id}", product);
            })
            .WithSummary("Registers a product. Stock starts at zero and changes through stock movements.");

        group.MapPut("/{id:int}", async (
                int id, UpdateProductRequest request, HttpContext http, ProductRepository repository, CancellationToken ct) =>
            {
                new Validator()
                    .Check(!string.IsNullOrWhiteSpace(request.Name) && request.Name.Trim().Length <= 120, "name", "Name is required (max 120 characters).")
                    .Check(!string.IsNullOrWhiteSpace(request.Unit) && request.Unit.Trim().Length <= 10, "unit", "Unit is required.")
                    .Check(request.UnitCost >= 0, "unitCost", "Unit cost cannot be negative.")
                    .Check(request.MinQuantity >= 0, "minQuantity", "Minimum quantity cannot be negative.")
                    .ThrowIfInvalid();

                var expectedVersion = ETags.ParseVersion(http.Request.Headers.IfMatch);
                var product = await repository.UpdateAsync(id, request, expectedVersion, ct);
                http.Response.Headers.ETag = ETags.For(product.Version);
                return TypedResults.Ok(product);
            })
            .WithSummary("Updates product data (stock is not changed here).")
            .WithDescription("Send `If-Match` with the ETag from GET for optimistic concurrency: a stale version returns 412.");

        group.MapGet("/{id:int}/movements", async (int id, int? limit, ProductRepository repository, CancellationToken ct) =>
                TypedResults.Ok(await repository.ListMovementsAsync(id, Math.Clamp(limit ?? 50, 1, 500), ct)))
            .WithSummary("Stock movement history of a product, newest first.");

        group.MapGet("/{id:int}/bom", async (int id, ProductRepository repository, CancellationToken ct) =>
                TypedResults.Ok(await repository.GetBomAsync(id, ct)))
            .WithSummary("Bill of materials: raw materials needed to make one unit.");

        group.MapPut("/{id:int}/bom", async (int id, List<BomItemRequest> items, ProductRepository repository, CancellationToken ct) =>
            {
                var validator = new Validator()
                    .Check(items.Count > 0, "items", "The bill of materials needs at least one component.")
                    .Check(items.Select(i => i.ComponentId).Distinct().Count() == items.Count, "items", "Each component can appear only once.")
                    .Check(items.All(i => i.Quantity > 0), "items", "Component quantities must be positive.")
                    .Check(items.All(i => i.ComponentId != id), "items", "A product cannot be a component of itself.");
                validator.ThrowIfInvalid();

                return TypedResults.Ok(await repository.ReplaceBomAsync(id, items, ct));
            })
            .WithSummary("Replaces the bill of materials of a finished good.");

        return app;
    }
}

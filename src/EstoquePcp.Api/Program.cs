using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;
using EstoquePcp.Api.Infrastructure;
using Scalar.AspNetCore;

// Colunas snake_case do banco viram propriedades PascalCase (unit_cost -> UnitCost)
DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();

builder.Services.AddSingleton(sp => new Db(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Estoque")
    ?? throw new InvalidOperationException("Connection string 'Estoque' is not configured.")));
builder.Services.AddSingleton<DatabaseMigrator>();
builder.Services.AddScoped<ProductRepository>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<StockReportService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<ProductionOrderService>();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapOpenApi();
app.MapScalarApiReference(options => options.WithTitle("Estoque PCP API"));
app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

app.MapGet("/health", async (Db db, CancellationToken ct) =>
    {
        await using var connection = await db.OpenAsync(ct);
        await connection.ExecuteScalarAsync<int>("SELECT 1");
        return TypedResults.Ok(new { status = "healthy" });
    })
    .WithTags("Health");

app.MapProductEndpoints();
app.MapStockEndpoints();
app.MapProductionOrderEndpoints();

await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync();
await app.RunAsync();

public partial class Program;

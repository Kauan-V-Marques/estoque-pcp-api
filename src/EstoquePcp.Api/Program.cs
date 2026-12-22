using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using EstoquePcp.Api.Data;
using EstoquePcp.Api.Features.ProductionOrders;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;
using EstoquePcp.Api.Infrastructure;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Scalar.AspNetCore;

// Colunas snake_case do banco viram propriedades PascalCase (unit_cost -> UnitCost)
DefaultTypeMap.MatchNamesWithUnderscores = true;

var builder = WebApplication.CreateBuilder(args);

// Fora do ambiente de desenvolvimento os logs saem em JSON (um objeto por linha, com o CorrelationId no escopo)
if (!builder.Environment.IsDevelopment())
{
    builder.Logging.ClearProviders();
    builder.Logging.AddJsonConsole(options =>
    {
        options.IncludeScopes = true;
        options.UseUtcTimestamp = true;
        options.TimestampFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z' ";
    });
}

builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower)));
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
{
    var request = context.HttpContext.Request;
    context.ProblemDetails.Instance ??= $"{request.Method} {request.Path}";
    context.ProblemDetails.Extensions["correlationId"] = CorrelationIdMiddleware.Get(context.HttpContext);
});
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks().AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

// Métricas e traces via OpenTelemetry; o exportador OTLP só é ligado quando há um coletor configurado
builder.Services.AddSingleton<EstoqueMetrics>();
var otel = builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("estoque-pcp-api"))
    .WithMetrics(metrics => metrics.AddMeter(
        EstoqueMetrics.MeterName, "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Server.Kestrel"))
    .WithTracing(tracing => tracing.AddSource("Microsoft.AspNetCore"));
if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
    otel.UseOtlpExporter();

builder.Services.AddSingleton(sp => new Db(
    sp.GetRequiredService<IConfiguration>().GetConnectionString("Estoque")
    ?? throw new InvalidOperationException("Connection string 'Estoque' is not configured.")));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<DatabaseMigrator>();
builder.Services.AddScoped<ProductRepository>();
builder.Services.AddScoped<StockService>();
builder.Services.AddScoped<StockReportService>();
builder.Services.AddScoped<ProductionOrderService>();
builder.Services.AddScoped<SampleDataSeeder>();

var app = builder.Build();

app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();

app.MapOpenApi();
app.MapScalarApiReference(options => options.WithTitle("Estoque PCP API"));
app.MapGet("/", () => Results.Redirect("/scalar")).ExcludeFromDescription();

// /health/live: o processo responde; /health/ready e /health: o banco também responde
app.MapHealthChecks("/health/live", HealthResponse.Options(_ => false));
app.MapHealthChecks("/health/ready", HealthResponse.Options(check => check.Tags.Contains("ready")));
app.MapHealthChecks("/health", HealthResponse.Options(check => check.Tags.Contains("ready")));

app.MapProductEndpoints();
app.MapStockEndpoints();
app.MapProductionOrderEndpoints();

await app.Services.GetRequiredService<DatabaseMigrator>().MigrateAsync();
if (app.Configuration.GetValue<bool>("Seed:SampleData"))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<SampleDataSeeder>().SeedAsync();
}
await app.RunAsync();

public partial class Program;

using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using EstoquePcp.Api.Domain;
using EstoquePcp.Api.Features.Products;
using EstoquePcp.Api.Features.Stock;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using MySqlConnector;

namespace EstoquePcp.Tests.Infrastructure;

/// <summary>
/// Sobe a API completa apontando para um banco MariaDB exclusivo dos testes,
/// criado pelas próprias migrations e apagado no final.
/// Servidor: variável TEST_MARIADB (padrão: root/estoque em localhost:3306).
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly string _connectionString;

    /// <summary>Connection string do banco exclusivo desta fábrica (para preparar cenários direto no SQL).</summary>
    public string ConnectionString => _connectionString;

    public ApiFactory()
    {
        var server = Environment.GetEnvironmentVariable("TEST_MARIADB")
                     ?? "Server=127.0.0.1;Port=3306;User ID=root;Password=estoque";
        _connectionString = new MySqlConnectionStringBuilder(server)
        {
            Database = $"estoque_test_{Guid.NewGuid():N}"[..24]
        }.ConnectionString;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Estoque", _connectionString);
        Configure(builder);
    }

    /// <summary>Ponto de extensão para fábricas com configuração extra (ex.: dados de exemplo).</summary>
    protected virtual void Configure(IWebHostBuilder builder)
    {
    }

    public Task InitializeAsync() => Task.CompletedTask;

    async Task IAsyncLifetime.DisposeAsync()
    {
        var builder = new MySqlConnectionStringBuilder(_connectionString);
        var database = builder.Database;
        builder.Database = string.Empty;

        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.ExecuteAsync($"DROP DATABASE IF EXISTS `{database}`");
        await base.DisposeAsync();
    }
}

/// <summary>API com os dados de exemplo carregados na inicialização (Seed:SampleData=true), em um banco próprio.</summary>
public sealed class SeededApiFactory : ApiFactory
{
    protected override void Configure(IWebHostBuilder builder) => builder.UseSetting("Seed:SampleData", "true");
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}

[Collection(ApiCollection.Name)]
public abstract class ApiTestBase(ApiFactory factory)
{
    protected static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    protected ApiFactory Factory { get; } = factory;

    protected HttpClient Client { get; } = factory.CreateClient();

    protected static string NewSku(string prefix) => $"{prefix}-{Guid.NewGuid():N}"[..20].ToUpperInvariant();

    protected async Task<T> ReadAsync<T>(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<T>(Json))!;

    protected async Task<ProductResponse> CreateProductAsync(
        ProductType type, decimal unitCost = 0, decimal minQuantity = 0, string unit = "un")
    {
        var response = await Client.PostAsJsonAsync("/api/products",
            new CreateProductRequest(NewSku(type == ProductType.RawMaterial ? "MP" : "PA"), $"Produto {type}", type, unit, unitCost, minQuantity),
            Json);
        response.EnsureSuccessStatusCode();
        return await ReadAsync<ProductResponse>(response);
    }

    protected async Task<HttpResponseMessage> MoveAsync(int productId, MovementType type, decimal quantity) =>
        await Client.PostAsJsonAsync("/api/stock/movements",
            new MovementRequest(productId, type, quantity, "Teste automatizado"), Json);

    protected async Task<ProductResponse> GetProductAsync(int id) =>
        await ReadAsync<ProductResponse>(await Client.GetAsync($"/api/products/{id}"));
}

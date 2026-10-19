using System.Reflection;
using Dapper;
using MySqlConnector;

namespace EstoquePcp.Api.Data;

/// <summary>
/// Cria o banco se ele não existir e aplica, em ordem, os scripts de Migrations/
/// que ainda não foram executados (controle na tabela schema_migrations).
/// </summary>
public sealed class DatabaseMigrator(Db db, ILogger<DatabaseMigrator> logger)
{
    private const string ResourcePrefix = "EstoquePcp.Api.Data.Migrations.";

    public async Task MigrateAsync(CancellationToken ct = default)
    {
        await CreateDatabaseIfMissingAsync(ct);

        await using var connection = await db.OpenAsync(ct);
        await connection.ExecuteAsync("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version    VARCHAR(100) PRIMARY KEY,
                applied_at DATETIME(6)  NOT NULL DEFAULT CURRENT_TIMESTAMP(6)
            )
            """);

        var applied = (await connection.QueryAsync<string>("SELECT version FROM schema_migrations")).ToHashSet();

        foreach (var (version, sql) in LoadScripts().Where(s => !applied.Contains(s.Version)))
        {
            logger.LogInformation("Aplicando migration {Version}", version);
            await connection.ExecuteAsync(new CommandDefinition(sql, cancellationToken: ct));
            await connection.ExecuteAsync("INSERT INTO schema_migrations (version) VALUES (@version)", new { version });
        }
    }

    private async Task CreateDatabaseIfMissingAsync(CancellationToken ct)
    {
        var builder = new MySqlConnectionStringBuilder(db.ConnectionString);
        var database = builder.Database;
        builder.Database = string.Empty;

        await using var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync(ct);
        await connection.ExecuteAsync(
            $"CREATE DATABASE IF NOT EXISTS `{database.Replace("`", "``")}` CHARACTER SET utf8mb4 COLLATE utf8mb4_unicode_ci");
    }

    private static IEnumerable<(string Version, string Sql)> LoadScripts()
    {
        var assembly = Assembly.GetExecutingAssembly();
        foreach (var name in assembly.GetManifestResourceNames()
                     .Where(n => n.StartsWith(ResourcePrefix) && n.EndsWith(".sql"))
                     .Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            yield return (name[ResourcePrefix.Length..^4], reader.ReadToEnd());
        }
    }
}

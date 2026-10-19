using MySqlConnector;

namespace EstoquePcp.Api.Data;

/// <summary>Abre conexões com o MariaDB usando a connection string configurada.</summary>
public sealed class Db(string connectionString)
{
    public string ConnectionString { get; } = connectionString;

    public async Task<MySqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var connection = new MySqlConnection(ConnectionString);
        await connection.OpenAsync(ct);
        return connection;
    }
}

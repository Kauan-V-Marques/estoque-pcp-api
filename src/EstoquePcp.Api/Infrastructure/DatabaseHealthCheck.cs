using System.Data.Common;
using System.Diagnostics;
using Dapper;
using EstoquePcp.Api.Data;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace EstoquePcp.Api.Infrastructure;

/// <summary>Prontidão: o banco responde e as migrations foram aplicadas (informa versão do servidor, do schema e latência).</summary>
public sealed class DatabaseHealthCheck(Db db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var connection = await db.OpenAsync(cancellationToken);
            var serverVersion = await connection.ExecuteScalarAsync<string>("SELECT VERSION()");
            var schemaVersion = await connection.ExecuteScalarAsync<string?>("SELECT MAX(version) FROM schema_migrations");

            return HealthCheckResult.Healthy("Database is reachable.", new Dictionary<string, object>
            {
                ["serverVersion"] = serverVersion ?? "unknown",
                ["schemaVersion"] = schemaVersion ?? "none",
                ["latencyMs"] = Math.Round(Stopwatch.GetElapsedTime(started).TotalMilliseconds, 1)
            });
        }
        catch (DbException ex)
        {
            return HealthCheckResult.Unhealthy("Database is unreachable.", ex);
        }
    }
}

/// <summary>Resposta JSON dos health checks, com o status e os dados de cada verificação.</summary>
public static class HealthResponse
{
    public static HealthCheckOptions Options(Func<HealthCheckRegistration, bool> predicate) => new()
    {
        Predicate = predicate,
        ResponseWriter = WriteAsync
    };

    private static Task WriteAsync(HttpContext context, HealthReport report) =>
        context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString().ToLowerInvariant(),
            durationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 1),
            checks = report.Entries.ToDictionary(
                entry => entry.Key,
                entry => new
                {
                    status = entry.Value.Status.ToString().ToLowerInvariant(),
                    description = entry.Value.Description,
                    durationMs = Math.Round(entry.Value.Duration.TotalMilliseconds, 1),
                    data = entry.Value.Data
                })
        });
}

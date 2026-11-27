using BlobDock.Core.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BlobDock.Api.Health;

public sealed class PostgresHealthCheck(BlobDockDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default) =>
        await db.Database.CanConnectAsync(cancellationToken)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Cannot connect to PostgreSQL.");
}

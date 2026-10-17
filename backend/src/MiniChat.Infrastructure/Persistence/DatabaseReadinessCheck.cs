using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace MiniChat.Infrastructure.Persistence;

public sealed class DatabaseReadinessCheck(IServiceScopeFactory scopeFactory) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext healthContext, CancellationToken cancellationToken = default)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Resolve inside the guarded scope so missing/invalid configuration is also unready.
            await using var scope = scopeFactory.CreateAsyncScope();
            var context = scope.ServiceProvider.GetRequiredService<MiniChatDbContext>();
            var connected = await context.Database.CanConnectAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            return connected ? HealthCheckResult.Healthy() : HealthCheckResult.Unhealthy("Database unavailable.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // Never attach provider exceptions: health reports/logs must not expose secrets.
            return HealthCheckResult.Unhealthy("Database unavailable.");
        }
    }
}

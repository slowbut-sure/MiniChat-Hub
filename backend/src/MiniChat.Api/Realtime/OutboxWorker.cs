using MiniChat.Application.Outbox;

namespace MiniChat.Api.Realtime;

public sealed class OutboxWorker(IServiceScopeFactory scopes, ILogger<OutboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await DispatchOneAsync(stoppingToken)) continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning("Outbox storage operation failed; type {ExceptionType}", exception.GetType().Name);
            }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task<bool> DispatchOneAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<IOutboxStore>();
        var delivery = await store.ClaimAsync(ct);
        if (delivery is null) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await scope.ServiceProvider.GetRequiredService<IOutboxPublisher>().PublishAsync(delivery, timeout.Token);
            await store.CompleteAsync(delivery, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            logger.LogWarning("Outbox event {EventId} attempt {Attempt} failed; type {ExceptionType}",
                delivery.EventId, delivery.Attempts, exception.GetType().Name);
            await store.RetryAsync(delivery, exception.GetType().Name, ct);
        }
        return true;
    }
}

using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using MiniChat.Api.Configuration;

namespace MiniChat.Api.Realtime;

// Separate from HTTP limiting: one bucket per connected transport, removed on every exit path.
public sealed class HubTrafficFilter(TrafficLimits limits) : IHubFilter
{
    private readonly ConcurrentDictionary<string, TokenBucketRateLimiter> buckets = new();
    public async Task OnConnectedAsync(HubLifetimeContext context, Func<HubLifetimeContext, Task> next)
    {
        var bucket = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        { TokenLimit = limits.HubBurst, TokensPerPeriod = limits.HubPerSecond, ReplenishmentPeriod = TimeSpan.FromSeconds(1), QueueLimit = 0, AutoReplenishment = false });
        buckets[context.Context.ConnectionId] = bucket;
        try { await next(context); }
        catch { Remove(context.Context.ConnectionId); throw; }
    }
    public async ValueTask<object?> InvokeMethodAsync(HubInvocationContext context, Func<HubInvocationContext, ValueTask<object?>> next)
    {
        if (!buckets.TryGetValue(context.Context.ConnectionId, out var bucket)) throw new HubException("connection_unavailable");
        bucket.TryReplenish();
        using var lease = bucket.AttemptAcquire();
        if (!lease.IsAcquired) return new SubscriptionResult(false, null,
            new("hub_rate_limited", "Too many hub invocations. Try again later.", context.Context.ConnectionId));
        return await next(context);
    }
    public async Task OnDisconnectedAsync(HubLifetimeContext context, Exception? exception, Func<HubLifetimeContext, Exception?, Task> next)
    {
        try { await next(context, exception); }
        finally { Remove(context.Context.ConnectionId); }
    }
    private void Remove(string id) { if (buckets.TryRemove(id, out var bucket)) bucket.Dispose(); }
}

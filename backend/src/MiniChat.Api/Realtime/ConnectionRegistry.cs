using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Rooms;

namespace MiniChat.Api.Realtime;

// Single-instance registry. All access is guarded by the shared gate, including REST leave.
// A single bounded gate avoids retaining a semaphore for every room/user ever seen.
public sealed class ConnectionRegistry(IHubContext<ChatHub> hub, ILogger<ConnectionRegistry> logger) : IRoomSubscriptions
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Connection> connections = [];
    private readonly Dictionary<Guid, HashSet<string>> userConnections = [];
    private sealed record Connection(Guid UserId, Action Abort, HashSet<Guid> Rooms);
    public static string Group(Guid roomId) => $"room:{roomId:D}";

    public async ValueTask<IAsyncDisposable> EnterAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        return new GateLease(gate);
    }

    private sealed class GateLease(SemaphoreSlim gate) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() { gate.Release(); return ValueTask.CompletedTask; }
    }

    internal void Connect(string connectionId, Guid userId, Action abort)
    {
        connections.Add(connectionId, new(userId, abort, []));
        if (!userConnections.TryGetValue(userId, out var ids)) userConnections[userId] = ids = [];
        ids.Add(connectionId);
    }

    internal void Disconnect(string connectionId)
    {
        if (!connections.Remove(connectionId, out var connection)) return;
        var ids = userConnections[connection.UserId];
        ids.Remove(connectionId);
        if (ids.Count == 0) userConnections.Remove(connection.UserId);
    }

    internal async Task SubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection)) throw new InvalidOperationException();
        if (connection.Rooms.Contains(roomId)) return;
        // Track before adding: even a partially successful transport operation can be cleaned up.
        connection.Rooms.Add(roomId);
        try { await hub.Groups.AddToGroupAsync(connectionId, Group(roomId), ct); }
        catch { RequestAbort(connection); throw; }
    }

    internal async Task UnsubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection) || !connection.Rooms.Contains(roomId)) return;
        try
        {
            await hub.Groups.RemoveFromGroupAsync(connectionId, Group(roomId), ct);
            connection.Rooms.Remove(roomId);
        }
        catch { RequestAbort(connection); throw; }
    }

    // Caller holds the gate. No request-aborted token after membership was deleted.
    public async Task RevokeAsync(Guid roomId, Guid userId, bool notify)
    {
        if (!userConnections.TryGetValue(userId, out var ids)) return;
        var targets = ids.ToArray();
        var cleanupFailed = false;
        foreach (var id in targets.Where(id => connections[id].Rooms.Contains(roomId)))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await UnsubscribeAsync(id, roomId, timeout.Token); }
            catch (Exception exception)
            {
                cleanupFailed = true;
                // Abort is only requested, not confirmed here. Retain the entry until disconnect
                // or a successful retry, and never report complete cleanup based on Abort alone.
                logger.LogWarning("Subscription cleanup failed for room {RoomId}; abort requested; type {ExceptionType}",
                    roomId, exception.GetType().Name);
            }
        }
        var notificationFailed = false;
        if (notify)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                // Include tabs that never subscribed, so they can refresh room lists too.
                await hub.Clients.Clients(targets).SendAsync("RoomAccessRevoked", new RoomAccessRevokedDto(roomId), timeout.Token);
            }
            catch (Exception exception)
            {
                notificationFailed = true;
                logger.LogWarning("Room access revocation event failed for room {RoomId}; type {ExceptionType}", roomId, exception.GetType().Name);
            }
        }
        if (cleanupFailed) throw new RoomFailure("subscription_cleanup_failed");
        if (notificationFailed) throw new RoomFailure("revocation_event_failed");
    }

    private void RequestAbort(Connection connection)
    {
        try { connection.Abort(); }
        catch (Exception exception)
        {
            logger.LogWarning("Connection abort request failed; type {ExceptionType}", exception.GetType().Name);
        }
    }
}

public sealed record RoomAccessRevokedDto(Guid RoomId);

using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Rooms;

namespace MiniChat.Api.Realtime;

// Single-instance registry. All access is guarded by the shared gate, including REST leave.
// A single bounded gate avoids retaining a semaphore for every room/user ever seen.
public sealed class ConnectionRegistry(IHubContext<ChatHub> hub, ILogger<ConnectionRegistry> logger) : IRoomSubscriptions
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Connection> connections = [];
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

    internal void Connect(string connectionId, Guid userId, Action abort) =>
        connections.Add(connectionId, new(userId, abort, []));
    internal void Disconnect(string connectionId) => connections.Remove(connectionId);

    internal async Task SubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection)) throw new InvalidOperationException();
        if (connection.Rooms.Contains(roomId)) return;
        // Track before adding: even a partially successful transport operation can be cleaned up.
        connection.Rooms.Add(roomId);
        try { await hub.Groups.AddToGroupAsync(connectionId, Group(roomId), ct); }
        catch { connection.Abort(); connections.Remove(connectionId); throw; }
    }

    internal async Task UnsubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection) || !connection.Rooms.Contains(roomId)) return;
        try
        {
            await hub.Groups.RemoveFromGroupAsync(connectionId, Group(roomId), ct);
            connection.Rooms.Remove(roomId);
        }
        catch { connection.Abort(); connections.Remove(connectionId); throw; }
    }

    // Caller holds the gate. No request-aborted token after membership was deleted.
    public async Task RevokeAsync(Guid roomId, Guid userId)
    {
        foreach (var pair in connections.Where(pair => pair.Value.UserId == userId && pair.Value.Rooms.Contains(roomId)).ToArray())
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await UnsubscribeAsync(pair.Key, roomId, timeout.Token); }
            catch (Exception exception)
            {
                // Unsubscribe already aborted the affected connection. Never log raw exceptions.
                logger.LogWarning("Subscription cleanup failed for room {RoomId}; connection aborted; type {ExceptionType}",
                    roomId, exception.GetType().Name);
            }
        }
    }
}

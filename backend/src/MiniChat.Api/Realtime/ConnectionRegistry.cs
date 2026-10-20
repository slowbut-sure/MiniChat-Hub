using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Rooms;

namespace MiniChat.Api.Realtime;

// Single-instance registry. All access is guarded by the shared gate, including REST leave.
// A single bounded gate avoids retaining a semaphore for every room/user ever seen.
public sealed class ConnectionRegistry(IHubContext<ChatHub> hub, ILogger<ConnectionRegistry> logger, TimeProvider clock, MiniChat.Api.Configuration.TrafficLimits limits) : IRoomSubscriptions
{
    private readonly TypingLeases typing = new();
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<string, Connection> connections = [];
    private readonly Dictionary<Guid, HashSet<string>> userConnections = [];
    private sealed record Connection(Guid UserId, string Username, Action Abort, HashSet<Guid> Rooms, HashSet<Guid> ActiveRooms);
    private long presenceRevision;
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

    internal void Connect(string connectionId, Guid userId, string username, Action abort)
    {
        if (connections.Count >= limits.TotalConnections || (userConnections.TryGetValue(userId, out var existing) && existing.Count >= limits.ConnectionsPerUser))
            throw new HubException("connection_limit");
        connections.Add(connectionId, new(userId, username, abort, [], []));
        if (!userConnections.TryGetValue(userId, out var ids)) userConnections[userId] = ids = [];
        ids.Add(connectionId);
    }

    internal async Task DisconnectAsync(string connectionId)
    {
        if (!connections.Remove(connectionId, out var connection)) return;
        await ClearTypingAsync(connectionId, null);
        foreach (var room in connection.ActiveRooms)
            if (!IsOnline(room, connection.UserId)) await PublishPresenceAsync(room, connection, false);
        var ids = userConnections[connection.UserId];
        ids.Remove(connectionId);
        if (ids.Count == 0) userConnections.Remove(connection.UserId);
    }

    internal async Task SubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection)) throw new InvalidOperationException();
        if (!connection.ActiveRooms.Contains(roomId) && connection.Rooms.Count >= limits.RoomsPerConnection) throw new RoomFailure("subscription_limit");
        try
        {
            if (connection.ActiveRooms.Contains(roomId)) { await SnapshotAsync(connectionId, roomId, ct); return; }
            // Track before adding: even a partially successful transport operation can be cleaned up.
            connection.Rooms.Add(roomId);
            await hub.Groups.AddToGroupAsync(connectionId, Group(roomId), ct);
            var wasOnline = IsOnline(roomId, connection.UserId);
            connection.ActiveRooms.Add(roomId);
            if (!wasOnline) await PublishPresenceAsync(roomId, connection, true);
            await SnapshotAsync(connectionId, roomId, ct);
        }
        catch { RequestAbort(connection); throw; }
    }

    internal async Task UnsubscribeAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        if (!connections.TryGetValue(connectionId, out var connection) || !connection.Rooms.Contains(roomId)) return;
        await RemovePresenceAsync(connection, roomId);
        await ClearTypingAsync(connectionId, roomId);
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
        // Exclude every revoked tab before sending anything, including on group cleanup failure.
        var wasOnline = IsOnline(roomId, userId);
        foreach (var id in targets) connections[id].ActiveRooms.Remove(roomId);
        if (wasOnline) await PublishPresenceAsync(roomId, connections[targets[0]], false);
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

    internal void CheckTyping(string connectionId, Guid roomId)
    {
        if (!connections.TryGetValue(connectionId, out var connection) || !connection.ActiveRooms.Contains(roomId))
            throw new RoomFailure("subscription_required");
        if (!typing.Allow(connectionId, clock.GetUtcNow())) throw new RoomFailure("typing_rate_limited");
    }

    internal Task SetTypingAsync(string connectionId, Guid roomId, Guid userId, string username, bool value) =>
        PublishTypingAsync(typing.Change(connectionId, roomId, userId, username, value, clock.GetUtcNow()));

    private async Task ClearTypingAsync(string connectionId, Guid? roomId)
    {
        foreach (var value in typing.Remove(connectionId, roomId, clock.GetUtcNow())) await PublishTypingAsync(value);
    }

    private async Task PublishTypingAsync(UserTypingChangedDto value)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try { await SendRoomAsync(value.RoomId, "UserTypingChanged", value, timeout.Token); }
        catch (Exception exception) { logger.LogWarning("Typing event failed; type {ExceptionType}", exception.GetType().Name); }
    }

    public async Task PublishMessageAsync(MiniChat.Application.Messages.MessageDto message, CancellationToken ct)
    {
        await using var lease = await EnterAsync(ct);
        await SendRoomAsync(message.RoomId, "MessageCreated", message, ct);
    }

    // Caller holds the gate. Group removal/abort may fail, but revoked subscriptions
    // are already inactive and must never receive subsequent room events.
    private Task SendRoomAsync(Guid roomId, string method, object payload, CancellationToken ct)
    {
        var excluded = connections.Where(item => item.Value.Rooms.Contains(roomId) && !item.Value.ActiveRooms.Contains(roomId))
            .Select(item => item.Key).ToArray();
        var clients = excluded.Length == 0 ? hub.Clients.Group(Group(roomId)) : hub.Clients.GroupExcept(Group(roomId), excluded);
        return clients.SendAsync(method, payload, ct);
    }

    private bool IsOnline(Guid roomId, Guid userId) => connections.Values.Any(value => value.UserId == userId && value.ActiveRooms.Contains(roomId));

    private async Task RemovePresenceAsync(Connection connection, Guid roomId)
    {
        if (connection.ActiveRooms.Remove(roomId) && !IsOnline(roomId, connection.UserId))
            await PublishPresenceAsync(roomId, connection, false);
    }

    private Task SnapshotAsync(string connectionId, Guid roomId, CancellationToken ct)
    {
        var users = connections.Values.Where(value => value.ActiveRooms.Contains(roomId))
            .DistinctBy(value => value.UserId).Select(value => new PresenceUserDto(value.UserId, value.Username))
            .OrderBy(value => value.UserId).ToArray();
        return hub.Clients.Client(connectionId).SendAsync("RoomPresenceSnapshot",
            new RoomPresenceSnapshotDto(roomId, users, PresenceRevision()), ct);
    }

    private string PresenceRevision() => presenceRevision.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private async Task PublishPresenceAsync(Guid roomId, Connection connection, bool online)
    {
        presenceRevision++;
        var targets = connections.Where(item => item.Value.ActiveRooms.Contains(roomId)).Select(item => item.Key).ToArray();
        if (targets.Length == 0) return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        try
        {
            // Registry recipients exclude revoked tabs even if SignalR group cleanup failed.
            await hub.Clients.Clients(targets).SendAsync("RoomPresenceChanged",
                new RoomPresenceChangedDto(roomId, new(connection.UserId, connection.Username), online, PresenceRevision()), timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Presence event failed; type {ExceptionType}", exception.GetType().Name);
            // Force a new subscription/snapshot instead of retaining a silently stale view.
            foreach (var id in targets) RequestAbort(connections[id]);
        }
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

public sealed record PresenceUserDto(Guid UserId, string Username);
public sealed record RoomPresenceSnapshotDto(Guid RoomId, PresenceUserDto[] Users, string Revision);
public sealed record RoomPresenceChangedDto(Guid RoomId, PresenceUserDto User, bool IsOnline, string Revision);

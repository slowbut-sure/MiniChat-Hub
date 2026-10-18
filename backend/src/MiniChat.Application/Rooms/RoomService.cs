using MiniChat.Domain.Rooms;

namespace MiniChat.Application.Rooms;

public sealed class RoomService(IRoomStore store, TimeProvider clock, IRoomSubscriptions subscriptions)
{
    public async Task<RoomDto> CreateAsync(Guid caller, string name, string? description, RoomVisibility visibility, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 100 || description?.Length > 500 || !Enum.IsDefined(visibility))
            throw new RoomFailure("validation_failed");
        var room = new ChatRoom(Guid.NewGuid(), name, description, visibility, caller, clock.GetUtcNow().UtcDateTime);
        await store.CreateAsync(room, new RoomMember(room.Id, caller, room.CreatedAtUtc), ct);
        return Map(room, true);
    }

    public async Task<RoomDto> GetAsync(Guid roomId, Guid caller, CancellationToken ct) =>
        Map((await RequireMemberAsync(roomId, caller, ct)).Room, true);

    public async Task<RoomAccess> RequireMemberAsync(Guid roomId, Guid caller, CancellationToken ct)
    {
        var access = await VisibleAsync(roomId, caller, ct);
        if (!access.IsMember) throw new RoomFailure("membership_required");
        return access;
    }

    private async Task<RoomAccess> VisibleAsync(Guid roomId, Guid caller, CancellationToken ct)
    {
        var access = await store.FindAsync(roomId, caller, ct);
        if (access is null || (access.Room.Visibility == RoomVisibility.Private && !access.IsMember))
            throw new RoomFailure("room_not_found");
        return access;
    }

    public async Task JoinAsync(Guid roomId, Guid caller, CancellationToken ct)
    {
        await using var gate = await subscriptions.EnterAsync(ct);
        var access = await VisibleAsync(roomId, caller, ct);
        if (access.Room.Visibility != RoomVisibility.Public) throw new RoomFailure("private_join_forbidden");
        await store.AddMemberAsync(new RoomMember(roomId, caller, clock.GetUtcNow().UtcDateTime), ct);
    }

    public async Task AddMemberAsync(Guid roomId, Guid caller, string username, CancellationToken ct)
    {
        await using var gate = await subscriptions.EnterAsync(ct);
        var access = await RequireMemberAsync(roomId, caller, ct);
        if (access.Room.OwnerId != caller) throw new RoomFailure("owner_required");
        if (access.Room.Visibility != RoomVisibility.Private) throw new RoomFailure("private_room_required");
        var userId = await store.FindUserAsync(username, ct) ?? throw new RoomFailure("user_not_found");
        await store.AddMemberAsync(new RoomMember(roomId, userId, clock.GetUtcNow().UtcDateTime), ct);
    }

    public async Task LeaveAsync(Guid roomId, Guid caller, CancellationToken ct)
    {
        await using var gate = await subscriptions.EnterAsync(ct);
        var access = await store.FindAsync(roomId, caller, ct);
        if (access?.Room.OwnerId == caller) throw new RoomFailure("owner_cannot_leave");
        var deleted = false;
        try
        {
            await store.RemoveMemberAsync(roomId, caller, ct);
            deleted = true;
        }
        finally
        {
            // A canceled command can have an uncertain commit outcome. Fail closed for subscriptions
            // even then; a still-member caller can subscribe again after this gate is released.
            await subscriptions.RevokeAsync(roomId, caller, notify: deleted);
        }
    }

    public async Task<CursorPage<RoomDto>> ListAsync(Guid caller, bool mine, string? cursor, int limit, CancellationToken ct)
    {
        ValidateLimit(limit);
        var scope = mine ? $"mine:{caller}" : "public";
        var rows = await store.ListAsync(caller, mine, RoomCursor.Parse(cursor, scope), limit + 1, ct);
        var items = rows.Take(limit).ToArray();
        var more = rows.Count > limit;
        return new(items, more ? new RoomCursor(scope, items[^1].CreatedAtUtc, items[^1].Id).Encode() : null, more);
    }

    public async Task<CursorPage<MemberDto>> MembersAsync(Guid roomId, Guid caller, string? cursor, int limit, CancellationToken ct)
    {
        await RequireMemberAsync(roomId, caller, ct);
        ValidateLimit(limit);
        var scope = $"members:{roomId}";
        var rows = await store.MembersAsync(roomId, RoomCursor.Parse(cursor, scope), limit + 1, ct);
        var items = rows.Take(limit).ToArray();
        var more = rows.Count > limit;
        return new(items, more ? new RoomCursor(scope, items[^1].JoinedAtUtc, items[^1].UserId).Encode() : null, more);
    }

    private static void ValidateLimit(int limit)
    {
        if (limit is < 1 or > 100) throw new RoomFailure("validation_failed");
    }

    private static RoomDto Map(ChatRoom room, bool member) => new(room.Id, room.Name, room.Description,
        room.Visibility == RoomVisibility.Public ? "public" : "private", room.OwnerId, room.CreatedAtUtc, member);
}

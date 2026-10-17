using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Rooms;
using MiniChat.Domain.Rooms;

namespace MiniChat.Infrastructure.Persistence;

public sealed class RoomStore(MiniChatDbContext db, ILookupNormalizer normalizer) : IRoomStore
{
    public async Task CreateAsync(ChatRoom room, RoomMember owner, CancellationToken ct)
    {
        // One SaveChanges transaction commits both rows or neither.
        db.ChatRooms.Add(room);
        db.RoomMembers.Add(owner);
        await db.SaveChangesAsync(ct);
    }

    public Task<RoomAccess?> FindAsync(Guid roomId, Guid callerId, CancellationToken ct) =>
        db.ChatRooms.AsNoTracking().Where(room => room.Id == roomId)
            .Select(room => new RoomAccess(room, db.RoomMembers.Any(member => member.RoomId == room.Id && member.UserId == callerId)))
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<RoomDto>> ListAsync(Guid callerId, bool mine, RoomCursor? cursor, int take, CancellationToken ct)
    {
        var query = db.ChatRooms.AsNoTracking().Where(room => mine
            ? db.RoomMembers.Any(member => member.RoomId == room.Id && member.UserId == callerId)
            : room.Visibility == RoomVisibility.Public);
        if (cursor is not null)
            query = query.Where(room => room.CreatedAtUtc < cursor.Time || (room.CreatedAtUtc == cursor.Time && room.Id.CompareTo(cursor.Id) < 0));
        return await query.OrderByDescending(room => room.CreatedAtUtc).ThenByDescending(room => room.Id).Take(take)
            .Select(room => new RoomDto(room.Id, room.Name, room.Description,
                room.Visibility == RoomVisibility.Public ? "public" : "private", room.OwnerId, room.CreatedAtUtc,
                db.RoomMembers.Any(member => member.RoomId == room.Id && member.UserId == callerId))).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<MemberDto>> MembersAsync(Guid roomId, RoomCursor? cursor, int take, CancellationToken ct)
    {
        var query = db.RoomMembers.AsNoTracking().Where(member => member.RoomId == roomId);
        if (cursor is not null)
            query = query.Where(member => member.JoinedAtUtc < cursor.Time || (member.JoinedAtUtc == cursor.Time && member.UserId.CompareTo(cursor.Id) < 0));
        return await query.OrderByDescending(member => member.JoinedAtUtc).ThenByDescending(member => member.UserId).Take(take)
            .Join(db.Users, member => member.UserId, user => user.Id,
                (member, user) => new MemberDto(member.UserId, user.UserName!, member.JoinedAtUtc)).ToListAsync(ct);
    }

    public Task<Guid?> FindUserAsync(string username, CancellationToken ct)
    {
        var normalized = normalizer.NormalizeName(username);
        return db.Users.Where(user => user.NormalizedUserName == normalized).Select(user => (Guid?)user.Id).SingleOrDefaultAsync(ct);
    }

    public async Task AddMemberAsync(RoomMember member, CancellationToken ct)
    {
        // The composite PK arbitrates concurrent inserts without an error/aborted transaction.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "RoomMembers" ("RoomId", "UserId", "JoinedAtUtc")
            VALUES ({member.RoomId}, {member.UserId}, {member.JoinedAtUtc})
            ON CONFLICT ("RoomId", "UserId") DO NOTHING
            """, ct);
    }

    public async Task RemoveMemberAsync(Guid roomId, Guid userId, CancellationToken ct) =>
        await db.RoomMembers.Where(member => member.RoomId == roomId && member.UserId == userId).ExecuteDeleteAsync(ct);
}

using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Authentication;
using MiniChat.Application.Messages;
using MiniChat.Application.Persistence;
using MiniChat.Application.Rooms;
using MiniChat.Domain.Messages;
using MiniChat.Domain.Notifications;
using MiniChat.Application.Notifications;
using Microsoft.AspNetCore.Identity;

namespace MiniChat.Infrastructure.Persistence;

public sealed class MessageStore(MiniChatDbContext db, RoomService rooms, IRoomSequenceAllocator sequences,
    TimeProvider clock, ILookupNormalizer normalizer) : IMessageStore
{
    public async Task<SendMessageResult> SendAsync(Guid roomId, Guid senderId, MessageContent content, Guid clientMessageId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        // DELETE membership must wait until this send commits. Acquire before checking permission;
        // if leave wins first, the subsequent fresh membership check denies the request.
        var lockedMembers = await db.RoomMembers.FromSqlInterpolated($"""
            SELECT * FROM "RoomMembers" WHERE "RoomId" = {roomId} AND "UserId" = {senderId} FOR SHARE
            """).AsNoTracking().ToListAsync(ct);
        var access = await rooms.RequireMemberAsync(roomId, senderId, ct);
        // A join may commit between the lock query and permission query. Never send based on
        // that new, unlocked row; the caller can retry once their membership has settled.
        if (lockedMembers.Count == 0)
            throw new RoomFailure(access.Room.Visibility == MiniChat.Domain.Rooms.RoomVisibility.Private
                ? "room_not_found" : "membership_required");

        // Savepoint lets a duplicate undo the counter increment without releasing membership locks.
        await transaction.CreateSavepointAsync("before_message", ct);
        var sequence = await sequences.NextAsync(roomId, ct);
        var message = new Message(Guid.NewGuid(), roomId, senderId, content, clientMessageId,
            sequence, clock.GetUtcNow().UtcDateTime);
        var inserted = await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Messages" ("Id", "RoomId", "SenderId", "Content", "CreatedAtUtc", "ClientMessageId", "Sequence")
            VALUES ({message.Id}, {message.RoomId}, {message.SenderId}, {message.Content.Value},
                    {message.CreatedAtUtc}, {message.ClientMessageId}, {message.Sequence})
            ON CONFLICT ("SenderId", "ClientMessageId") DO NOTHING
            """, ct);
        if (inserted == 0) await transaction.RollbackToSavepointAsync("before_message", ct);

        // Under READ COMMITTED this sees the winner, even when a concurrent insert made us wait.
        // Reading the stored row also preserves PostgreSQL's timestamp precision for every retry.
        var stored = await Project(db.Messages.Where(item => item.SenderId == senderId && item.ClientMessageId == clientMessageId))
            .SingleAsync(ct);
        MessageService.EnsureSamePayload(stored, roomId, content);
        if (inserted == 1)
        {
            db.OutboxEvents.Add(OutboxEvent.Create("MessageCreated", roomId, stored, stored.CreatedAtUtc));
            var names = Mentions.Parse(content.Value).Select(name => normalizer.NormalizeName(name)!).ToArray();
            if (names.Length > 0)
            {
                // Row SHARE locks serialize recipient leave with this transaction. A leave
                // already committed excludes that recipient; a later leave waits for commit.
                var recipients = await db.RoomMembers.FromSqlInterpolated($"""
                    SELECT m.* FROM "RoomMembers" m JOIN "AspNetUsers" u ON u."Id" = m."UserId"
                    WHERE m."RoomId" = {roomId} AND m."UserId" <> {senderId}
                      AND u."NormalizedUserName" = ANY ({names})
                    ORDER BY m."UserId" FOR SHARE OF m
                    """).AsNoTracking().ToListAsync(ct);
                foreach (var member in recipients)
                {
                    var notification = new Notification(Guid.NewGuid(), member.UserId, roomId, stored.Id, stored.CreatedAtUtc);
                    db.Notifications.Add(notification);
                    db.OutboxEvents.Add(OutboxEvent.Create("NotificationCreated", member.UserId,
                        new NotificationDto(notification.Id, roomId, stored.Id, "mention", stored.CreatedAtUtc, null, null), stored.CreatedAtUtc));
                }
            }
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return new(stored, inserted == 1);
    }

    public async Task<MessagePage> ReadAsync(Guid roomId, Guid callerId, MessageQuery request, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var access = await rooms.RequireMemberAsync(roomId, callerId, ct);
        var highWatermark = request.ThroughSequence ?? access.Room.LastMessageSequence;
        if (highWatermark > access.Room.LastMessageSequence) throw new MessageFailure("validation_failed");
        var query = db.Messages.AsNoTracking().Where(message => message.RoomId == roomId && message.Sequence <= highWatermark);
        if (request.BeforeSequence is { } before) query = query.Where(message => message.Sequence < before);
        if (request.AfterSequence is { } after) query = query.Where(message => message.Sequence > after);
        var forward = request.AfterSequence.HasValue;
        var ordered = forward ? query.OrderBy(message => message.Sequence) : query.OrderByDescending(message => message.Sequence);
        var rows = await Project(ordered.Take(request.Limit + 1)).ToListAsync(ct);
        var more = rows.Count > request.Limit;
        var items = rows.Take(request.Limit).ToArray();
        if (!forward) Array.Reverse(items);
        await transaction.CommitAsync(ct);
        return new(items, more, more && !forward ? items[0].Sequence : null,
            more && forward ? items[^1].Sequence : null, highWatermark.ToString(CultureInfo.InvariantCulture));
    }

    private IQueryable<MessageDto> Project(IQueryable<Message> query) => query.Select(message => new MessageDto(
        message.Id, message.RoomId,
        new AccountDto(message.SenderId, db.Users.Where(user => user.Id == message.SenderId).Select(user => user.UserName!).Single()),
        message.Content.Value, message.CreatedAtUtc, message.ClientMessageId, message.Sequence.ToString(CultureInfo.InvariantCulture)));
}

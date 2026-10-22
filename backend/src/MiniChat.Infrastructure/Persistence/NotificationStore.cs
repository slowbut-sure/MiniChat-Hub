using System.Data;
using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Notifications;
using MiniChat.Application.Rooms;

namespace MiniChat.Infrastructure.Persistence;

public sealed class NotificationStore(MiniChatDbContext db, TimeProvider clock) : INotificationStore
{
    public async Task<IReadOnlyList<NotificationDto>> ListAsync(Guid userId, RoomCursor? cursor, int take, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var query = db.Notifications.AsNoTracking().Where(item => item.RecipientId == userId);
        if (cursor is not null) query = query.Where(item => item.CreatedAtUtc < cursor.Time || (item.CreatedAtUtc == cursor.Time && item.Id.CompareTo(cursor.Id) < 0));
        var rows = await query.OrderByDescending(item => item.CreatedAtUtc).ThenByDescending(item => item.Id).Take(take)
            .Select(item => new NotificationDto(item.Id, item.RoomId, item.MessageId, "mention", item.CreatedAtUtc, item.ReadAtUtc, null)).ToListAsync(ct);
        var ids = rows.Select(item => item.MessageId).ToArray();
        // Unauthorized message content is never fetched, including from public rooms.
        var previews = await db.Messages.AsNoTracking().Where(message => ids.Contains(message.Id)
                && db.RoomMembers.Any(member => member.RoomId == message.RoomId && member.UserId == userId))
            .Select(message => new { message.Id, message.Content }).ToListAsync(ct);
        var byId = previews.ToDictionary(item => item.Id, item => item.Content.Value[..Math.Min(200, item.Content.Value.Length)]);
        var result = rows.Select(item => item with { Preview = byId.GetValueOrDefault(item.MessageId) }).ToArray();
        await transaction.CommitAsync(ct);
        return result;
    }
    public Task<int> UnreadCountAsync(Guid userId, CancellationToken ct) =>
        db.Notifications.CountAsync(item => item.RecipientId == userId && item.ReadAtUtc == null, ct);
    public async Task<DateTime?> ReadAsync(Guid userId, Guid id, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        // Atomic conditional UPDATE preserves the first timestamp under concurrent reads.
        await db.Notifications.Where(item => item.Id == id && item.RecipientId == userId && item.ReadAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAtUtc, now), ct);
        var read = await db.Notifications.Where(item => item.Id == id && item.RecipientId == userId).Select(item => item.ReadAtUtc).SingleOrDefaultAsync(ct);
        if (read.HasValue)
        {
            db.OutboxEvents.Add(OutboxEvent.Create("NotificationRead", userId, new NotificationReadDto(id, read!.Value), now));
            await db.SaveChangesAsync(ct);
        }
        await transaction.CommitAsync(ct);
        return read;
    }
    public async Task<DateTime> ReadAllAsync(Guid userId, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        await db.Notifications.Where(item => item.RecipientId == userId && item.ReadAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAtUtc, now), ct);
        // Preserve read-all's cross-tab invalidation even when every item is already read.
        db.OutboxEvents.Add(OutboxEvent.Create("NotificationRead", userId, new NotificationReadDto(null, now), now));
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return now;
    }
}

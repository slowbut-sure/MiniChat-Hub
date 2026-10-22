using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Outbox;

namespace MiniChat.Infrastructure.Persistence;

public sealed class OutboxStore(MiniChatDbContext db, TimeProvider clock) : IOutboxStore
{
    public async Task<OutboxDelivery?> ClaimAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var rows = await db.OutboxEvents.FromSqlInterpolated($"""
            SELECT * FROM "OutboxEvents"
            WHERE "ProcessedAtUtc" IS NULL AND "NextAttemptAtUtc" <= {now}
            ORDER BY "NextAttemptAtUtc", "CreatedAtUtc", "EventId"
            LIMIT 1 FOR UPDATE SKIP LOCKED
            """).ToListAsync(ct);
        var row = rows.SingleOrDefault();
        if (row is null) return null;
        row.Attempts++;
        row.NextAttemptAtUtc = now.AddSeconds(30);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return new(row.EventId, row.EventType, row.TargetId, row.Payload, row.Attempts);
    }

    public async Task CompleteAsync(OutboxDelivery delivery, CancellationToken ct) =>
        await db.OutboxEvents.Where(row => row.EventId == delivery.EventId && row.Attempts == delivery.Attempts && row.ProcessedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ProcessedAtUtc, clock.GetUtcNow().UtcDateTime)
                .SetProperty(row => row.LastErrorType, (string?)null), ct);

    public async Task RetryAsync(OutboxDelivery delivery, string errorType, CancellationToken ct)
    {
        var next = clock.GetUtcNow().UtcDateTime.AddSeconds(Math.Min(60, Math.Pow(2, Math.Min(delivery.Attempts - 1, 6))));
        await db.OutboxEvents.Where(row => row.EventId == delivery.EventId && row.Attempts == delivery.Attempts && row.ProcessedAtUtc == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.NextAttemptAtUtc, next)
                .SetProperty(row => row.LastErrorType, errorType.Length <= 128 ? errorType : "PublishFailure"), ct);
    }
}

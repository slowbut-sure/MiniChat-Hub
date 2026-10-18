using System.Text.RegularExpressions;
using MiniChat.Application.Rooms;

namespace MiniChat.Application.Notifications;

public static partial class Mentions
{
    // Whitespace/start or opening punctuation before @; whitespace/end or closing
    // punctuation after the complete ASCII username. Emails and partial tokens do not match.
    [GeneratedRegex("(?:^|[\\s(\\[{,;:!?])@([A-Za-z0-9_]{3,32})(?=$|[\\s)\\]},;:!?.])", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
    public static IReadOnlyList<string> Parse(string content) => Pattern().Matches(content)
        .Select(match => match.Groups[1].Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
}

public sealed record NotificationDto(Guid Id, Guid RoomId, Guid MessageId, string Type,
    DateTime CreatedAtUtc, DateTime? ReadAtUtc, string? Preview);
public sealed record RecipientNotification(Guid RecipientId, NotificationDto Notification);
// A null ID is an invalidation: refetch the list/count, never mark new arrivals read blindly.
public sealed record NotificationReadDto(Guid? NotificationId, DateTime ReadAtUtc);
public sealed record UnreadCountDto(int Count);
public interface INotificationEvents
{
    Task CreatedAsync(RecipientNotification notification);
    Task ReadAsync(Guid userId, NotificationReadDto notification);
}
public interface INotificationStore
{
    Task<IReadOnlyList<NotificationDto>> ListAsync(Guid userId, RoomCursor? cursor, int take, CancellationToken ct);
    Task<int> UnreadCountAsync(Guid userId, CancellationToken ct);
    Task<DateTime?> ReadAsync(Guid userId, Guid id, CancellationToken ct);
    Task<DateTime> ReadAllAsync(Guid userId, CancellationToken ct);
}
public sealed class NotificationService(INotificationStore store, INotificationEvents events)
{
    public async Task<CursorPage<NotificationDto>> ListAsync(Guid userId, string? cursor, int limit, CancellationToken ct)
    {
        if (limit is < 1 or > 100) throw new RoomFailure("validation_failed");
        var scope = $"notifications:{userId}";
        var rows = await store.ListAsync(userId, RoomCursor.Parse(cursor, scope), limit + 1, ct);
        var items = rows.Take(limit).ToArray();
        var more = rows.Count > limit;
        return new(items, more ? new RoomCursor(scope, items[^1].CreatedAtUtc, items[^1].Id).Encode() : null, more);
    }
    public async Task<UnreadCountDto> CountAsync(Guid userId, CancellationToken ct) => new(await store.UnreadCountAsync(userId, ct));
    public async Task ReadAsync(Guid userId, Guid id, CancellationToken ct)
    {
        var read = await store.ReadAsync(userId, id, ct) ?? throw new RoomFailure("notification_not_found");
        await events.ReadAsync(userId, new(id, read));
    }
    public async Task ReadAllAsync(Guid userId, CancellationToken ct)
    {
        var read = await store.ReadAllAsync(userId, ct);
        await events.ReadAsync(userId, new(null, read));
    }
}

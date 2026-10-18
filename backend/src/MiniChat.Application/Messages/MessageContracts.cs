using MiniChat.Application.Authentication;
using MiniChat.Domain.Messages;
using MiniChat.Application.Notifications;

namespace MiniChat.Application.Messages;

public sealed record MessageDto(Guid Id, Guid RoomId, AccountDto Sender, string Content,
    DateTime CreatedAtUtc, Guid ClientMessageId, string Sequence);
public sealed record SendMessageResult(MessageDto Message, bool Created)
{
    public IReadOnlyList<RecipientNotification> Notifications { get; init; } = [];
}
public sealed record MessagePage(IReadOnlyList<MessageDto> Items, bool HasMore,
    string? NextBeforeSequence, string? NextAfterSequence, string HighWatermarkSequence);
public sealed record MessageQuery(long? BeforeSequence, long? AfterSequence, long? ThroughSequence, int Limit);
public sealed class MessageFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
}

// Atomic message persistence, including database membership checks in the same transaction.
public interface IMessageStore
{
    Task<SendMessageResult> SendAsync(Guid roomId, Guid senderId, MessageContent content, Guid clientMessageId, CancellationToken ct);
    Task<MessagePage> ReadAsync(Guid roomId, Guid callerId, MessageQuery query, CancellationToken ct);
}

public sealed class MessageService(IMessageStore store, IMessageEvents events, INotificationEvents notifications)
{
    public async Task<SendMessageResult> SendAsync(Guid roomId, Guid senderId, string content, Guid clientMessageId, CancellationToken ct)
    {
        MessageContent validated;
        try { validated = new MessageContent(content); }
        catch (ArgumentException) { throw new MessageFailure("validation_failed"); }
        // PostgreSQL text cannot store U+0000. Reject it rather than fail with a database error.
        if (clientMessageId == Guid.Empty || validated.Value.Contains('\0')) throw new MessageFailure("validation_failed");
        var result = await store.SendAsync(roomId, senderId, validated, clientMessageId, ct);
        // Store returns only after COMMIT. A disconnected HTTP caller must not cancel publication.
        if (result.Created) await events.PublishCreatedAsync(result.Message);
        await Task.WhenAll(result.Notifications.Select(notifications.CreatedAsync));
        return result;
    }

    public Task<MessagePage> ReadAsync(Guid roomId, Guid callerId, MessageQuery query, CancellationToken ct)
    {
        if (query.Limit is < 1 or > 100 || query.BeforeSequence is <= 0 || query.AfterSequence is < 0
            || (query.BeforeSequence.HasValue && query.AfterSequence.HasValue)
            || (query.ThroughSequence.HasValue && (!query.AfterSequence.HasValue || query.ThroughSequence < query.AfterSequence)))
            throw new MessageFailure("validation_failed");
        return store.ReadAsync(roomId, callerId, query, ct);
    }

    public static void EnsureSamePayload(MessageDto stored, Guid roomId, MessageContent content)
    {
        if (stored.RoomId != roomId || !string.Equals(stored.Content, content.Value, StringComparison.Ordinal))
            throw new MessageFailure("idempotency_conflict");
    }
}

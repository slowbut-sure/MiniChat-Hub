using MiniChat.Domain.Common;

namespace MiniChat.Domain.Messages;

public sealed class Message
{
    private Message() { }

    public Message(Guid id, Guid roomId, Guid senderId, MessageContent content,
        Guid clientMessageId, long sequence, DateTime createdAtUtc)
    {
        Id = EntityValidation.Id(id, nameof(id));
        RoomId = EntityValidation.Id(roomId, nameof(roomId));
        SenderId = EntityValidation.Id(senderId, nameof(senderId));
        ArgumentNullException.ThrowIfNull(content);
        Content = content;
        ClientMessageId = EntityValidation.Id(clientMessageId, nameof(clientMessageId));
        if (sequence <= 0) throw new ArgumentOutOfRangeException(nameof(sequence));
        Sequence = sequence;
        CreatedAtUtc = EntityValidation.Utc(createdAtUtc, nameof(createdAtUtc));
    }

    public Guid Id { get; private set; }
    public Guid RoomId { get; private set; }
    public Guid SenderId { get; private set; }
    public MessageContent Content { get; private set; } = null!;
    public DateTime CreatedAtUtc { get; private set; }
    public Guid ClientMessageId { get; private set; }
    public long Sequence { get; private set; }
}

using MiniChat.Domain.Common;

namespace MiniChat.Domain.Notifications;

public enum NotificationType { Mention }

public sealed class Notification
{
    private Notification() { }

    public Notification(Guid id, Guid recipientId, Guid roomId, Guid messageId, DateTime createdAtUtc)
    {
        Id = EntityValidation.Id(id, nameof(id));
        RecipientId = EntityValidation.Id(recipientId, nameof(recipientId));
        RoomId = EntityValidation.Id(roomId, nameof(roomId));
        MessageId = EntityValidation.Id(messageId, nameof(messageId));
        CreatedAtUtc = EntityValidation.Utc(createdAtUtc, nameof(createdAtUtc));
        Type = NotificationType.Mention;
    }

    public Guid Id { get; private set; }
    public Guid RecipientId { get; private set; }
    public Guid RoomId { get; private set; }
    public Guid MessageId { get; private set; }
    public NotificationType Type { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? ReadAtUtc { get; private set; }
}

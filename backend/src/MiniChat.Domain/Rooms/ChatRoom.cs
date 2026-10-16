using MiniChat.Domain.Common;

namespace MiniChat.Domain.Rooms;

public enum RoomVisibility { Public, Private }

public sealed class ChatRoom
{
    private ChatRoom() { }

    public ChatRoom(Guid id, string name, string? description, RoomVisibility visibility, Guid ownerId, DateTime createdAtUtc)
    {
        Id = EntityValidation.Id(id, nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        name = name.Trim();
        if (name.Length > 100) throw new ArgumentException("Room name exceeds 100 characters.", nameof(name));
        if (description?.Length > 500) throw new ArgumentException("Description exceeds 500 characters.", nameof(description));
        if (!Enum.IsDefined(visibility)) throw new ArgumentOutOfRangeException(nameof(visibility));
        Name = name;
        Description = description;
        Visibility = visibility;
        OwnerId = EntityValidation.Id(ownerId, nameof(ownerId));
        CreatedAtUtc = EntityValidation.Utc(createdAtUtc, nameof(createdAtUtc));
    }

    public Guid Id { get; private set; }
    public string Name { get; private set; } = null!;
    public string? Description { get; private set; }
    public RoomVisibility Visibility { get; private set; }
    public Guid OwnerId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    // Database-managed; allocated inside the same transaction that inserts a message.
    public long LastMessageSequence { get; private set; }
}

using MiniChat.Domain.Common;

namespace MiniChat.Domain.Rooms;

public sealed class RoomMember
{
    private RoomMember() { }

    public RoomMember(Guid roomId, Guid userId, DateTime joinedAtUtc)
    {
        RoomId = EntityValidation.Id(roomId, nameof(roomId));
        UserId = EntityValidation.Id(userId, nameof(userId));
        JoinedAtUtc = EntityValidation.Utc(joinedAtUtc, nameof(joinedAtUtc));
    }

    public Guid RoomId { get; private set; }
    public Guid UserId { get; private set; }
    public DateTime JoinedAtUtc { get; private set; }
}

namespace MiniChat.Application.Persistence;

/// <summary>
/// Allocates a room-local sequence in the caller's active persistence transaction.
/// The caller must insert the message and commit in that same transaction.
/// No standalone allocation or implicit commit is allowed.
/// </summary>
public interface IRoomSequenceAllocator
{
    Task<long> NextAsync(Guid roomId, CancellationToken cancellationToken = default);
}

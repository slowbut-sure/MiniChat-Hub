namespace MiniChat.Application.Rooms;

// Coordinates subscription changes with REST leave on the single backend instance.
public interface IRoomSubscriptions
{
    ValueTask<IAsyncDisposable> EnterAsync(CancellationToken ct);
    Task RevokeAsync(Guid roomId, Guid userId, bool notify);
}

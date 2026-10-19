using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace MiniChat.Api.Realtime;

[Authorize]
public sealed class ChatHub(ChatSubscriptions subscriptions) : Hub
{
    public override Task OnConnectedAsync() => subscriptions.ConnectAsync(Context);
    public override Task OnDisconnectedAsync(Exception? exception) => subscriptions.DisconnectAsync(Context.ConnectionId);
    public Task<SubscriptionResult> SetTyping(Guid roomId, bool isTyping) => subscriptions.SetTypingAsync(Context, roomId, isTyping);
    public Task<SubscriptionResult> SubscribeRoom(Guid roomId) => subscriptions.SubscribeAsync(Context, roomId);
    public Task<SubscriptionResult> UnsubscribeRoom(Guid roomId) => subscriptions.UnsubscribeAsync(Context, roomId);
}

public sealed class SubjectUserIdProvider : IUserIdProvider
{
    public string? GetUserId(HubConnectionContext connection) =>
        Guid.TryParse(connection.User.FindFirst("sub")?.Value, out var id) && id != Guid.Empty ? id.ToString("D") : null;
}

public sealed record SubscriptionData(Guid RoomId);
public sealed record SubscriptionError(string Code, string Message, string TraceId);
public sealed record SubscriptionResult(bool Success, SubscriptionData? Data, SubscriptionError? Error);

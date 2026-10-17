using System.Diagnostics;
using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Rooms;

namespace MiniChat.Api.Realtime;

public sealed class ChatSubscriptions(ConnectionRegistry registry, RoomService rooms, ILogger<ChatSubscriptions> logger)
{
    public async Task ConnectAsync(HubCallerContext context)
    {
        if (!Guid.TryParse(context.UserIdentifier, out var userId) || userId == Guid.Empty)
        {
            context.Abort();
            return;
        }
        await using var gate = await registry.EnterAsync(context.ConnectionAborted);
        registry.Connect(context.ConnectionId, userId, context.Abort);
    }

    public async Task DisconnectAsync(string connectionId)
    {
        await using var gate = await registry.EnterAsync(CancellationToken.None);
        registry.Disconnect(connectionId);
    }

    public Task<SubscriptionResult> SubscribeAsync(HubCallerContext context, Guid roomId) => ChangeAsync(context, roomId, true);
    public Task<SubscriptionResult> UnsubscribeAsync(HubCallerContext context, Guid roomId) => ChangeAsync(context, roomId, false);

    private async Task<SubscriptionResult> ChangeAsync(HubCallerContext context, Guid roomId, bool subscribe)
    {
        if (roomId == Guid.Empty) return Failure(context, "validation_failed");
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.ConnectionAborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await using var gate = await registry.EnterAsync(timeout.Token);
            if (subscribe)
            {
                await rooms.RequireMemberAsync(roomId, Guid.Parse(context.UserIdentifier!), timeout.Token);
                await registry.SubscribeAsync(context.ConnectionId, roomId, timeout.Token);
            }
            else await registry.UnsubscribeAsync(context.ConnectionId, roomId, timeout.Token);
            return new(true, new(roomId), null);
        }
        catch (RoomFailure failure) { return Failure(context, failure.Code); }
        catch (Exception exception)
        {
            logger.LogWarning("Hub subscription failed; type {ExceptionType}", exception.GetType().Name);
            return Failure(context, "service_unavailable");
        }
    }

    private static SubscriptionResult Failure(HubCallerContext context, string code) => new(false, null,
        new(code, "The subscription operation could not be completed.",
            Activity.Current?.TraceId.ToString() ?? context.ConnectionId));
}

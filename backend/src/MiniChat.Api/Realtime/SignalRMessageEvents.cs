using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Messages;

namespace MiniChat.Api.Realtime;

public sealed class SignalRMessageEvents(IHubContext<ChatHub> hub, ILogger<SignalRMessageEvents> logger) : IMessageEvents
{
    public async Task PublishCreatedAsync(MessageDto message)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hub.Clients.Group(ConnectionRegistry.Group(message.RoomId))
                .SendAsync("MessageCreated", message, timeout.Token);
        }
        catch (Exception exception)
        {
            // Persistence has committed. Never turn this into a failed-save REST response.
            logger.LogWarning("Message event publish failed after commit; message {MessageId}; room {RoomId}; type {ExceptionType}",
                message.Id, message.RoomId, exception.GetType().Name);
        }
    }
}

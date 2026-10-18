using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Notifications;

namespace MiniChat.Api.Realtime;

public sealed class SignalRNotificationEvents(IHubContext<ChatHub> hub, ILogger<SignalRNotificationEvents> logger) : INotificationEvents
{
    public Task CreatedAsync(RecipientNotification notification) => Publish(notification.RecipientId, "NotificationCreated", notification.Notification);
    public Task ReadAsync(Guid userId, NotificationReadDto notification) => Publish(userId, "NotificationRead", notification);
    private async Task Publish<T>(Guid userId, string name, T value)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await hub.Clients.User(userId.ToString("D")).SendAsync(name, value, timeout.Token);
        }
        catch (Exception exception)
        {
            logger.LogWarning("Notification event {EventName} failed after commit; exception type {ExceptionType}", name, exception.GetType().Name);
        }
    }
}

using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using MiniChat.Application.Outbox;

namespace MiniChat.Api.Realtime;

public sealed class SignalROutboxPublisher(ConnectionRegistry registry, IHubContext<ChatHub> hub) : IOutboxPublisher
{
    public async Task PublishAsync(OutboxDelivery delivery, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(delivery.Payload);
        var payload = document.RootElement;
        if (payload.GetProperty("version").GetInt32() != 1) throw new InvalidOperationException("Unsupported event version");
        switch (delivery.EventType)
        {
            case "MessageCreated":
                await registry.PublishMessageAsync(delivery.TargetId, payload, ct);
                break;
            case "NotificationCreated":
            case "NotificationRead":
                await hub.Clients.User(delivery.TargetId.ToString("D")).SendAsync(delivery.EventType, payload, ct);
                break;
            default: throw new InvalidOperationException("Unsupported event type");
        }
    }
}

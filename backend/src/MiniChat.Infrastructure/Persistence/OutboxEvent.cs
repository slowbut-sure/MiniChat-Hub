using System.Text.Json;
using System.Text.Json.Nodes;

namespace MiniChat.Infrastructure.Persistence;

// Infrastructure delivery state, not a chat-domain entity.
public sealed class OutboxEvent
{
    public Guid EventId { get; private set; }
    public string EventType { get; private set; } = "";
    public Guid TargetId { get; private set; }
    public string Payload { get; private set; } = "";
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime NextAttemptAtUtc { get; set; }
    public int Attempts { get; set; }
    public DateTime? ProcessedAtUtc { get; set; }
    public string? LastErrorType { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static OutboxEvent Create<T>(string eventType, Guid targetId, T dto, DateTime now)
    {
        var id = Guid.NewGuid();
        var payload = JsonSerializer.SerializeToNode(dto, JsonOptions)!.AsObject();
        payload["eventId"] = JsonValue.Create(id);
        payload["version"] = 1;
        return new() { EventId = id, EventType = eventType, TargetId = targetId,
            Payload = payload.ToJsonString(JsonOptions), CreatedAtUtc = now, NextAttemptAtUtc = now };
    }
}

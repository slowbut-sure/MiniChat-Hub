namespace MiniChat.Application.Outbox;

public sealed record OutboxDelivery(Guid EventId, string EventType, Guid TargetId, string Payload, int Attempts);

public interface IOutboxStore
{
    // Claim commits before returning. The lease expires after a process crash.
    Task<OutboxDelivery?> ClaimAsync(CancellationToken ct);
    Task CompleteAsync(OutboxDelivery delivery, CancellationToken ct);
    Task RetryAsync(OutboxDelivery delivery, string errorType, CancellationToken ct);
}

public interface IOutboxPublisher
{
    // Throw on transport failure: the worker owns retry and acknowledgement.
    Task PublishAsync(OutboxDelivery delivery, CancellationToken ct);
}

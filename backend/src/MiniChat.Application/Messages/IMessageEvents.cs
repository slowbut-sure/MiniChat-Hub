namespace MiniChat.Application.Messages;

public interface IMessageEvents
{
    // Best-effort after commit. Implementations must contain/report transport failures safely.
    Task PublishCreatedAsync(MessageDto message);
}

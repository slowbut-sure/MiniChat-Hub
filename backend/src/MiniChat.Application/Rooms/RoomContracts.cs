using System.Text.Json;
using MiniChat.Domain.Rooms;

namespace MiniChat.Application.Rooms;

public sealed record RoomDto(Guid Id, string Name, string? Description, string Visibility,
    Guid OwnerId, DateTime CreatedAtUtc, bool IsMember);
public sealed record MemberDto(Guid UserId, string Username, DateTime JoinedAtUtc);
public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);
public sealed record RoomAccess(ChatRoom Room, bool IsMember);
public sealed class RoomFailure(string code) : Exception(code)
{
    public string Code { get; } = code;
}

public sealed record RoomCursor(string Scope, DateTime Time, Guid Id)
{
    public string Encode() => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(this))
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static RoomCursor? Parse(string? value, string scope)
    {
        if (value is null) return null;
        try
        {
            if (value.Length > 512) throw new FormatException();
            var text = value.Replace('-', '+').Replace('_', '/');
            text = text.PadRight((text.Length + 3) / 4 * 4, '=');
            var cursor = JsonSerializer.Deserialize<RoomCursor>(Convert.FromBase64String(text));
            if (cursor is null || cursor.Scope != scope || cursor.Time.Kind != DateTimeKind.Utc || cursor.Id == Guid.Empty)
                throw new FormatException();
            return cursor;
        }
        catch (Exception exception) when (exception is FormatException or JsonException or ArgumentException)
        {
            throw new RoomFailure("invalid_cursor");
        }
    }
}

// Only persistence operations needed by room use cases; no generic repository.
public interface IRoomStore
{
    Task CreateAsync(ChatRoom room, RoomMember owner, CancellationToken ct);
    Task<RoomAccess?> FindAsync(Guid roomId, Guid callerId, CancellationToken ct);
    Task<IReadOnlyList<RoomDto>> ListAsync(Guid callerId, bool mine, RoomCursor? cursor, int take, CancellationToken ct);
    Task<IReadOnlyList<MemberDto>> MembersAsync(Guid roomId, RoomCursor? cursor, int take, CancellationToken ct);
    Task<Guid?> FindUserAsync(string username, CancellationToken ct);
    Task AddMemberAsync(RoomMember member, CancellationToken ct);
    Task RemoveMemberAsync(Guid roomId, Guid userId, CancellationToken ct);
}

namespace MiniChat.Api.Realtime;

// Access only while holding ConnectionRegistry's gate. Expired leases never count as typing.
public sealed class TypingLeases
{
    private readonly Dictionary<(string Connection, Guid Room), (Guid User, string Username, DateTimeOffset Until)> leases = [];
    private readonly Dictionary<string, (double Tokens, DateTimeOffset At)> limits = [];
    private long revision;

    public bool Allow(string connection, DateTimeOffset now)
    {
        var previous = limits.GetValueOrDefault(connection, (Tokens: 4d, At: now));
        var tokens = Math.Min(4, previous.Tokens + Math.Max(0, (now - previous.At).TotalSeconds) * 2);
        limits[connection] = (tokens >= 1 ? tokens - 1 : tokens, now);
        return tokens >= 1;
    }

    public UserTypingChangedDto Change(string connection, Guid room, Guid user, string username, bool typing, DateTimeOffset now)
    {
        foreach (var key in leases.Where(item => item.Value.Until <= now).Select(item => item.Key).ToArray()) leases.Remove(key);
        if (typing) leases[(connection, room)] = (user, username, now.AddSeconds(5));
        else leases.Remove((connection, room));
        var until = leases.Where(item => item.Key.Room == room && item.Value.User == user)
            .Select(item => item.Value.Until).DefaultIfEmpty(now).Max();
        return new(room, user, username, until > now, (int)(until - now).TotalMilliseconds, (++revision).ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public UserTypingChangedDto[] Remove(string connection, Guid? room, DateTimeOffset now)
    {
        var removed = leases.Where(item => item.Key.Connection == connection && (room == null || item.Key.Room == room)).ToArray();
        var events = removed.Select(item => Change(connection, item.Key.Room, item.Value.User, item.Value.Username, false, now)).ToArray();
        if (room == null) limits.Remove(connection);
        return events;
    }
}

public sealed record UserTypingChangedDto(Guid RoomId, Guid UserId, string Username, bool IsTyping, int ExpiresInMilliseconds, string Revision);

namespace MiniChat.Domain.Common;

internal static class EntityValidation
{
    public static Guid Id(Guid value, string name) =>
        value != Guid.Empty ? value : throw new ArgumentException("An ID cannot be empty.", name);

    public static DateTime Utc(DateTime value, string name) =>
        value.Kind == DateTimeKind.Utc ? value : throw new ArgumentException("Time must be UTC.", name);
}

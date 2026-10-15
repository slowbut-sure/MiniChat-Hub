namespace MiniChat.Domain.Messages;

/// <summary>Plain text preserved exactly, limited to 2,000 UTF-16 code units.</summary>
public sealed record MessageContent
{
    public const int MaxLength = 2_000;

    public string Value { get; }

    public MessageContent(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Message content cannot be empty or whitespace.", nameof(value));
        }

        if (value.Length > MaxLength)
        {
            throw new ArgumentException($"Message content cannot exceed {MaxLength} UTF-16 code units.", nameof(value));
        }

        Value = value;
    }

    // Avoid exposing chat content through the record's generated ToString().
    public override string ToString() => nameof(MessageContent);
}

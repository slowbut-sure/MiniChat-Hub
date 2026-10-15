using MiniChat.Domain.Messages;
using Xunit;

namespace MiniChat.UnitTests.Domain;

public sealed class MessageContentTests
{
    [Theory]
    [InlineData("a")]
    [InlineData("Xin chào @an_nguyen")]
    [InlineData("  hello\r\nworld\t  ")]
    [InlineData("<script>alert('plain text')</script>")]
    public void Constructor_PreservesValidText(string value)
    {
        var content = new MessageContent(value);

        Assert.Equal(value, content.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\r\n\t")]
    [InlineData("\u00A0\u2003")]
    public void Constructor_RejectsEmptyOrWhitespace(string value)
    {
        Assert.Throws<ArgumentException>(() => new MessageContent(value));
    }

    [Fact]
    public void Constructor_RejectsNull()
    {
        Assert.Throws<ArgumentNullException>(() => new MessageContent(null!));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1_999)]
    [InlineData(2_000)]
    public void Constructor_AcceptsLengthWithinLimit(int length)
    {
        var value = new string('a', length);

        Assert.Equal(value, new MessageContent(value).Value);
    }

    [Theory]
    [InlineData(2_001)]
    [InlineData(4_000)]
    public void Constructor_RejectsLengthOverLimit(int length)
    {
        Assert.Throws<ArgumentException>(() => new MessageContent(new string('a', length)));
    }

    [Fact]
    public void Constructor_CountsEmojiAsTwoUtf16CodeUnits()
    {
        var atLimit = string.Concat(Enumerable.Repeat("\U0001F600", 1_000));

        Assert.Equal(atLimit, new MessageContent(atLimit).Value);
        Assert.Throws<ArgumentException>(() => new MessageContent(atLimit + "a"));
    }

    [Fact]
    public void Equality_UsesExactContent()
    {
        Assert.Equal(new MessageContent("hello"), new MessageContent("hello"));
        Assert.NotEqual(new MessageContent("hello"), new MessageContent("Hello"));
        Assert.NotEqual(new MessageContent("hello"), new MessageContent(" hello "));
    }

    [Fact]
    public void Diagnostics_DoNotIncludeContent()
    {
        const string value = "private message content";

        Assert.DoesNotContain(value, new MessageContent(value).ToString());
        var error = Assert.Throws<ArgumentException>(() => new MessageContent(value + new string('a', 2_000)));
        Assert.DoesNotContain(value, error.Message);
    }
}

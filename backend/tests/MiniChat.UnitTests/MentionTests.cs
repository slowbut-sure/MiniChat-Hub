using MiniChat.Application.Notifications;
using Xunit;

namespace MiniChat.UnitTests;

public sealed class MentionTests
{
    [Theory]
    [InlineData("@alice", "alice")]
    [InlineData("Hello (@ALIce)!", "ALIce")]
    [InlineData("[@user_123]", "user_123")]
    [InlineData("@abcdefghijklmnopqrstuvwxyz123456", "abcdefghijklmnopqrstuvwxyz123456")]
    public void MatchesCompleteAllowedUsername(string content, string expected) => Assert.Equal(expected, Assert.Single(Mentions.Parse(content)));

    [Theory]
    [InlineData("mail@alice")]
    [InlineData("@@alice")]
    [InlineData("@ab")]
    [InlineData("@aliceé")]
    [InlineData("@alice-other")]
    [InlineData("@abcdefghijklmnopqrstuvwxyz1234567")]
    public void RejectsInvalidTokenOrBoundary(string content) => Assert.Empty(Mentions.Parse(content));

    [Fact]
    public void DeduplicatesCaseInsensitiveAndKeepsLongerUsernameWhole() =>
        Assert.Equal(new[] { "Alice", "alice_more" }, Mentions.Parse("@Alice,@alice @ALICE @alice_more"));
}

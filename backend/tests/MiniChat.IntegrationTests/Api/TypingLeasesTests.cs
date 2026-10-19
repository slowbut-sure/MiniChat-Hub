using MiniChat.Api.Realtime;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class TypingLeasesTests
{
    [Fact]
    public void ExpiredTabCannotKeepAnotherTabTyping_AndDisconnectPreservesActiveTab()
    {
        var state = new TypingLeases();
        var now = DateTimeOffset.UtcNow;
        var room = Guid.NewGuid();
        var user = Guid.NewGuid();
        state.Change("tab1", room, user, "Alice", true, now);
        state.Change("tab2", room, user, "Alice", true, now.AddSeconds(1));
        var remaining = Assert.Single(state.Remove("tab1", null, now.AddSeconds(2)));
        Assert.True(remaining.IsTyping);
        Assert.Equal(4000, remaining.ExpiresInMilliseconds);
        var expired = state.Change("tab3", room, user, "Alice", false, now.AddSeconds(7));
        Assert.False(expired.IsTyping);
        Assert.Equal(0, expired.ExpiresInMilliseconds);
        Assert.True(long.Parse(expired.Revision) > long.Parse(remaining.Revision));
    }

    [Fact]
    public void RateLimitBoundsBurst_Refills_AndDisconnectClearsLimiter()
    {
        var state = new TypingLeases();
        var now = DateTimeOffset.UtcNow;
        for (var i = 0; i < 4; i++) Assert.True(state.Allow("tab", now));
        Assert.False(state.Allow("tab", now));
        Assert.True(state.Allow("tab", now.AddMilliseconds(500)));
        Assert.False(state.Allow("tab", now.AddMilliseconds(500)));
        state.Remove("tab", null, now);
        Assert.True(state.Allow("tab", now));
    }
}

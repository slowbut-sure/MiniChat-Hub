using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Authentication;
using MiniChat.Application.Messages;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class MessageTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static async Task<(HttpClient Client, Guid Id)> User(ApiFactory factory)
    {
        var client = factory.CreateClient();
        var username = "Msg_" + Guid.NewGuid().ToString("N")[..16];
        var password = "Az9_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var registered = await client.PostAsJsonAsync("/api/auth/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var account = (await registered.Content.ReadFromJsonAsync<AccountDto>())!;
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return (client, account.Id);
    }

    private static async Task<Guid> Room(HttpClient client, string visibility = "public")
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { name = "Messages", visibility });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoomDto>())!.Id;
    }

    private static string Path(Guid roomId) => $"/api/rooms/{roomId}/messages";
    private static Task<HttpResponseMessage> Send(HttpClient client, Guid room, Guid key, string content = "plain text") =>
        client.PostAsJsonAsync(Path(room), new { content, clientMessageId = key });
    private static async Task Error(HttpResponseMessage response, int status, string code)
    {
        using (response)
        {
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(code, json.GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    public async Task SendAndRead_PreservesPlainText_ServerFields_AndNeverLogsContent(string visibility)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client, visibility);
        var content = "  <script>alert('text')</script>\n@someone " + Guid.NewGuid();
        using var sent = await Send(client, room, Guid.NewGuid(), content);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var message = (await sent.Content.ReadFromJsonAsync<MessageDto>())!;
        Assert.NotEqual(Guid.Empty, message.Id);
        Assert.Equal(user.Id, message.Sender.Id);
        Assert.Equal(room, message.RoomId);
        Assert.Equal("1", message.Sequence);
        Assert.Equal(DateTimeKind.Utc, message.CreatedAtUtc.Kind);
        Assert.Equal(content, message.Content);
        var page = (await client.GetFromJsonAsync<MessagePage>(Path(room)))!;
        Assert.Equal(message, Assert.Single(page.Items));
        Assert.False(page.HasMore);
        Assert.Null(page.NextBeforeSequence);
        Assert.Null(page.NextAfterSequence);
        Assert.Equal("1", page.HighWatermarkSequence);
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Contains(content));
    }

    [Fact]
    public async Task OpenApi_DescribesAuthenticatedMessageOperations()
    {
        await using var factory = new ApiFactory(database.ConnectionString, "Development");
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/openapi/v1.json");
        var path = document.GetProperty("paths").GetProperty("/api/rooms/{roomId}/messages");
        foreach (var method in new[] { "get", "post" })
            Assert.True(path.GetProperty(method).GetProperty("security")[0].TryGetProperty("Bearer", out _));
        var responses = path.GetProperty("post").GetProperty("responses");
        Assert.True(responses.TryGetProperty("201", out _));
        Assert.True(responses.TryGetProperty("200", out _));
        Assert.True(responses.TryGetProperty("409", out _));
    }

    [Theory]
    [InlineData("public", 403, "membership_required")]
    [InlineData("private", 404, "room_not_found")]
    public async Task NonMember_CannotReadOrSend(string visibility, int status, string code)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var outsider = await User(factory);
        using var ownerClient = owner.Client;
        using var client = outsider.Client;
        var room = await Room(ownerClient, visibility);
        await Error(await Send(client, room, Guid.NewGuid()), status, code);
        await Error(await client.GetAsync(Path(room)), status, code);
        await Error(await Send(client, Guid.NewGuid(), Guid.NewGuid()), 404, "room_not_found");
        await Error(await client.GetAsync(Path(Guid.NewGuid())), 404, "room_not_found");
        using var anonymous = factory.CreateClient();
        await Error(await Send(anonymous, room, Guid.NewGuid()), 401, "unauthorized");
        await Error(await anonymous.GetAsync(Path(room)), 401, "unauthorized");
    }

    [Fact]
    public async Task Leave_RevokesReadSendAndRetry_WithoutDeletingHistory()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var client = member.Client;
        var room = await Room(ownerClient);
        using var join = await client.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        var key = Guid.NewGuid();
        using var sent = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        using var leave = await client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
        await Error(await Send(client, room, key), 403, "membership_required");
        await Error(await Send(client, room, Guid.NewGuid()), 403, "membership_required");
        await Error(await client.GetAsync(Path(room)), 403, "membership_required");
        Assert.Single((await ownerClient.GetFromJsonAsync<MessagePage>(Path(room)))!.Items);
    }

    [Fact]
    public async Task InvalidBodies_AreRejected_WithoutWritingOrAllocatingSequence()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        foreach (var content in new string?[] { null, "", " \n\t", new string('x', 2001), "null\0character" })
            await Error(await client.PostAsJsonAsync(Path(room), new { content, clientMessageId = Guid.NewGuid() }), 400, "validation_failed");
        await Error(await Send(client, room, Guid.Empty), 400, "validation_failed");
        await Error(await client.PostAsJsonAsync(Path(room), new { content = "test" }), 400, "validation_failed");
        foreach (var field in new[] { "senderId", "createdAtUtc", "id", "sequence" })
        {
            var body = new Dictionary<string, object> { ["content"] = "test", ["clientMessageId"] = Guid.NewGuid(), [field] = "spoofed" };
            await Error(await client.PostAsJsonAsync(Path(room), body), 400, "validation_failed");
        }
        await using var db = database.CreateContext();
        Assert.False(await db.Messages.AnyAsync(m => m.RoomId == room));
        Assert.Equal(0, (await db.ChatRooms.SingleAsync(r => r.Id == room)).LastMessageSequence);
        using var valid = await Send(client, room, Guid.NewGuid(), new string('x', 2000));
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
    }

    [Fact]
    public async Task Retry_ReturnsIdenticalStoredResult_ChangedContentOrRoomConflicts()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        var otherRoom = await Room(client);
        var key = Guid.NewGuid();
        using var initial = await Send(client, room, key);
        using var retry = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.Created, initial.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(await initial.Content.ReadAsStringAsync(), await retry.Content.ReadAsStringAsync());
        await Error(await Send(client, room, key, "different"), 409, "idempotency_conflict");
        await Error(await Send(client, otherRoom, key), 409, "idempotency_conflict");
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.SenderId == user.Id));
        Assert.Equal(1, (await db.ChatRooms.SingleAsync(r => r.Id == room)).LastMessageSequence);
        Assert.Equal(0, (await db.ChatRooms.SingleAsync(r => r.Id == otherRoom)).LastMessageSequence);
    }

    [Fact]
    public async Task ConcurrentDuplicates_CreateOneRow_AndDifferentSendersCanReuseKey()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        var other = await User(factory);
        using var client = user.Client;
        using var otherClient = other.Client;
        var room = await Room(client);
        var key = Guid.NewGuid();
        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Send(client, room, key)));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            var bodies = await Task.WhenAll(responses.Select(r => r.Content.ReadAsStringAsync()));
            Assert.Single(bodies.Distinct());
        }
        finally { foreach (var response in responses) response.Dispose(); }
        using var join = await otherClient.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        using var sent = await Send(otherClient, room, key);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        Assert.Equal("2", (await sent.Content.ReadFromJsonAsync<MessageDto>())!.Sequence);
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.SenderId == user.Id && m.ClientMessageId == key));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentKeyReuse_WithDifferentPayload_OneWinsOneConflicts(bool differentRoom)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        var second = differentRoom ? await Room(client) : room;
        var key = Guid.NewGuid();
        var responses = await Task.WhenAll(Send(client, room, key, "first"), Send(client, second, key, differentRoom ? "first" : "second"));
        try
        {
            Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
            await Error(Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Conflict), 409, "idempotency_conflict");
        }
        finally { foreach (var response in responses) response.Dispose(); }
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.Messages.CountAsync(m => m.SenderId == user.Id));
        Assert.Equal(1, await db.ChatRooms.Where(r => r.OwnerId == user.Id).SumAsync(r => r.LastMessageSequence));
    }

    [Fact]
    public async Task ConcurrentMessages_HaveUniqueOrderedSequences_AndBothPaginationDirectionsAreComplete()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        var responses = await Task.WhenAll(Enumerable.Range(1, 25).Select(i => Send(client, room, Guid.NewGuid(), "message " + i)));
        try { Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode)); }
        finally { foreach (var response in responses) response.Dispose(); }
        await using var db = database.CreateContext();
        var expected = Enumerable.Range(1, 25).Select(i => (long)i).ToArray();
        Assert.Equal(expected, await db.Messages.Where(m => m.RoomId == room).OrderBy(m => m.Sequence).Select(m => m.Sequence).ToArrayAsync());
        Assert.Equal(25, (await db.ChatRooms.SingleAsync(r => r.Id == room)).LastMessageSequence);
        foreach (var forward in new[] { false, true })
        {
            var seen = new List<long>();
            string? cursor = forward ? "0" : null;
            do
            {
                var query = "?limit=7" + (cursor is null ? "" : (forward ? "&afterSequence=" : "&beforeSequence=") + cursor);
                var page = (await client.GetFromJsonAsync<MessagePage>(Path(room) + query))!;
                var numbers = page.Items.Select(m => long.Parse(m.Sequence)).ToArray();
                Assert.Equal(numbers.OrderBy(n => n), numbers);
                seen.AddRange(numbers);
                cursor = forward ? page.NextAfterSequence : page.NextBeforeSequence;
                Assert.Equal(page.HasMore, cursor is not null);
                Assert.Equal("25", page.HighWatermarkSequence);
                Assert.True(seen.Count <= 25);
            } while (cursor is not null);
            Assert.Equal(expected, seen.OrderBy(n => n));
        }
    }

    [Fact]
    public async Task CatchUp_UsesStableHighWatermark_ThenFindsNewMessages()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        var empty = (await client.GetFromJsonAsync<MessagePage>(Path(room) + "?afterSequence=0"))!;
        Assert.Empty(empty.Items);
        Assert.Equal("0", empty.HighWatermarkSequence);
        for (var i = 0; i < 3; i++) { using var response = await Send(client, room, Guid.NewGuid()); Assert.Equal(HttpStatusCode.Created, response.StatusCode); }
        var first = (await client.GetFromJsonAsync<MessagePage>(Path(room) + "?afterSequence=0&limit=2"))!;
        Assert.Equal("3", first.HighWatermarkSequence);
        Assert.Equal("2", first.NextAfterSequence);
        using var newMessage = await Send(client, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, newMessage.StatusCode);
        var last = (await client.GetFromJsonAsync<MessagePage>(Path(room) + "?afterSequence=2&throughSequence=3&limit=2"))!;
        Assert.Equal("3", Assert.Single(last.Items).Sequence);
        Assert.False(last.HasMore);
        Assert.Equal("3", last.HighWatermarkSequence);
        var latest = (await client.GetFromJsonAsync<MessagePage>(Path(room) + "?afterSequence=3"))!;
        Assert.Equal("4", Assert.Single(latest.Items).Sequence);
        foreach (var query in new[] { "beforeSequence=0", "afterSequence=-1", "beforeSequence=2&afterSequence=0", "throughSequence=1",
            "afterSequence=2&throughSequence=1", "afterSequence=0&throughSequence=100", "limit=0", "limit=101", "afterSequence=abc", "beforeSequence=9223372036854775808" })
            await Error(await client.GetAsync(Path(room) + "?" + query), 400, "validation_failed");
    }
}

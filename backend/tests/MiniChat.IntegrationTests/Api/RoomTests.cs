using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class RoomTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task CreateTransaction_RollsBackRoomIfMembershipCannotBeInserted()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        using var client = owner.Client;
        var roomId = Guid.NewGuid();
        using (var scope = factory.Services.CreateScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<IRoomStore>();
            var now = DateTime.UtcNow;
            await Assert.ThrowsAsync<DbUpdateException>(() => store.CreateAsync(
                new MiniChat.Domain.Rooms.ChatRoom(roomId, "Rollback", null, MiniChat.Domain.Rooms.RoomVisibility.Public, owner.Id, now),
                new MiniChat.Domain.Rooms.RoomMember(roomId, Guid.NewGuid(), now), CancellationToken.None));
        }
        await using var db = database.CreateContext();
        Assert.False(await db.ChatRooms.AnyAsync(room => room.Id == roomId));
        Assert.False(await db.RoomMembers.AnyAsync(member => member.RoomId == roomId));
    }

    [Fact]
    public async Task PublicPagination_WithEqualTimestamps_HasNoDuplicatesOrMissingRooms()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        using var client = owner.Client;
        var created = new[] { await Create(client, "public"), await Create(client, "public"), await Create(client, "public") };
        var ids = created.Select(room => room.Id).ToArray();
        await using var db = database.CreateContext();
        var time = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        await db.ChatRooms.Where(room => ids.Contains(room.Id)).ExecuteUpdateAsync(setters => setters.SetProperty(room => room.CreatedAtUtc, time));
        var expected = await db.ChatRooms.Where(room => room.Visibility == MiniChat.Domain.Rooms.RoomVisibility.Public)
            .OrderByDescending(room => room.CreatedAtUtc).ThenByDescending(room => room.Id).Select(room => room.Id).ToArrayAsync();
        var actual = new List<Guid>();
        string? cursor = null;
        do
        {
            var page = (await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/public?limit=2" + (cursor is null ? "" : "&cursor=" + cursor)))!;
            actual.AddRange(page.Items.Select(room => room.Id));
            cursor = page.NextCursor;
            Assert.Equal(cursor is not null, page.HasMore);
            Assert.True(actual.Count <= expected.Length);
        } while (cursor is not null);
        Assert.Equal(expected, actual);
    }

    private static async Task<(HttpClient Client, Guid Id, string Username)> User(ApiFactory factory)
    {
        var client = factory.CreateClient();
        var username = "Room_" + Guid.NewGuid().ToString("N")[..16];
        var password = "Az9_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var register = await client.PostAsJsonAsync("/api/auth/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        var account = await register.Content.ReadFromJsonAsync<MiniChat.Application.Authentication.AccountDto>();
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        var token = await login.Content.ReadFromJsonAsync<MiniChat.Application.Authentication.TokenDto>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return (client, account!.Id, username);
    }

    private static async Task<RoomDto> Create(HttpClient client, string visibility)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { name = " Test room ", description = "Description", visibility });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var room = (await response.Content.ReadFromJsonAsync<RoomDto>())!;
        Assert.Equal($"/api/rooms/{room.Id}", response.Headers.Location!.AbsolutePath);
        Assert.Equal("Test room", room.Name);
        return room;
    }

    private static async Task Error(HttpResponseMessage response, int status, string code)
    {
        using (response)
        {
            Assert.Equal(status, (int)response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var json = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
            Assert.Equal(code, json.GetProperty("code").GetString());
        }
    }

    [Theory]
    [InlineData("POST", "")]
    [InlineData("GET", "/public")]
    [InlineData("GET", "/mine")]
    [InlineData("GET", "/00000000-0000-0000-0000-000000000001")]
    [InlineData("POST", "/00000000-0000-0000-0000-000000000001/join")]
    [InlineData("POST", "/00000000-0000-0000-0000-000000000001/members")]
    [InlineData("DELETE", "/00000000-0000-0000-0000-000000000001/membership")]
    [InlineData("GET", "/00000000-0000-0000-0000-000000000001/members")]
    public async Task AllRoutes_RequireAuthentication(string method, string suffix)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(new HttpMethod(method), "/api/rooms" + suffix);
        await Error(await client.SendAsync(request), 401, "unauthorized");
    }

    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    public async Task Create_MakesOwnerMember_AndOwnerCannotLeave(string visibility)
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        using var client = owner.Client;
        var room = await Create(client, visibility);
        Assert.Equal(owner.Id, room.OwnerId);
        Assert.True(room.IsMember);
        await using var db = database.CreateContext();
        Assert.True(await db.RoomMembers.AnyAsync(m => m.RoomId == room.Id && m.UserId == owner.Id));
        await Error(await client.DeleteAsync($"/api/rooms/{room.Id}/membership"), 409, "owner_cannot_leave");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/rooms/{room.Id}")).StatusCode);
        var mine = await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/mine");
        Assert.Contains(mine!.Items, r => r.Id == room.Id);
    }

    [Fact]
    public async Task Public_ConcurrentAndRepeatedJoin_CreateOneMembership_LeaveRevokesAccess()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var user = await User(factory);
        using var ownerClient = owner.Client;
        using var client = user.Client;
        var room = await Create(ownerClient, "public");
        await Error(await client.GetAsync($"/api/rooms/{room.Id}"), 403, "membership_required");
        await Error(await client.GetAsync($"/api/rooms/{room.Id}/members"), 403, "membership_required");
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => client.PostAsync($"/api/rooms/{room.Id}/join", null)));
        foreach (var response in results) { Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); response.Dispose(); }
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/api/rooms/{room.Id}/join", null)).StatusCode);
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.RoomMembers.CountAsync(m => m.RoomId == room.Id && m.UserId == user.Id));
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/rooms/{room.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/rooms/{room.Id}/membership")).StatusCode);
        Assert.False(await db.RoomMembers.AnyAsync(m => m.RoomId == room.Id && m.UserId == user.Id));
        await Error(await client.GetAsync($"/api/rooms/{room.Id}"), 403, "membership_required");
        await Error(await client.GetAsync($"/api/rooms/{room.Id}/members"), 403, "membership_required");
        var mine = await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/mine");
        Assert.DoesNotContain(mine!.Items, r => r.Id == room.Id);
        // The database membership guard is also the prerequisite for future message use cases.
        using var scope = factory.Services.CreateScope();
        var failure = await Assert.ThrowsAsync<RoomFailure>(() => scope.ServiceProvider.GetRequiredService<RoomService>()
            .RequireMemberAsync(room.Id, user.Id, CancellationToken.None));
        Assert.Equal("membership_required", failure.Code);
    }

    [Fact]
    public async Task Private_HiddenFromOutsiders_OnlyOwnerAddsNormalizedUsername_LeaveHidesAgain()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var user = await User(factory);
        using var ownerClient = owner.Client;
        using var client = user.Client;
        var room = await Create(ownerClient, "private");
        foreach (var id in new[] { room.Id, Guid.NewGuid() })
        {
            await Error(await client.GetAsync($"/api/rooms/{id}"), 404, "room_not_found");
            await Error(await client.GetAsync($"/api/rooms/{id}/members"), 404, "room_not_found");
            await Error(await client.PostAsync($"/api/rooms/{id}/join", null), 404, "room_not_found");
            await Error(await client.PostAsJsonAsync($"/api/rooms/{id}/members", new { username = owner.Username }), 404, "room_not_found");
        }
        for (var attempt = 0; attempt < 2; attempt++)
            Assert.Equal(HttpStatusCode.NoContent, (await ownerClient.PostAsJsonAsync($"/api/rooms/{room.Id}/members",
                new { username = user.Username.ToLowerInvariant() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/rooms/{room.Id}")).StatusCode);
        await Error(await client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { username = "UnknownUser" }), 403, "owner_required");
        await Error(await ownerClient.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { username = "UnknownUser" }), 404, "user_not_found");
        await Error(await client.PostAsync($"/api/rooms/{room.Id}/join", null), 403, "private_join_forbidden");
        var members = await client.GetFromJsonAsync<CursorPage<MemberDto>>($"/api/rooms/{room.Id}/members");
        Assert.Equal(2, members!.Items.Count);
        var publicRooms = await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/public?limit=100");
        Assert.DoesNotContain(publicRooms!.Items, r => r.Id == room.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/rooms/{room.Id}/membership")).StatusCode);
        await Error(await client.GetAsync($"/api/rooms/{room.Id}"), 404, "room_not_found");
        await Error(await client.GetAsync($"/api/rooms/{room.Id}/members"), 404, "room_not_found");
        foreach (var id in new[] { room.Id, Guid.NewGuid() })
            Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/rooms/{id}/membership")).StatusCode);
    }

    [Fact]
    public async Task PublicOwner_CannotAddMembers_AndInputCannotOverrideOwner()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        using var client = owner.Client;
        var room = await Create(client, "public");
        await Error(await client.PostAsJsonAsync($"/api/rooms/{room.Id}/members", new { username = owner.Username }), 409, "private_room_required");
        await Error(await client.PostAsJsonAsync("/api/rooms", new { name = "Room", visibility = "public", ownerId = Guid.NewGuid() }), 400, "validation_failed");
        await Error(await client.PostAsJsonAsync("/api/rooms", new { name = "   ", visibility = "public" }), 400, "validation_failed");
        await Error(await client.PostAsJsonAsync("/api/rooms", new { name = "Room", visibility = "other" }), 400, "validation_failed");
    }

    [Fact]
    public async Task Pagination_TraversesRoomsAndMembers_RejectsInvalidOrWrongScopeCursor()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var user = await User(factory);
        using var client = owner.Client;
        using var userClient = user.Client;
        var first = await Create(client, "public");
        var second = await Create(client, "private");
        var page = (await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/mine?limit=1"))!;
        Assert.True(page.HasMore);
        Assert.Equal(second.Id, Assert.Single(page.Items).Id);
        var next = (await client.GetFromJsonAsync<CursorPage<RoomDto>>("/api/rooms/mine?limit=1&cursor=" + page.NextCursor))!;
        Assert.Equal(first.Id, Assert.Single(next.Items).Id);
        Assert.False(next.HasMore);
        Assert.Null(next.NextCursor);
        await Error(await client.GetAsync("/api/rooms/public?cursor=" + page.NextCursor), 400, "invalid_cursor");
        await Error(await userClient.GetAsync("/api/rooms/mine?cursor=" + page.NextCursor), 400, "invalid_cursor");
        await Error(await client.GetAsync("/api/rooms/mine?cursor=garbage"), 400, "invalid_cursor");
        await Error(await client.GetAsync("/api/rooms/public?limit=101"), 400, "validation_failed");
        await client.PostAsJsonAsync($"/api/rooms/{second.Id}/members", new { username = user.Username });
        var members = (await client.GetFromJsonAsync<CursorPage<MemberDto>>($"/api/rooms/{second.Id}/members?limit=1"))!;
        Assert.True(members.HasMore);
        var more = (await client.GetFromJsonAsync<CursorPage<MemberDto>>($"/api/rooms/{second.Id}/members?limit=1&cursor={members.NextCursor}"))!;
        Assert.False(more.HasMore);
        Assert.NotEqual(Assert.Single(members.Items).UserId, Assert.Single(more.Items).UserId);
        await Error(await client.GetAsync($"/api/rooms/{first.Id}/members?cursor={members.NextCursor}"), 400, "invalid_cursor");
    }
}

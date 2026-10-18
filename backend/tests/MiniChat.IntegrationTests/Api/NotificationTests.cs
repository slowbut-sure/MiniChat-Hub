using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using MiniChat.Infrastructure.Persistence;
using MiniChat.Domain.Notifications;
using MiniChat.Application.Authentication;
using MiniChat.Application.Messages;
using MiniChat.Application.Notifications;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class NotificationTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private sealed record User(HttpClient Client, Guid Id, string Username, string Token);
    private static async Task<User> Register(ApiFactory factory)
    {
        var client = factory.CreateClient();
        var username = "Notify_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Az9_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var registration = await client.PostAsJsonAsync("/api/auth/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return new(client, token.User.Id, username, token.AccessToken);
    }
    private static async Task<Guid> Room(User owner, User member)
    {
        using var created = await owner.Client.PostAsJsonAsync("/api/rooms", new { name = "Mentions", visibility = "private" });
        var room = (await created.Content.ReadFromJsonAsync<RoomDto>())!.Id;
        using var added = await owner.Client.PostAsJsonAsync($"/api/rooms/{room}/members", new { username = member.Username });
        Assert.Equal(HttpStatusCode.NoContent, added.StatusCode);
        return room;
    }
    private static Task<HttpResponseMessage> Send(User sender, Guid room, string content, Guid? key = null) =>
        sender.Client.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content, clientMessageId = key ?? Guid.NewGuid() });
    private static async Task<CursorPage<NotificationDto>> List(User user, string query = "") =>
        (await user.Client.GetFromJsonAsync<CursorPage<NotificationDto>>("/api/notifications" + query))!;

    private sealed class RejectNotificationSave : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<Notification>().Any(entry => entry.State == EntityState.Added))
                throw new InvalidOperationException("Simulated notification persistence failure");
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task NotificationInsertFailure_RollsBackMessageAndSequence()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await Register(factory); var member = await Register(factory);
        using var ownerClient = owner.Client; using var memberClient = member.Client;
        var room = await Room(owner, member);
        await using var failing = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<MiniChatDbContext>(options => options.AddInterceptors(new RejectNotificationSave()))));
        using var client = failing.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", owner.Token);
        var key = Guid.NewGuid();
        using var response = await client.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content = $"@{member.Username}", clientMessageId = key });
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        await using var db = database.CreateContext();
        Assert.False(await db.Messages.AnyAsync(message => message.ClientMessageId == key));
        Assert.False(await db.Notifications.AnyAsync(item => item.RoomId == room));
        Assert.Equal(0, await db.ChatRooms.Where(item => item.Id == room).Select(item => item.LastMessageSequence).SingleAsync());
    }

    [Fact]
    public async Task Mentions_RespectBoundariesMembershipCaseSelfAndConcurrentIdempotency()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await Register(factory); var member = await Register(factory); var outsider = await Register(factory);
        using var ownerClient = owner.Client; using var memberClient = member.Client; using var outsiderClient = outsider.Client;
        var room = await Room(owner, member);
        var invalid = $"mail@{member.Username} @{member.Username}_suffix @{member.Username}x @@{member.Username} @{member.Username}é";
        using var ignored = await Send(owner, room, invalid);
        Assert.Equal(HttpStatusCode.Created, ignored.StatusCode);
        Assert.Empty((await List(member)).Items);
        var content = $"(@{member.Username.ToLowerInvariant()}), @{member.Username.ToUpperInvariant()}! @{owner.Username} @{outsider.Username}";
        var key = Guid.NewGuid();
        var requests = await Task.WhenAll(Send(owner, room, content, key), Send(owner, room, content, key));
        foreach (var response in requests) { Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.Created); response.Dispose(); }
        var item = Assert.Single((await List(member)).Items);
        Assert.Equal(content, item.Preview);
        Assert.Empty((await List(owner)).Items); Assert.Empty((await List(outsider)).Items);
        await using var db = database.CreateContext();
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.MessageId == item.MessageId));
        using var retry = await Send(owner, room, content, key);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        using var conflict = await Send(owner, room, content + "changed", key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var forged = await owner.Client.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content = "no mention", clientMessageId = Guid.NewGuid(), recipients = new[] { member.Id } });
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Single((await List(member)).Items);
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Contains(content));
    }

    [Fact]
    public async Task OwnershipCursorReadAllAndPreviewAfterLeave()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await Register(factory); var member = await Register(factory);
        using var ownerClient = owner.Client; using var memberClient = member.Client;
        var room = await Room(owner, member);
        for (var i = 0; i < 3; i++) { using var sent = await Send(owner, room, $"@{member.Username} message {i}"); Assert.Equal(HttpStatusCode.Created, sent.StatusCode); }
        var first = await List(member, "?limit=2");
        Assert.Equal(2, first.Items.Count); Assert.True(first.HasMore);
        var second = await List(member, "?limit=2&cursor=" + Uri.EscapeDataString(first.NextCursor!));
        Assert.Single(second.Items); Assert.False(second.HasMore);
        Assert.Equal(3, first.Items.Concat(second.Items).Select(item => item.Id).Distinct().Count());
        using var stolenCursor = await owner.Client.GetAsync("/api/notifications?cursor=" + Uri.EscapeDataString(first.NextCursor!));
        Assert.Equal(HttpStatusCode.BadRequest, stolenCursor.StatusCode);
        var id = first.Items[0].Id;
        using var forbidden = await owner.Client.PutAsync($"/api/notifications/{id}/read", null);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);
        using var missing = await member.Client.PutAsync($"/api/notifications/{Guid.NewGuid()}/read", null);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Equal(3, (await member.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count"))!.Count);
        using var read = await member.Client.PutAsync($"/api/notifications/{id}/read", null);
        Assert.Equal(HttpStatusCode.NoContent, read.StatusCode);
        var readAt = (await List(member)).Items.Single(item => item.Id == id).ReadAtUtc;
        using var readAgain = await member.Client.PutAsync($"/api/notifications/{id}/read", null);
        Assert.Equal(readAt, (await List(member)).Items.Single(item => item.Id == id).ReadAtUtc);
        using var readAll = await member.Client.PutAsync("/api/notifications/read-all", null);
        Assert.Equal(HttpStatusCode.NoContent, readAll.StatusCode);
        Assert.Equal(0, (await member.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count"))!.Count);
        using var left = await member.Client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.NoContent, left.StatusCode);
        Assert.All((await List(member)).Items, item => Assert.Null(item.Preview));
        using var roomAfterLeave = await member.Client.GetAsync($"/api/rooms/{room}");
        Assert.Equal(HttpStatusCode.NotFound, roomAfterLeave.StatusCode);
        using var later = await Send(owner, room, $"@{member.Username} after leave");
        Assert.Equal(3, (await List(member)).Items.Count);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/notifications")).StatusCode);
    }

    private static HubConnection Connect(ApiFactory factory, User user) => new HubConnectionBuilder()
        .WithUrl("http://localhost/hubs/chat", options =>
        {
            options.Transports = HttpTransportType.WebSockets; options.SkipNegotiation = true;
            options.WebSocketFactory = async (context, ct) =>
            {
                var socket = factory.Server.CreateWebSocketClient();
                socket.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + user.Token;
                return await socket.ConnectAsync(context.Uri, ct);
            };
        }).Build();

    [Fact]
    public async Task UserEvents_ReachEveryTabWithoutRoomSubscription_AndPersistOffline()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await Register(factory); var member = await Register(factory);
        using var ownerClient = owner.Client; using var memberClient = member.Client;
        var room = await Room(owner, member);
        await using var first = Connect(factory, member); await using var second = Connect(factory, member);
        await using var unrelated = Connect(factory, owner);
        var created1 = Channel.CreateUnbounded<NotificationDto>(); var created2 = Channel.CreateUnbounded<NotificationDto>();
        var read1 = Channel.CreateUnbounded<NotificationReadDto>(); var read2 = Channel.CreateUnbounded<NotificationReadDto>();
        var other = Channel.CreateUnbounded<NotificationDto>();
        first.On<NotificationDto>("NotificationCreated", value => created1.Writer.TryWrite(value));
        second.On<NotificationDto>("NotificationCreated", value => created2.Writer.TryWrite(value));
        unrelated.On<NotificationDto>("NotificationCreated", value => other.Writer.TryWrite(value));
        first.On<NotificationReadDto>("NotificationRead", value => read1.Writer.TryWrite(value));
        second.On<NotificationReadDto>("NotificationRead", value => read2.Writer.TryWrite(value));
        await Task.WhenAll(first.StartAsync(), second.StartAsync(), unrelated.StartAsync());
        var key = Guid.NewGuid(); var content = $"@{member.Username} hello";
        using var sent = await Send(owner, room, content, key);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var item = await created1.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(item, await created2.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Null(item.Preview);
        Assert.Equal(item.Id, Assert.Single((await List(member)).Items).Id);
        using var read = await member.Client.PutAsync($"/api/notifications/{item.Id}/read", null);
        var change = await read1.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(item.Id, change.NotificationId);
        Assert.Equal(change, await read2.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)));
        using var retry = await Send(owner, room, content, key);
        using var all = await member.Client.PutAsync("/api/notifications/read-all", null);
        Assert.Null((await read1.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).NotificationId);
        await read2.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.False(created1.Reader.TryRead(out _)); Assert.False(created2.Reader.TryRead(out _)); Assert.False(other.Reader.TryRead(out _));
        await Task.WhenAll(first.StopAsync(), second.StopAsync());
        using var offline = await Send(owner, room, content);
        Assert.Equal(2, (await List(member)).Items.Count);
        Assert.Equal(1, (await member.Client.GetFromJsonAsync<UnreadCountDto>("/api/notifications/unread-count"))!.Count);
    }
}

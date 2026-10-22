using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using MiniChat.Api.Realtime;
using MiniChat.Application.Authentication;
using MiniChat.Application.Messages;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class SignalRTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static async Task<(HttpClient Client, Guid Id, string Token)> User(WebApplicationFactory<Program> factory)
    {
        var client = factory.CreateClient();
        var username = "Hub_" + Guid.NewGuid().ToString("N")[..16];
        var password = "Az9_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        using var registration = await client.PostAsJsonAsync("/api/auth/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, registration.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return (client, token.User.Id, token.AccessToken);
    }

    private static async Task<Guid> Room(HttpClient client, string visibility = "public")
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { name = "Realtime", visibility });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoomDto>())!.Id;
    }

    private static HubConnection Connection(WebApplicationFactory<Program> factory, string? token, bool queryToken = true)
    {
        return new HubConnectionBuilder().WithUrl("http://localhost/hubs/chat" +
            (queryToken && token is not null ? "?access_token=" + Uri.EscapeDataString(token) : ""), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.SkipNegotiation = true;
            options.WebSocketFactory = async (context, ct) =>
            {
                var socket = factory.Server.CreateWebSocketClient();
                if (!queryToken && token is not null) socket.ConfigureRequest = request => request.Headers.Authorization = "Bearer " + token;
                return await socket.ConnectAsync(context.Uri, ct);
            };
        }).Build();
    }

    private static Channel<MessageDto> Events(HubConnection connection)
    {
        var events = Channel.CreateUnbounded<MessageDto>();
        connection.On<MessageDto>("MessageCreated", message => events.Writer.TryWrite(message));
        return events;
    }
    private static async Task<MessageDto> Receive(Channel<MessageDto> events) =>
        await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    private static async Task NoEvent(Channel<MessageDto> events)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await events.Reader.ReadAsync(timeout.Token));
    }
    private static async Task Subscribe(HubConnection connection, Guid room)
    {
        var result = await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", room);
        Assert.True(result.Success);
        Assert.Equal(room, result.Data!.RoomId);
    }
    private static Task<HttpResponseMessage> Send(HttpClient client, Guid room, Guid key) =>
        client.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content = "private event " + key, clientMessageId = key });

    [Fact]
    public async Task Presence_SnapshotAndTransitions_AggregateTabsAndRestrictRecipients()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory); var member = await User(factory); var outsider = await User(factory);
        using var ownerClient = owner.Client; using var memberClient = member.Client; using var outsiderClient = outsider.Client;
        var room = await Room(ownerClient);
        using var joined = await memberClient.PostAsync($"/api/rooms/{room}/join", null);
        joined.EnsureSuccessStatusCode();
        await using var observer = Connection(factory, owner.Token);
        await using var first = Connection(factory, member.Token);
        await using var second = Connection(factory, member.Token);
        await using var denied = Connection(factory, outsider.Token);
        var changes = Channel.CreateUnbounded<RoomPresenceChangedDto>();
        var snapshots = Channel.CreateUnbounded<RoomPresenceSnapshotDto>();
        var firstChanges = Channel.CreateUnbounded<RoomPresenceChangedDto>();
        first.On<RoomPresenceChangedDto>("RoomPresenceChanged", value => firstChanges.Writer.TryWrite(value));
        var forbidden = Channel.CreateUnbounded<RoomPresenceSnapshotDto>();
        var forbiddenChanges = Channel.CreateUnbounded<RoomPresenceChangedDto>();
        observer.On<RoomPresenceChangedDto>("RoomPresenceChanged", value => changes.Writer.TryWrite(value));
        first.On<RoomPresenceSnapshotDto>("RoomPresenceSnapshot", value => snapshots.Writer.TryWrite(value));
        second.On<RoomPresenceSnapshotDto>("RoomPresenceSnapshot", value => snapshots.Writer.TryWrite(value));
        denied.On<RoomPresenceSnapshotDto>("RoomPresenceSnapshot", value => forbidden.Writer.TryWrite(value));
        denied.On<RoomPresenceChangedDto>("RoomPresenceChanged", value => forbiddenChanges.Writer.TryWrite(value));
        await observer.StartAsync(); await first.StartAsync(); await second.StartAsync(); await denied.StartAsync();
        await Subscribe(observer, room);
        Assert.Equal(owner.Id, (await Read(changes)).User.UserId);
        Assert.False((await denied.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        await Subscribe(first, room);
        var online = await Read(changes);
        Assert.True(online.IsOnline); Assert.Equal(member.Id, online.User.UserId);
        Assert.Equal(2, (await Read(snapshots)).Users.Length);
        await Subscribe(second, room);
        var snapshot = await Read(snapshots);
        Assert.Equal(2, snapshot.Users.Length);
        Assert.Single(snapshot.Users, user => user.UserId == member.Id);
        await NoPresence(changes);
        await first.StopAsync();
        await NoPresence(changes); // The other tab is still subscribed.
        Assert.True((await second.InvokeAsync<SubscriptionResult>("UnsubscribeRoom", room)).Success);
        Assert.False((await Read(changes)).IsOnline);
        using var stillMember = await memberClient.GetAsync($"/api/rooms/{room}");
        stillMember.EnsureSuccessStatusCode();
        await Subscribe(second, room);
        Assert.True((await Read(changes)).IsOnline);
        Assert.Equal(2, (await Read(snapshots)).Users.Length);
        await Subscribe(second, room); // Idempotent subscribe resends snapshot, no duplicate transition.
        Assert.Equal(2, (await Read(snapshots)).Users.Length);
        await NoPresence(changes);
        await second.StopAsync();
        Assert.False((await Read(changes)).IsOnline);
        await first.StartAsync();
        await Subscribe(first, room);
        Assert.True((await Read(changes)).IsOnline);
        Assert.Equal(2, (await Read(snapshots)).Users.Length);
        while (firstChanges.Reader.TryRead(out _)) { }
        using var left = await memberClient.DeleteAsync($"/api/rooms/{room}/membership");
        left.EnsureSuccessStatusCode();
        Assert.False((await Read(changes)).IsOnline);
        await NoPresence(firstChanges); // Revoked tabs are excluded before offline is published.
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        Assert.False(forbidden.Reader.TryRead(out _));
        Assert.False(forbiddenChanges.Reader.TryRead(out _));

        static async Task<T> Read<T>(Channel<T> channel) => await channel.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        static async Task NoPresence(Channel<RoomPresenceChangedDto> channel)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await channel.Reader.ReadAsync(timeout.Token));
        }
    }

    [Fact]
    public async Task Typing_RequiresSubscriptionAndMembership_AndAggregatesTabs()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var memberClient = member.Client;
        var room = await Room(ownerClient);
        await using var observer = Connection(factory, owner.Token);
        await using var first = Connection(factory, member.Token);
        await using var second = Connection(factory, member.Token);
        var events = Channel.CreateUnbounded<UserTypingChangedDto>();
        observer.On<UserTypingChangedDto>("UserTypingChanged", value => events.Writer.TryWrite(value));
        await observer.StartAsync(); await first.StartAsync(); await second.StartAsync();
        await Subscribe(observer, room);
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SetTyping", room, true)).Success);
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        using var joined = await memberClient.PostAsync($"/api/rooms/{room}/join", null);
        joined.EnsureSuccessStatusCode();
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SetTyping", room, true)).Success);
        await Subscribe(first, room); await Subscribe(second, room);
        Assert.True((await first.InvokeAsync<SubscriptionResult>("SetTyping", room, true)).Success);
        var value = await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(member.Id, value.UserId); Assert.True(value.IsTyping);
        Assert.True((await second.InvokeAsync<SubscriptionResult>("SetTyping", room, true)).Success);
        await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        await first.StopAsync();
        Assert.True((await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).IsTyping);
        using var left = await memberClient.DeleteAsync($"/api/rooms/{room}/membership");
        left.EnsureSuccessStatusCode();
        Assert.False((await events.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).IsTyping);
        Assert.False((await second.InvokeAsync<SubscriptionResult>("SetTyping", room, true)).Success);
    }

    [Fact]
    public async Task Authentication_QueryTokenIsRestrictedToExactHubPath_AndNotLogged()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        await using var anonymous = Connection(factory, null);
        await Assert.ThrowsAnyAsync<Exception>(() => anonymous.StartAsync());
        await using var invalid = Connection(factory, "invalid-token-value");
        await Assert.ThrowsAnyAsync<Exception>(() => invalid.StartAsync());
        await using var browser = Connection(factory, user.Token);
        await browser.StartAsync();
        await using var header = Connection(factory, user.Token, false);
        await header.StartAsync();
        using var anonymousHttp = factory.CreateClient();
        foreach (var path in new[] { "/api/auth/me", "/api/rooms/mine" })
        {
            using var response = await anonymousHttp.GetAsync(path + "?access_token=" + user.Token);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
        using var negotiate = await anonymousHttp.PostAsync("/hubs/chat/negotiate?negotiateVersion=1&access_token=" + user.Token, null);
        Assert.Equal(HttpStatusCode.Unauthorized, negotiate.StatusCode);
        using var authorizedNegotiate = await client.PostAsync("/hubs/chat/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.OK, authorizedNegotiate.StatusCode);
        Assert.DoesNotContain(factory.Logs.Entries, line => line.Contains(user.Token) || line.Contains("invalid-token-value"));
    }

    [Fact]
    public async Task SubscriptionChecksDatabase_NoSendMethod_AndOnlySubscribedConnectionsReceiveCommittedDto()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var outsider = await User(factory);
        using var client = owner.Client;
        using var otherClient = outsider.Client;
        var room = await Room(client);
        var secret = await Room(client, "private");
        await using var first = Connection(factory, owner.Token);
        await using var second = Connection(factory, owner.Token);
        await using var other = Connection(factory, outsider.Token);
        var firstEvents = Events(first);
        var secondEvents = Events(second);
        var otherEvents = Events(other);
        await Task.WhenAll(first.StartAsync(), second.StartAsync(), other.StartAsync());
        foreach (var pair in new[] { (room, "membership_required"), (secret, "room_not_found"), (Guid.NewGuid(), "room_not_found"), (Guid.Empty, "validation_failed") })
        {
            var denied = await other.InvokeAsync<SubscriptionResult>("SubscribeRoom", pair.Item1);
            Assert.False(denied.Success);
            Assert.Equal(pair.Item2, denied.Error!.Code);
        }
        await Assert.ThrowsAsync<HubException>(() => first.InvokeAsync("SendMessage", room, "not supported"));
        await Assert.ThrowsAsync<HubException>(() => first.InvokeAsync("SubscribeRoom", "room:" + room));
        await Subscribe(first, room);
        await Subscribe(first, room);
        var key = Guid.NewGuid();
        using var sent = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var dto = (await sent.Content.ReadFromJsonAsync<MessageDto>())!;
        Assert.Equal(dto, await Receive(firstEvents));
        await using var db = database.CreateContext();
        Assert.True(await db.Messages.AnyAsync(message => message.Id == dto.Id));
        using var retry = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        await NoEvent(firstEvents);
        await NoEvent(secondEvents);
        await NoEvent(otherEvents);
        using var differentRoom = await Send(client, secret, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, differentRoom.StatusCode);
        await NoEvent(firstEvents);
        Assert.DoesNotContain(factory.Logs.Entries, line => line.Contains(dto.Content));
        // UserIdentifier is the stable subject, not username or connection ID.
        await factory.Services.GetRequiredService<IHubContext<ChatHub>>().Clients.User(owner.Id.ToString("D"))
            .SendAsync("MessageCreated", dto);
        Assert.Equal(dto, await Receive(firstEvents));
        Assert.Equal(dto, await Receive(secondEvents));
        await NoEvent(otherEvents);
    }

    [Fact]
    public async Task UnsubscribeOnlyAffectsCaller_LeaveRevokesAllTabs_AndReconnectMustResubscribe()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var member = await User(factory);
        using var client = owner.Client;
        using var memberClient = member.Client;
        var room = await Room(client);
        using var join = await memberClient.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        await using var first = Connection(factory, member.Token);
        await using var second = Connection(factory, member.Token);
        var firstEvents = Events(first);
        var secondEvents = Events(second);
        await Task.WhenAll(first.StartAsync(), second.StartAsync());
        await Subscribe(first, room);
        await Subscribe(second, room);
        Assert.True((await first.InvokeAsync<SubscriptionResult>("UnsubscribeRoom", room)).Success);
        using var sent = await Send(client, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        await Receive(secondEvents);
        await NoEvent(firstEvents);
        await using var db = database.CreateContext();
        Assert.True(await db.RoomMembers.AnyAsync(m => m.RoomId == room && m.UserId == member.Id));
        await Subscribe(first, room);
        // Race leave against another subscribe; either ordering must end with no subscriptions.
        var subscribe = second.InvokeAsync<SubscriptionResult>("SubscribeRoom", room);
        using var leave = await memberClient.DeleteAsync($"/api/rooms/{room}/membership");
        await subscribe;
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
        using var afterLeave = await Send(client, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, afterLeave.StatusCode);
        await NoEvent(firstEvents);
        await NoEvent(secondEvents);
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        Assert.True((await first.InvokeAsync<SubscriptionResult>("UnsubscribeRoom", room)).Success);
        using var rejoin = await memberClient.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, rejoin.StatusCode);
        await Subscribe(first, room);
        await first.StopAsync();
        await first.StartAsync();
        using var missed = await Send(client, room, Guid.NewGuid());
        await NoEvent(firstEvents);
        await Subscribe(first, room);
        var catchUp = (await memberClient.GetFromJsonAsync<MessagePage>($"/api/rooms/{room}/messages?afterSequence=0"))!;
        Assert.Equal(3, catchUp.Items.Count);
        using var live = await Send(client, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, live.StatusCode);
        Assert.Equal("4", (await Receive(firstEvents)).Sequence);
    }

    [Fact]
    public async Task TokenExpiration_ClosesExistingWebSocket()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var user = await User(factory);
        using var client = user.Client;
        var now = DateTime.UtcNow;
        var token = new JwtSecurityToken("minichat-tests", "minichat-tests-client", [new Claim("sub", user.Id.ToString())],
            now.AddSeconds(-1), now.AddSeconds(5), new SigningCredentials(
                new SymmetricSecurityKey(Convert.FromBase64String(factory.SigningKeyBase64)), SecurityAlgorithms.HmacSha256));
        await using var connection = Connection(factory, new JwtSecurityTokenHandler().WriteToken(token));
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(HubConnectionState.Disconnected, connection.State);
    }

    [Fact]
    public async Task PublishFailure_AfterCommit_PreservesRestResultAndDoesNotRepublishRetry()
    {
        await using var original = new ApiFactory(database.ConnectionString, runOutbox: false);
        var failure = new FailingPublication(database);
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<ChatHub>>(sp => new FailingLifetimeManager(sp.GetRequiredService<ILogger<DefaultHubLifetimeManager<ChatHub>>>(), failure))));
        var user = await User(factory);
        using var client = user.Client;
        var room = await Room(client);
        failure.RoomId = room;
        var key = Guid.NewGuid();
        using var sent = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        var dto = (await sent.Content.ReadFromJsonAsync<MessageDto>())!;
        var worker = new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<ILogger<OutboxWorker>>());
        // Dispatch is independent of the request and REST retry does not enqueue another event.
        using var dispatchTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (failure.Calls == 0) Assert.True(await worker.DispatchOneAsync(dispatchTimeout.Token));
        Assert.True(failure.SawCommittedRow);
        Assert.Equal(1, failure.Calls);
        using var retry = await Send(client, room, key);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(dto, await retry.Content.ReadFromJsonAsync<MessageDto>());
        Assert.Equal(1, failure.Calls);
        await using (var db = database.CreateContext())
        {
            var pending = Assert.Single(await db.OutboxEvents.Where(item => item.TargetId == room).ToListAsync());
            Assert.Null(pending.ProcessedAtUtc);
            Assert.Equal(1, pending.Attempts);
            Assert.Equal("InvalidOperationException", pending.LastErrorType);
        }
        Assert.Contains(original.Logs.Entries, line => line.Contains("Outbox event") && line.Contains("failed"));
        Assert.DoesNotContain(original.Logs.Entries, line => line.Contains(dto.Content) || line.Contains(FailingPublication.Secret));
        Assert.Equal(dto, Assert.Single((await client.GetFromJsonAsync<MessagePage>($"/api/rooms/{room}/messages?afterSequence=0"))!.Items));
    }

    private sealed class FailingPublication(PostgresFixture database)
    {
        public const string Secret = "DO_NOT_LOG_TRANSPORT_EXCEPTION";
        public int Calls { get; private set; }
        public Guid RoomId { get; set; }
        public bool SawCommittedRow { get; private set; }
        public async Task Publish(object?[] args)
        {
            var payload = Assert.IsType<System.Text.Json.JsonElement>(Assert.Single(args));
            var message = System.Text.Json.JsonSerializer.Deserialize<MessageDto>(payload,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            if (message.RoomId != RoomId) return;
            Calls++;
            await using var db = database.CreateContext();
            SawCommittedRow = await db.Messages.AnyAsync(m => m.Id == message.Id);
            throw new InvalidOperationException(Secret + message.Content);
        }
    }

    [Fact]
    public async Task FailedGroupCleanup_AbortsConnectionAfterLeave()
    {
        await using var original = new ApiFactory(database.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<ChatHub>>(sp => new FailingRemovalLifetimeManager(
                sp.GetRequiredService<ILogger<DefaultHubLifetimeManager<ChatHub>>>()))));
        var owner = await User(factory);
        var member = await User(factory);
        using var client = owner.Client;
        using var memberClient = member.Client;
        var room = await Room(client);
        using var join = await memberClient.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        await using var connection = Connection(factory, member.Token);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();
        await Subscribe(connection, room);
        using var leave = await memberClient.DeleteAsync($"/api/rooms/{room}/membership");
        // Abort is a fallback request, not proof that every cleanup operation succeeded.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, leave.StatusCode);
        var error = await leave.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("subscription_cleanup_failed", error.GetProperty("code").GetString());
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await using var db = database.CreateContext();
        Assert.False(await db.RoomMembers.AnyAsync(m => m.RoomId == room && m.UserId == member.Id));
        Assert.Contains(original.Logs.Entries, line => line.Contains("abort requested"));
        Assert.DoesNotContain(original.Logs.Entries, line => line.Contains(FailingPublication.Secret));
    }

    private sealed class FailingRemovalLifetimeManager(ILogger<DefaultHubLifetimeManager<ChatHub>> logger)
        : DefaultHubLifetimeManager<ChatHub>(logger)
    {
        public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException(FailingPublication.Secret));
    }
    private sealed class FailingLifetimeManager(ILogger<DefaultHubLifetimeManager<ChatHub>> logger, FailingPublication failure)
        : DefaultHubLifetimeManager<ChatHub>(logger)
    {
        public override Task SendGroupAsync(string groupName, string methodName, object?[] args, CancellationToken cancellationToken = default) => failure.Publish(args);
    }
    private static Channel<RoomAccessRevokedDto> Revocations(HubConnection connection)
    {
        var events = Channel.CreateUnbounded<RoomAccessRevokedDto>();
        connection.On<RoomAccessRevokedDto>("RoomAccessRevoked", value => events.Writer.TryWrite(value));
        return events;
    }

    [Fact]
    public async Task Disconnect_RemovesOnlyThatTab_LeaveNotifiesAllRemainingTabsIncludingUnsubscribed()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var client = member.Client;
        var room = await Room(ownerClient);
        using var join = await client.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        await using var first = Connection(factory, member.Token);
        await using var second = Connection(factory, member.Token);
        await using var idleTab = Connection(factory, member.Token);
        await using var otherUser = Connection(factory, owner.Token);
        var secondEvents = Events(second);
        var revokedSecond = Revocations(second);
        var revokedIdle = Revocations(idleTab);
        var revokedOther = Revocations(otherUser);
        await Task.WhenAll(first.StartAsync(), second.StartAsync(), idleTab.StartAsync(), otherUser.StartAsync());
        await Subscribe(first, room);
        await Subscribe(second, room);
        await first.StopAsync();
        using var sent = await Send(ownerClient, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, sent.StatusCode);
        await Receive(secondEvents);
        using var leave = await client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
        Assert.Equal(room, (await revokedSecond.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RoomId);
        Assert.Equal(room, (await revokedIdle.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RoomId);
        using (var timeout = new CancellationTokenSource(300))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await revokedOther.Reader.ReadAsync(timeout.Token));
        using var deniedRead = await client.GetAsync($"/api/rooms/{room}/messages");
        using var deniedSend = await Send(client, room, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSend.StatusCode);
        await first.StartAsync();
        Assert.False((await first.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        using var after = await Send(ownerClient, room, Guid.NewGuid());
        await NoEvent(secondEvents);
    }

    [Fact]
    public async Task RevocationEventFailure_Returns503ButMembershipAndGroupsAreRevoked_RetryNotifies()
    {
        await using var original = new ApiFactory(database.ConnectionString);
        var fault = new RevocationFault();
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<ChatHub>>(sp => new RevocationLifetimeManager(
                sp.GetRequiredService<ILogger<DefaultHubLifetimeManager<ChatHub>>>(), fault))));
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var client = member.Client;
        var room = await Room(ownerClient);
        using var join = await client.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        await using var connection = Connection(factory, member.Token);
        var messages = Events(connection);
        var revoked = Revocations(connection);
        await connection.StartAsync();
        await Subscribe(connection, room);
        using var leave = await client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, leave.StatusCode);
        var error = await leave.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("revocation_event_failed", error.GetProperty("code").GetString());
        using var denied = await client.GetAsync($"/api/rooms/{room}/messages");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        using var sent = await Send(ownerClient, room, Guid.NewGuid());
        await NoEvent(messages);
        Assert.False((await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        using var retry = await client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.Equal(room, (await revoked.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RoomId);
        Assert.DoesNotContain(original.Logs.Entries, line => line.Contains(FailingPublication.Secret));
    }

    private sealed class RevocationFault { public bool FailNext { get; set; } = true; }
    private sealed class RevocationLifetimeManager(ILogger<DefaultHubLifetimeManager<ChatHub>> logger, RevocationFault fault)
        : DefaultHubLifetimeManager<ChatHub>(logger)
    {
        public override Task SendConnectionsAsync(IReadOnlyList<string> connectionIds, string methodName, object?[] args, CancellationToken cancellationToken = default)
        {
            if (methodName == "RoomAccessRevoked" && fault.FailNext)
            {
                fault.FailNext = false;
                throw new InvalidOperationException(FailingPublication.Secret);
            }
            return base.SendConnectionsAsync(connectionIds, methodName, args, cancellationToken);
        }
    }

    [Fact]
    public async Task SubscribeBlockedInGroupAdd_LeaveWaitsThenRemovesTheNewSubscription()
    {
        await using var original = new ApiFactory(database.ConnectionString);
        var barrier = new SubscriptionBarrier();
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<ChatHub>>(sp => new BlockingAddLifetimeManager(
                sp.GetRequiredService<ILogger<DefaultHubLifetimeManager<ChatHub>>>(), barrier))));
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var client = member.Client;
        var room = await Room(ownerClient);
        using var join = await client.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        await using var connection = Connection(factory, member.Token);
        var messages = Events(connection);
        var revoked = Revocations(connection);
        await connection.StartAsync();
        var subscribing = connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", room);
        await barrier.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var leaving = client.DeleteAsync($"/api/rooms/{room}/membership");
        barrier.Release.TrySetResult();
        Assert.True((await subscribing).Success);
        using var leave = await leaving;
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
        Assert.Equal(room, (await revoked.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RoomId);
        Assert.False((await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", room)).Success);
        using var sent = await Send(ownerClient, room, Guid.NewGuid());
        await NoEvent(messages);
    }

    private sealed class SubscriptionBarrier
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
    private sealed class BlockingAddLifetimeManager(ILogger<DefaultHubLifetimeManager<ChatHub>> logger, SubscriptionBarrier barrier)
        : DefaultHubLifetimeManager<ChatHub>(logger)
    {
        public override async Task AddToGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default)
        {
            barrier.Entered.TrySetResult();
            await barrier.Release.Task.WaitAsync(cancellationToken);
            await base.AddToGroupAsync(connectionId, groupName, cancellationToken);
        }
    }
    [Fact]
    public async Task AbortFailure_RetainsEntryForRetry_AndDoesNotSkipOtherTabs()
    {
        await using var original = new ApiFactory(database.ConnectionString);
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddSingleton<HubLifetimeManager<ChatHub>>(sp => new BrokenConnectionLifetimeManager(
                sp.GetRequiredService<ILogger<DefaultHubLifetimeManager<ChatHub>>>()))));
        var owner = await User(factory);
        var member = await User(factory);
        using var ownerClient = owner.Client;
        using var client = member.Client;
        var room = await Room(ownerClient);
        using var join = await client.PostAsync($"/api/rooms/{room}/join", null);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        using var scope = factory.Services.CreateScope();
        var subscriptions = scope.ServiceProvider.GetRequiredService<ChatSubscriptions>();
        var broken = new BrokenCallerContext(member.Id);
        await subscriptions.ConnectAsync(broken);
        Assert.True((await subscriptions.SubscribeAsync(broken, room)).Success);
        await using var connection = Connection(factory, member.Token);
        var revoked = Revocations(connection);
        var messages = Events(connection);
        await connection.StartAsync();
        await Subscribe(connection, room);
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var leave = await client.DeleteAsync($"/api/rooms/{room}/membership");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, leave.StatusCode);
            Assert.Equal(room, (await revoked.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10))).RoomId);
        }
        Assert.Equal(2, broken.AbortAttempts);
        using var sent = await Send(ownerClient, room, Guid.NewGuid());
        var lifetime = Assert.IsType<BrokenConnectionLifetimeManager>(factory.Services.GetRequiredService<HubLifetimeManager<ChatHub>>());
        await lifetime.MessagePublished.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains(broken.ConnectionId, lifetime.ExcludedMessageConnections);
        await NoEvent(messages);
        await subscriptions.DisconnectAsync(broken.ConnectionId);
        await subscriptions.DisconnectAsync(broken.ConnectionId); // Duplicate callback is harmless.
        using var retry = await client.DeleteAsync($"/api/rooms/{room}/membership");
        Assert.Equal(HttpStatusCode.NoContent, retry.StatusCode);
        Assert.DoesNotContain(original.Logs.Entries, line => line.Contains(FailingPublication.Secret));
    }

    private sealed class BrokenCallerContext(Guid userId) : HubCallerContext
    {
        public override string ConnectionId => "broken-connection";
        public override string UserIdentifier => userId.ToString("D");
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity());
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override Microsoft.AspNetCore.Http.Features.IFeatureCollection Features { get; } = new Microsoft.AspNetCore.Http.Features.FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public int AbortAttempts { get; private set; }
        public override void Abort()
        {
            AbortAttempts++;
            throw new InvalidOperationException(FailingPublication.Secret);
        }
    }
    private sealed class BrokenConnectionLifetimeManager(ILogger<DefaultHubLifetimeManager<ChatHub>> logger)
        : DefaultHubLifetimeManager<ChatHub>(logger)
    {
        public IReadOnlyList<string> ExcludedMessageConnections { get; private set; } = [];
        public TaskCompletionSource MessagePublished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override Task SendGroupExceptAsync(string groupName, string methodName, object?[] args, IReadOnlyList<string> excludedConnectionIds, CancellationToken cancellationToken = default)
        {
            if (methodName == "MessageCreated")
            {
                ExcludedMessageConnections = excludedConnectionIds.ToArray();
                MessagePublished.TrySetResult();
            }
            return base.SendGroupExceptAsync(groupName, methodName, args, excludedConnectionIds, cancellationToken);
        }
        public override Task RemoveFromGroupAsync(string connectionId, string groupName, CancellationToken cancellationToken = default) =>
            connectionId == "broken-connection" ? Task.FromException(new InvalidOperationException(FailingPublication.Secret))
                : base.RemoveFromGroupAsync(connectionId, groupName, cancellationToken);
    }
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using MiniChat.Api.Realtime;
using MiniChat.Application.Authentication;
using MiniChat.Application.Messages;
using MiniChat.Application.Notifications;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

// Real TCP HTTP/WebSocket transport, not TestServer's WebSocketFactory or a mocked IHubContext.
public sealed class KestrelRealtimeTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task AnonymousConnectionIsRejectedByKestrel()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        factory.UseKestrel(0);
        using var http = factory.CreateClient();
        await using var connection = Connect(http.BaseAddress!, null);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync(timeout.Token));
        Assert.Equal(HttpStatusCode.Unauthorized, failure.StatusCode);
    }

    [Fact]
    public async Task RoomsCommitRevocationReconnectAndRecipientNotifications_OverRealWebSockets()
    {
        await using var factory = new ApiFactory(database.ConnectionString);
        factory.UseKestrel(0);
        using var owner = factory.CreateClient(); using var member = factory.CreateClient(); using var outsider = factory.CreateClient();
        var a = await Register(owner); var b = await Register(member); var c = await Register(outsider);
        var room = await CreateRoom(owner);
        var otherRoom = await CreateRoom(outsider);
        using var added = await owner.PostAsJsonAsync($"/api/rooms/{room}/members", new { username = b.User.Username });
        added.EnsureSuccessStatusCode();
        await using var first = Connect(owner.BaseAddress!, a.AccessToken);
        await using var tab1 = Connect(member.BaseAddress!, b.AccessToken);
        await using var tab2 = Connect(member.BaseAddress!, b.AccessToken);
        await using var other = Connect(outsider.BaseAddress!, c.AccessToken);
        var firstMessages = Listen<MessageDto>(first, "MessageCreated");
        var memberMessages = Listen<MessageDto>(tab1, "MessageCreated");
        var secondMessages = Listen<MessageDto>(tab2, "MessageCreated");
        var otherMessages = Listen<MessageDto>(other, "MessageCreated");
        var firstNotifications = Listen<NotificationDto>(first, "NotificationCreated");
        var notifications1 = Listen<NotificationDto>(tab1, "NotificationCreated");
        var notifications2 = Listen<NotificationDto>(tab2, "NotificationCreated");
        var otherNotifications = Listen<NotificationDto>(other, "NotificationCreated");
        var revoked1 = Listen<RoomAccessRevokedDto>(tab1, "RoomAccessRevoked");
        var revoked2 = Listen<RoomAccessRevokedDto>(tab2, "RoomAccessRevoked");
        var committed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.On<MessageDto>("MessageCreated", async message =>
        {
            try
            {
                await using var db = database.CreateContext();
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                committed.TrySetResult(await db.Messages.AsNoTracking().AnyAsync(row => row.Id == message.Id, timeout.Token));
            }
            catch (Exception failure) { committed.TrySetException(failure); }
        });
        using var startTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await Task.WhenAll(first.StartAsync(startTimeout.Token), tab1.StartAsync(startTimeout.Token), tab2.StartAsync(startTimeout.Token), other.StartAsync(startTimeout.Token));
        Assert.False((await Invoke(other, "SubscribeRoom", room)).Success);
        await Subscribe(first, room); await Subscribe(tab1, room); await Subscribe(tab2, room); await Subscribe(other, otherRoom);
        var saved = await Send(owner, room, $"Hello @{b.User.Username}");
        Assert.Equal(saved.Id, (await Read(firstMessages)).Id);
        Assert.Equal(saved.Id, (await Read(memberMessages)).Id);
        Assert.Equal(saved.Id, (await Read(secondMessages)).Id);
        Assert.True(await committed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
        var notification = await Read(notifications1);
        Assert.Equal(saved.Id, notification.MessageId);
        Assert.Equal(notification.Id, (await Read(notifications2)).Id);
        await Empty(otherMessages); await Empty(firstNotifications); await Empty(otherNotifications);

        var oldId = tab1.ConnectionId;
        using var reconnectTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await tab1.StopAsync(reconnectTimeout.Token);
        await tab1.StartAsync(reconnectTimeout.Token);
        Assert.NotEqual(oldId, tab1.ConnectionId);
        await Subscribe(tab1, room);
        var afterReconnect = await Send(owner, room, "After new connection");
        Assert.Equal(afterReconnect.Id, (await Read(memberMessages)).Id);
        Assert.Equal(afterReconnect.Id, (await Read(secondMessages)).Id);
        Assert.Equal(afterReconnect.Id, (await Read(firstMessages)).Id);

        using var left = await member.DeleteAsync($"/api/rooms/{room}/membership");
        left.EnsureSuccessStatusCode();
        Assert.Equal(room, (await Read(revoked1)).RoomId); Assert.Equal(room, (await Read(revoked2)).RoomId);
        Assert.False((await Invoke(tab1, "SubscribeRoom", room)).Success);
        Assert.False((await Invoke(tab2, "SubscribeRoom", room)).Success);
        var afterLeave = await Send(owner, room, $"No access @{b.User.Username}");
        Assert.Equal(afterLeave.Id, (await Read(firstMessages)).Id);
        await Empty(memberMessages); await Empty(secondMessages); await Empty(notifications1); await Empty(notifications2);
        using var deniedRead = await member.GetAsync($"/api/rooms/{room}/messages");
        using var deniedSend = await member.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content = "denied", clientMessageId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, deniedRead.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deniedSend.StatusCode);
    }

    private static HubConnection Connect(Uri address, string? token) => new HubConnectionBuilder()
        .WithUrl(new Uri(address, "hubs/chat"), options =>
        {
            options.Transports = HttpTransportType.WebSockets;
            options.AccessTokenProvider = () => Task.FromResult(token);
        }).Build();

    private static async Task<TokenDto> Register(HttpClient client)
    {
        var username = "net_" + Guid.NewGuid().ToString("N")[..20];
        var password = "Az9_" + Guid.NewGuid().ToString("N");
        client.Timeout = TimeSpan.FromSeconds(15);
        using var registered = await client.PostAsJsonAsync("/api/auth/register", new { username, password });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username, password });
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return token;
    }
    private static async Task<Guid> CreateRoom(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { name = "Kestrel " + Guid.NewGuid(), visibility = "private" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RoomDto>())!.Id;
    }
    private static async Task<MessageDto> Send(HttpClient client, Guid room, string content)
    {
        using var response = await client.PostAsJsonAsync($"/api/rooms/{room}/messages", new { content, clientMessageId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<MessageDto>())!;
    }
    private static async Task<SubscriptionResult> Invoke(HubConnection connection, string method, Guid room)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        return await connection.InvokeAsync<SubscriptionResult>(method, room, timeout.Token);
    }
    private static async Task Subscribe(HubConnection connection, Guid room) => Assert.True((await Invoke(connection, "SubscribeRoom", room)).Success);
    private static Channel<T> Listen<T>(HubConnection connection, string name)
    {
        var channel = Channel.CreateUnbounded<T>();
        connection.On<T>(name, value => channel.Writer.TryWrite(value));
        return channel;
    }
    private static async Task<T> Read<T>(Channel<T> channel) => await channel.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
    private static async Task Empty<T>(Channel<T> channel)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await channel.Reader.ReadAsync(timeout.Token));
    }
}

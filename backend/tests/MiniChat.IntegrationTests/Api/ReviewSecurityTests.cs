using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Connections;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using MiniChat.Api.Realtime;
using MiniChat.Application.Authentication;
using MiniChat.Application.Rooms;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class ReviewSecurityTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task AuthLimitsReturnSafe429BeforePasswordWork()
    {
        await using var factory = Factory(new() { ["TrafficLimits:LoginPerMinute"] = "2", ["TrafficLimits:RegisterPerMinute"] = "2" });
        using var client = factory.CreateClient();
        for (var i = 0; i < 2; i++)
        {
            using var failed = await client.PostAsJsonAsync("/api/auth/login", new { username = "unknown", password = "wrong" });
            Assert.Equal(HttpStatusCode.Unauthorized, failed.StatusCode);
        }
        using var rejected = await client.PostAsJsonAsync("/api/auth/login", new { username = "unknown", password = "wrong" });
        await Problem(rejected, 429, "rate_limited");
        Assert.NotNull(rejected.Headers.RetryAfter);
        for (var i = 0; i < 2; i++)
        {
            using var invalid = await client.PostAsJsonAsync("/api/auth/register", new { username = "invalid!", password = "short" });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        }
        using var registration = await client.PostAsJsonAsync("/api/auth/register", new { username = "invalid!", password = "short" });
        await Problem(registration, 429, "rate_limited");
    }

    [Fact]
    public async Task ConcurrentSendsAreLimitedByUser_AndRejectedRequestsDoNotPersist()
    {
        await using var factory = Factory(new() { ["TrafficLimits:MessagesPerTenSeconds"] = "2" });
        using var client = factory.CreateClient();
        await Register(client);
        var room = await Room(client);
        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.PostAsJsonAsync($"/api/rooms/{room}/messages",
            new { content = "rate test", clientMessageId = Guid.NewGuid() })));
        try
        {
            Assert.Equal(2, responses.Count(response => response.StatusCode == HttpStatusCode.Created));
            Assert.Equal(8, responses.Count(response => response.StatusCode == HttpStatusCode.TooManyRequests));
            await using var db = database.CreateContext();
            Assert.Equal(2, await db.Messages.CountAsync(message => message.RoomId == room));
        }
        finally { foreach (var response in responses) response.Dispose(); }
        using var secondUser = factory.CreateClient();
        await Register(secondUser);
        var otherRoom = await Room(secondUser);
        using var independent = await secondUser.PostAsJsonAsync($"/api/rooms/{otherRoom}/messages", new { content = "separate budget", clientMessageId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Created, independent.StatusCode);
    }

    [Fact]
    public async Task KestrelRejectsUnlistedWebSocketOrigins_AndOversizeBodies_WithoutLoggingToken()
    {
        await using var factory = Factory(new()
        {
            ["Cors:AllowedOrigins:0"] = "https://chat.example.test",
            ["Logging:LogLevel:Microsoft.AspNetCore.Hosting.Diagnostics"] = "Information"
        });
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        var token = await Register(client);
        var uri = new UriBuilder(new Uri(client.BaseAddress!, "hubs/chat")) { Scheme = "ws", Query = "access_token=" + Uri.EscapeDataString(token.AccessToken) }.Uri;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var denied = new ClientWebSocket();
        denied.Options.SetRequestHeader("Origin", "https://untrusted.example.test");
        await Assert.ThrowsAsync<WebSocketException>(() => denied.ConnectAsync(uri, timeout.Token));
        using var allowed = new ClientWebSocket();
        allowed.Options.SetRequestHeader("Origin", "https://chat.example.test");
        await allowed.ConnectAsync(uri, timeout.Token);
        Assert.Equal(WebSocketState.Open, allowed.State);
        allowed.Abort();
        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/hubs/chat/negotiate");
        preflight.Headers.Add("Origin", "https://chat.example.test");
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        using var cors = await client.SendAsync(preflight);
        Assert.Equal("https://chat.example.test", cors.Headers.GetValues("Access-Control-Allow-Origin").Single());
        using var oversized = await client.PostAsync("/api/rooms", new StringContent(new string(' ', 17000), Encoding.UTF8, "application/json"));
        await Problem(oversized, 413, "request_too_large");
        using var chunked = await client.PostAsync("/api/rooms", new ChunkedContent("{\"name\":\"" + new string('x', 17000) + "\",\"visibility\":\"public\"}"));
        await Problem(chunked, 413, "request_too_large");
        Assert.DoesNotContain(factory.Logs.Entries, entry => entry.Contains(token.AccessToken) || entry.Contains("access_token="));
    }

    [Fact]
    public async Task HubInvocationsHaveTheirOwnBudget_AndNewConnectionHasFreshBudget()
    {
        await using var factory = Factory(new() { ["TrafficLimits:HubBurst"] = "2", ["TrafficLimits:HubPerSecond"] = "1" });
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        var user = await Register(client);
        await using var connection = Connection(client, user.AccessToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await connection.StartAsync(timeout.Token);
        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", Guid.Empty, timeout.Token)));
        Assert.Contains(results, result => result.Error?.Code == "validation_failed");
        Assert.Contains(results, result => result.Error?.Code == "hub_rate_limited");
        await connection.StopAsync(timeout.Token);
        await connection.StartAsync(timeout.Token);
        var fresh = await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", Guid.Empty, timeout.Token);
        Assert.Equal("validation_failed", fresh.Error?.Code);
    }

    [Fact]
    public async Task SubscriptionCapCannotGrowRegistryWithoutBound()
    {
        await using var factory = Factory(new() { ["TrafficLimits:RoomsPerConnection"] = "1" });
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        var user = await Register(client);
        var firstRoom = await Room(client); var secondRoom = await Room(client);
        await using var connection = Connection(client, user.AccessToken);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await connection.StartAsync(timeout.Token);
        Assert.True((await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", firstRoom, timeout.Token)).Success);
        // A normal limit rejection should be returned, not turn into an unbounded allocation.
        var result = await connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", secondRoom, timeout.Token);
        Assert.Equal("subscription_limit", result.Error?.Code);
    }

    private ApiFactory Factory(Dictionary<string, string?> settings) => new(database.ConnectionString, settings: settings);

    [Fact]
    public async Task OversizedHubInvocationClosesTransportBeforeMethodRuns()
    {
        await using var factory = Factory(new());
        factory.UseKestrel(0);
        using var client = factory.CreateClient();
        var user = await Register(client);
        await using var connection = Connection(client, user.AccessToken);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await connection.StartAsync(timeout.Token);
        await Assert.ThrowsAnyAsync<Exception>(() => connection.InvokeAsync<SubscriptionResult>("SubscribeRoom", new string('x', 5000), timeout.Token));
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
    }

    private sealed class ChunkedContent : HttpContent
    {
        private readonly byte[] bytes;
        public ChunkedContent(string value) { bytes = Encoding.UTF8.GetBytes(value); Headers.ContentType = new MediaTypeHeaderValue("application/json"); }
        protected override bool TryComputeLength(out long length) { length = 0; return false; }
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => stream.WriteAsync(bytes).AsTask();
    }

    [Fact]
    public async Task ConnectionCapAndDisconnectCleanup_DoNotRetainUserOrConnectionSlots()
    {
        await using var factory = Factory(new() { ["TrafficLimits:ConnectionsPerUser"] = "1", ["TrafficLimits:TotalConnections"] = "1" });
        using var client = factory.CreateClient();
        var user = await Register(client);
        await using var scope = factory.Services.CreateAsyncScope();
        var subscriptions = scope.ServiceProvider.GetRequiredService<ChatSubscriptions>();
        var first = new Caller(user.User.Id); var second = new Caller(user.User.Id);
        await subscriptions.ConnectAsync(first);
        await Assert.ThrowsAsync<HubException>(() => subscriptions.ConnectAsync(second));
        Assert.True(second.Aborted);
        await subscriptions.DisconnectAsync(first.ConnectionId);
        await subscriptions.DisconnectAsync(first.ConnectionId);
        for (var i = 0; i < 12; i++)
        {
            var replacement = new Caller(user.User.Id);
            await subscriptions.ConnectAsync(replacement);
            Assert.False(replacement.Aborted);
            await subscriptions.DisconnectAsync(replacement.ConnectionId);
        }
    }

    private sealed class Caller(Guid userId) : HubCallerContext
    {
        public bool Aborted { get; private set; }
        public override string ConnectionId { get; } = Guid.NewGuid().ToString();
        public override string UserIdentifier => userId.ToString();
        public override ClaimsPrincipal User { get; } = new(new ClaimsIdentity());
        public override IDictionary<object, object?> Items { get; } = new Dictionary<object, object?>();
        public override IFeatureCollection Features { get; } = new FeatureCollection();
        public override CancellationToken ConnectionAborted => CancellationToken.None;
        public override void Abort() => Aborted = true;
    }
    private static HubConnection Connection(HttpClient client, string token) => new HubConnectionBuilder()
        .WithUrl(new Uri(client.BaseAddress!, "hubs/chat"), options => { options.Transports = HttpTransportType.WebSockets; options.AccessTokenProvider = () => Task.FromResult<string?>(token); }).Build();
    private static async Task<TokenDto> Register(HttpClient client)
    {
        client.Timeout = TimeSpan.FromSeconds(15);
        var request = new { username = "audit_" + Guid.NewGuid().ToString("N")[..15], password = "Az9_" + Guid.NewGuid().ToString("N") };
        using var registered = await client.PostAsJsonAsync("/api/auth/register", request);
        registered.EnsureSuccessStatusCode();
        using var login = await client.PostAsJsonAsync("/api/auth/login", request);
        login.EnsureSuccessStatusCode();
        var token = (await login.Content.ReadFromJsonAsync<TokenDto>())!;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        return token;
    }
    private static async Task<Guid> Room(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync("/api/rooms", new { name = "Audit", visibility = "public" });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<RoomDto>())!.Id;
    }
    private static async Task Problem(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, body.GetProperty("code").GetString());
    }
}

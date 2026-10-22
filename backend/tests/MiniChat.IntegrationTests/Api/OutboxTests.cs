using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MiniChat.Api.Realtime;
using MiniChat.Application.Messages;
using MiniChat.Application.Notifications;
using MiniChat.Application.Outbox;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;
using MiniChat.Infrastructure.Persistence;
using Xunit;

namespace MiniChat.IntegrationTests.Api;

public sealed class OutboxTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task AtomicPersistence_Idempotency_Retry_CrashRecovery_AndReadEvents()
    {
        var clock = new TestClock();
        var reject = new RejectOutboxSave();
        var published = new List<Guid>();
        await using var original = new ApiFactory(database.ConnectionString, runOutbox: false);
        await using var factory = original.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.AddSingleton<TimeProvider>(clock);
            services.AddDbContext<MiniChatDbContext>(options => options.AddInterceptors(reject));
            services.AddScoped<IOutboxPublisher>(provider => new ProbePublisher(provider.GetRequiredService<MiniChatDbContext>(), published));
        }));
        using var client = factory.CreateClient();
        var sender = new ApplicationUser { Id = Guid.NewGuid(), UserName = "outbox_sender", NormalizedUserName = "OUTBOX_SENDER" };
        var recipient = new ApplicationUser { Id = Guid.NewGuid(), UserName = "outbox_recipient", NormalizedUserName = "OUTBOX_RECIPIENT" };
        var room = new ChatRoom(Guid.NewGuid(), "Outbox", null, RoomVisibility.Private, sender.Id, clock.GetUtcNow().UtcDateTime);
        await using (var db = database.CreateContext())
        {
            db.Users.AddRange(sender, recipient);
            db.ChatRooms.Add(room);
            db.RoomMembers.AddRange(new RoomMember(room.Id, sender.Id, room.CreatedAtUtc), new RoomMember(room.Id, recipient.Id, room.CreatedAtUtc));
            await db.SaveChangesAsync();
        }
        var key = Guid.NewGuid();
        async Task<SendMessageResult> Send()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<MessageService>().SendAsync(room.Id, sender.Id, "Hello @outbox_recipient", key, CancellationToken.None);
        }
        reject.Enabled = true;
        await Assert.ThrowsAsync<InvalidOperationException>(Send);
        await using (var db = database.CreateContext())
        {
            Assert.Empty(await db.Messages.ToListAsync());
            Assert.Empty(await db.Notifications.ToListAsync());
            Assert.Empty(await db.OutboxEvents.ToListAsync());
            Assert.Equal(0, (await db.ChatRooms.SingleAsync()).LastMessageSequence);
        }
        reject.Enabled = false;
        var results = await Task.WhenAll(Send(), Send());
        Assert.Single(results, result => result.Created);
        Assert.Equal(results[0].Message.Id, results[1].Message.Id);
        await using (var db = database.CreateContext())
        {
            Assert.Single(await db.Messages.ToListAsync());
            Assert.Single(await db.Notifications.ToListAsync());
            var events = await db.OutboxEvents.ToListAsync();
            Assert.Equal(2, events.Count);
            foreach (var item in events)
            {
                using var payload = JsonDocument.Parse(item.Payload);
                Assert.Equal(item.EventId, payload.RootElement.GetProperty("eventId").GetGuid());
                Assert.Equal(1, payload.RootElement.GetProperty("version").GetInt32());
            }
        }
        var worker = new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), factory.Services.GetRequiredService<ILogger<OutboxWorker>>());
        // Both first attempts fail. No transaction is active during publication.
        Assert.True(await worker.DispatchOneAsync(CancellationToken.None));
        Assert.True(await worker.DispatchOneAsync(CancellationToken.None));
        Assert.False(await worker.DispatchOneAsync(CancellationToken.None));
        await using (var db = database.CreateContext())
            Assert.All(await db.OutboxEvents.ToListAsync(), item =>
            {
                Assert.Null(item.ProcessedAtUtc);
                Assert.Equal(1, item.Attempts);
                Assert.Equal("InvalidOperationException", item.LastErrorType);
                Assert.True(item.NextAttemptAtUtc > clock.GetUtcNow().UtcDateTime);
            });
        clock.Advance(TimeSpan.FromSeconds(1));
        // Simulate send succeeded, but the process died before acknowledgement.
        OutboxDelivery unacknowledged;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            unacknowledged = (await scope.ServiceProvider.GetRequiredService<IOutboxStore>().ClaimAsync(CancellationToken.None))!;
            await scope.ServiceProvider.GetRequiredService<IOutboxPublisher>().PublishAsync(unacknowledged, CancellationToken.None);
        }
        Assert.True(await worker.DispatchOneAsync(CancellationToken.None)); // the other event
        Assert.False(await worker.DispatchOneAsync(CancellationToken.None)); // leased event is not available yet
        clock.Advance(TimeSpan.FromSeconds(31));
        // A new worker/service scope redelivers the same event ID after the lease expires.
        var restartedWorker = new OutboxWorker(factory.Services.GetRequiredService<IServiceScopeFactory>(), factory.Services.GetRequiredService<ILogger<OutboxWorker>>());
        Assert.True(await restartedWorker.DispatchOneAsync(CancellationToken.None));
        Assert.Equal(2, published.Count(id => id == unacknowledged.EventId));
        await using (var db = database.CreateContext())
            Assert.All(await db.OutboxEvents.ToListAsync(), item => Assert.NotNull(item.ProcessedAtUtc));

        Guid notificationId;
        await using (var db = database.CreateContext()) notificationId = (await db.Notifications.SingleAsync()).Id;
        reject.Enabled = true;
        await using (var scope = factory.Services.CreateAsyncScope())
            await Assert.ThrowsAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<NotificationService>().ReadAsync(recipient.Id, notificationId, CancellationToken.None));
        await using (var db = database.CreateContext()) Assert.Null((await db.Notifications.SingleAsync()).ReadAtUtc);
        reject.Enabled = false;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<NotificationService>();
            await service.ReadAllAsync(recipient.Id, CancellationToken.None);
            await service.ReadAsync(recipient.Id, notificationId, CancellationToken.None);
        }
        await using (var db = database.CreateContext())
        {
            Assert.NotNull((await db.Notifications.SingleAsync()).ReadAtUtc);
            var reads = await db.OutboxEvents.Where(item => item.EventType == "NotificationRead").ToListAsync();
            Assert.Equal(2, reads.Count); // read-all and repeated read each invalidate other tabs.
            Assert.All(reads, item => Assert.Equal(recipient.Id, item.TargetId));
        }
        Assert.DoesNotContain(original.Logs.Entries, line => line.Contains("PRIVATE_TRANSPORT_ERROR"));
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan value) => now += value;
    }
    private sealed class RejectOutboxSave : SaveChangesInterceptor
    {
        public bool Enabled { get; set; }
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Enabled && eventData.Context!.ChangeTracker.Entries<OutboxEvent>().Any(item => item.State == EntityState.Added))
                throw new InvalidOperationException("Simulated outbox write failure");
            return ValueTask.FromResult(result);
        }
    }
    private sealed class ProbePublisher(MiniChatDbContext db, List<Guid> published) : IOutboxPublisher
    {
        public async Task PublishAsync(OutboxDelivery delivery, CancellationToken ct)
        {
            Assert.Null(db.Database.CurrentTransaction);
            Assert.True(await db.Messages.AnyAsync(ct));
            if (delivery.Attempts == 1) throw new InvalidOperationException("PRIVATE_TRANSPORT_ERROR");
            published.Add(delivery.EventId);
        }
    }
}

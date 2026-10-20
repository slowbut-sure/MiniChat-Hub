using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MiniChat.Domain.Messages;
using MiniChat.Domain.Notifications;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure;
using MiniChat.Infrastructure.Identity;
using MiniChat.Infrastructure.Persistence;
using Npgsql;
using Xunit;

namespace MiniChat.IntegrationTests;

public sealed class PersistenceTests(PostgresFixture database) : IClassFixture<PostgresFixture>
{
    private static DateTime Now() => DateTime.UtcNow;
    private static ApplicationUser User()
    {
        var name = "u" + Guid.NewGuid().ToString("N")[..20];
        return new ApplicationUser { Id = Guid.NewGuid(), UserName = name, NormalizedUserName = name.ToUpperInvariant() };
    }

    private async Task<(Guid UserId, Guid RoomId)> SeedAsync()
    {
        await using var context = database.CreateContext();
        var user = User();
        var room = new ChatRoom(Guid.NewGuid(), "Test room", null, RoomVisibility.Public, user.Id, Now());
        context.Users.Add(user);
        context.ChatRooms.Add(room);
        context.RoomMembers.Add(new RoomMember(room.Id, user.Id, Now()));
        await context.SaveChangesAsync();
        return (user.Id, room.Id);
    }

    private static Message NewMessage(Guid room, Guid sender, long sequence, Guid? clientId = null) =>
        new(Guid.NewGuid(), room, sender, new MessageContent("Integration test message"),
            clientId ?? Guid.NewGuid(), sequence, Now());

    private static async Task AssertConstraintAsync(MiniChatDbContext context, string sqlState)
    {
        var exception = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
        Assert.Equal(sqlState, Assert.IsType<PostgresException>(exception.InnerException).SqlState);
    }

    [Fact]
    public async Task Migrations_AreAppliedAndMatchModelAndQueryIndexes()
    {
        await using var context = database.CreateContext();
        Assert.Equal(context.Database.GetMigrations(), await context.Database.GetAppliedMigrationsAsync());
        var indexes = await context.Database.SqlQueryRaw<string>("SELECT indexdef AS \"Value\" FROM pg_indexes WHERE schemaname = 'public'").ToListAsync();
        Assert.Contains(indexes, definition => definition.Contains("IX_Notifications_UnreadRecipient") && definition.Contains("ReadAtUtc") && definition.Contains("IS NULL"));
        Assert.Contains(indexes, definition => definition.Contains("IX_RoomMembers_RoomId_JoinedAtUtc_UserId") && definition.Contains("JoinedAtUtc") && definition.Contains("DESC"));
        Assert.Empty(await context.Database.GetPendingMigrationsAsync());
        Assert.False(context.Database.HasPendingModelChanges());
        await context.Database.MigrateAsync(); // Applying twice is safe.
        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", context.Database.ProviderName);
    }

    [Fact]
    public async Task Identity_NormalizesUsernameAndRejectsCaseInsensitiveDuplicate()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["ConnectionStrings:MiniChat"] = database.ConnectionString }).Build();
        await using var services = new ServiceCollection().AddLogging().AddInfrastructure(config).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var manager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var name = "Mixed_" + Guid.NewGuid().ToString("N")[..12];
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = name };
        Assert.True((await manager.CreateAsync(user)).Succeeded);
        Assert.Equal(name.ToUpperInvariant(), user.NormalizedUserName);
        Assert.Equal(user.Id, (await manager.FindByNameAsync(name.ToLowerInvariant()))!.Id);
        var result = await manager.CreateAsync(new ApplicationUser { Id = Guid.NewGuid(), UserName = name.ToLowerInvariant() });
        Assert.Contains(result.Errors, error => error.Code == "DuplicateUserName");

        await using var context = database.CreateContext();
        context.Users.Add(new ApplicationUser
        {
            Id = Guid.NewGuid(), UserName = name.ToLowerInvariant(), NormalizedUserName = name.ToUpperInvariant()
        });
        await AssertConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task Membership_IsUniqueByRoomAndUser()
    {
        var (user, room) = await SeedAsync();
        await using var context = database.CreateContext();
        context.RoomMembers.Add(new RoomMember(room, user, Now()));
        await AssertConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
    }

    [Fact]
    public async Task Messages_EnforceRoomSequenceAndSenderClientIdAcrossRooms()
    {
        var (user, room) = await SeedAsync();
        var client = Guid.NewGuid();
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(NewMessage(room, user, 1, client));
            await context.SaveChangesAsync();
        }
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(NewMessage(room, user, 1));
            await AssertConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
        }
        await using (var context = database.CreateContext())
        {
            var otherRoom = new ChatRoom(Guid.NewGuid(), "Other room", null, RoomVisibility.Private, user, Now());
            context.ChatRooms.Add(otherRoom);
            await context.SaveChangesAsync();
            context.Messages.Add(NewMessage(otherRoom.Id, user, 1, client));
            await AssertConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
        }
        // The same client UUID is allowed for a different sender.
        var (otherUser, otherRoomId) = await SeedAsync();
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(NewMessage(otherRoomId, otherUser, 1, client));
            await context.SaveChangesAsync();
        }
    }

    [Fact]
    public async Task ForeignKeys_RejectOrphansAndRestrictDeletingReferencedData()
    {
        var (user, room) = await SeedAsync();
        await using (var context = database.CreateContext())
        {
            context.RoomMembers.Add(new RoomMember(room, Guid.NewGuid(), Now()));
            await AssertConstraintAsync(context, PostgresErrorCodes.ForeignKeyViolation);
        }
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(NewMessage(Guid.NewGuid(), user, 1));
            await AssertConstraintAsync(context, PostgresErrorCodes.ForeignKeyViolation);
        }
        await using (var context = database.CreateContext())
        {
            context.Users.Remove(await context.Users.SingleAsync(item => item.Id == user));
            await AssertConstraintAsync(context, PostgresErrorCodes.RestrictViolation);
        }
        await using (var context = database.CreateContext())
        {
            context.ChatRooms.Remove(await context.ChatRooms.SingleAsync(item => item.Id == room));
            await AssertConstraintAsync(context, PostgresErrorCodes.RestrictViolation);
        }
    }

    [Fact]
    public async Task Notifications_AreUniqueAndCannotReferenceMessageInAnotherRoom()
    {
        var (user, room) = await SeedAsync();
        var (_, otherRoom) = await SeedAsync();
        var message = NewMessage(room, user, 1);
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(message);
            context.Notifications.Add(new Notification(Guid.NewGuid(), user, room, message.Id, Now()));
            await context.SaveChangesAsync();
        }
        await using (var context = database.CreateContext())
        {
            context.Notifications.Add(new Notification(Guid.NewGuid(), user, room, message.Id, Now()));
            await AssertConstraintAsync(context, PostgresErrorCodes.UniqueViolation);
        }
        await using (var context = database.CreateContext())
        {
            // Use a different recipient to avoid hitting the unique index first.
            var recipient = User();
            context.Users.Add(recipient);
            context.Notifications.Add(new Notification(Guid.NewGuid(), recipient.Id, otherRoom, message.Id, Now()));
            await AssertConstraintAsync(context, PostgresErrorCodes.ForeignKeyViolation);
        }
    }

    [Fact]
    public async Task UtcTimestampsAndMessageContent_RoundTrip()
    {
        var (user, room) = await SeedAsync();
        var message = NewMessage(room, user, 1);
        var notification = new Notification(Guid.NewGuid(), user, room, message.Id, message.CreatedAtUtc);
        await using (var context = database.CreateContext())
        {
            context.Messages.Add(message);
            context.Notifications.Add(notification);
            await context.SaveChangesAsync();
        }
        await using (var context = database.CreateContext())
        {
            var loaded = await context.Messages.SingleAsync(item => item.Id == message.Id);
            Assert.Equal(DateTimeKind.Utc, loaded.CreatedAtUtc.Kind);
            Assert.True(Math.Abs((loaded.CreatedAtUtc - message.CreatedAtUtc).Ticks) < 10); // PostgreSQL microseconds.
            Assert.Equal(message.Content, loaded.Content);
            Assert.Equal(DateTimeKind.Utc, (await context.ChatRooms.SingleAsync(item => item.Id == room)).CreatedAtUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, (await context.RoomMembers.SingleAsync(item => item.RoomId == room)).JoinedAtUtc.Kind);
            Assert.Equal(DateTimeKind.Utc, (await context.Notifications.SingleAsync(item => item.Id == notification.Id)).CreatedAtUtc.Kind);
            context.Entry(loaded).Property(item => item.CreatedAtUtc).CurrentValue = DateTime.SpecifyKind(Now(), DateTimeKind.Unspecified);
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => context.SaveChangesAsync());
            Assert.IsType<ArgumentException>(error.InnerException);
        }
    }

    [Fact]
    public async Task Sequence_RequiresExplicitTransaction()
    {
        await using var context = database.CreateContext();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new PostgresRoomSequenceAllocator(context).NextAsync(Guid.NewGuid()));
    }

    [Fact]
    public async Task ConcurrentWriters_ObservePreviousCommitsAndUniqueIncreasingSequences()
    {
        var (user, room) = await SeedAsync();
        var sequences = await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
        {
            await using var context = database.CreateContext();
            await using var transaction = await context.Database.BeginTransactionAsync();
            var sequence = await new PostgresRoomSequenceAllocator(context).NextAsync(room);
            // After obtaining N, all messages 1..N-1 must already be committed and visible.
            Assert.Equal(sequence - 1, await context.Messages.LongCountAsync(message => message.RoomId == room));
            context.Messages.Add(NewMessage(room, user, sequence));
            await context.SaveChangesAsync();
            await transaction.CommitAsync();
            return sequence;
        }));
        Assert.Equal(Enumerable.Range(1, 12).Select(value => (long)value), sequences.Order());
        await using var verification = database.CreateContext();
        Assert.Equal(12, (await verification.ChatRooms.SingleAsync(item => item.Id == room)).LastMessageSequence);
    }

    [Fact]
    public async Task Rollback_RevertsCounterMessageAndNotification()
    {
        var (user, room) = await SeedAsync();
        await using (var context = database.CreateContext())
        {
            await using var transaction = await context.Database.BeginTransactionAsync();
            var sequence = await new PostgresRoomSequenceAllocator(context).NextAsync(room);
            var message = NewMessage(room, user, sequence);
            context.Messages.Add(message);
            context.Notifications.Add(new Notification(Guid.NewGuid(), user, room, message.Id, Now()));
            await context.SaveChangesAsync();
            await transaction.RollbackAsync();
        }
        await using var verification = database.CreateContext();
        Assert.Empty(await verification.Messages.Where(item => item.RoomId == room).ToListAsync());
        Assert.Empty(await verification.Notifications.Where(item => item.RoomId == room).ToListAsync());
        Assert.Equal(0, (await verification.ChatRooms.SingleAsync(item => item.Id == room)).LastMessageSequence);
        await using var nextTransaction = await verification.Database.BeginTransactionAsync();
        Assert.Equal(1, await new PostgresRoomSequenceAllocator(verification).NextAsync(room));
        await nextTransaction.RollbackAsync();
    }

    [Fact]
    public async Task AllocatingInOneRoom_DoesNotBlockAnotherRoom()
    {
        var (_, room) = await SeedAsync();
        var (_, otherRoom) = await SeedAsync();
        await using var first = database.CreateContext();
        await using var firstTransaction = await first.Database.BeginTransactionAsync();
        await new PostgresRoomSequenceAllocator(first).NextAsync(room);
        await using var second = database.CreateContext();
        await using var secondTransaction = await second.Database.BeginTransactionAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Assert.Equal(1, await new PostgresRoomSequenceAllocator(second).NextAsync(otherRoom, timeout.Token));
        await secondTransaction.RollbackAsync();
        await firstTransaction.RollbackAsync();
    }
}

using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using MiniChat.Domain.Messages;
using MiniChat.Domain.Notifications;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence;

public sealed class MiniChatDbContext(DbContextOptions<MiniChatDbContext> options)
    : IdentityDbContext<ApplicationUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<ChatRoom> ChatRooms => Set<ChatRoom>();
    public DbSet<RoomMember> RoomMembers => Set<RoomMember>();
    public DbSet<Message> Messages => Set<Message>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<OutboxEvent> OutboxEvents => Set<OutboxEvent>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Identity-owned claims/logins/tokens/role links follow Identity cascade semantics.
        // Chat entities are configured separately with Restrict, preserving history.
        foreach (var foreignKey in builder.Model.GetEntityTypes().SelectMany(entity => entity.GetForeignKeys()))
        {
            foreignKey.DeleteBehavior = DeleteBehavior.Cascade;
        }

        builder.ApplyConfigurationsFromAssembly(typeof(MiniChatDbContext).Assembly);
    }
}

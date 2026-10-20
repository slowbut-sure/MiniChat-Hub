using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniChat.Domain.Messages;
using MiniChat.Domain.Notifications;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence.Configurations;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications", table =>
            table.HasCheckConstraint("CK_Notifications_Type", """ "Type" = 'Mention' """));
        builder.HasKey(notification => notification.Id);
        builder.Property(notification => notification.Id).ValueGeneratedNever();
        builder.Property(notification => notification.Type).HasConversion<string>().HasMaxLength(16);
        builder.Property(notification => notification.CreatedAtUtc).HasColumnType("timestamp with time zone");
        builder.Property(notification => notification.ReadAtUtc).HasColumnType("timestamp with time zone");
        builder.HasIndex(notification => new { notification.RecipientId, notification.CreatedAtUtc, notification.Id })
            .IsDescending(false, true, true);
        builder.HasIndex(notification => notification.RecipientId).HasFilter("\"ReadAtUtc\" IS NULL").HasDatabaseName("IX_Notifications_UnreadRecipient");
        builder.HasIndex(notification => new { notification.RecipientId, notification.MessageId, notification.Type }).IsUnique();
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(notification => notification.RecipientId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ChatRoom>().WithMany().HasForeignKey(notification => notification.RoomId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Message>().WithMany()
            .HasForeignKey(notification => new { notification.MessageId, notification.RoomId })
            .HasPrincipalKey(message => new { message.Id, message.RoomId }).OnDelete(DeleteBehavior.Restrict);
    }
}

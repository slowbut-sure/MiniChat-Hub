using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniChat.Domain.Messages;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence.Configurations;

internal sealed class MessageConfiguration : IEntityTypeConfiguration<Message>
{
    public void Configure(EntityTypeBuilder<Message> builder)
    {
        builder.ToTable("Messages", table =>
        {
            table.HasCheckConstraint("CK_Messages_Sequence", """ "Sequence" > 0 """);
            table.HasCheckConstraint("CK_Messages_Content", """ length("Content") BETWEEN 1 AND 2000 """);
        });
        builder.HasKey(message => message.Id);
        builder.Property(message => message.Id).ValueGeneratedNever();
        // Also permits an FK that prevents notifications pointing to a different room.
        builder.HasAlternateKey(message => new { message.Id, message.RoomId });
        builder.Property(message => message.Content)
            .HasConversion(content => content.Value, value => new MessageContent(value))
            .HasMaxLength(MessageContent.MaxLength).IsRequired();
        builder.Property(message => message.CreatedAtUtc).HasColumnType("timestamp with time zone");
        builder.HasIndex(message => new { message.RoomId, message.Sequence }).IsUnique();
        builder.HasIndex(message => new { message.SenderId, message.ClientMessageId }).IsUnique();
        builder.HasOne<ChatRoom>().WithMany().HasForeignKey(message => message.RoomId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(message => message.SenderId).OnDelete(DeleteBehavior.Restrict);
    }
}

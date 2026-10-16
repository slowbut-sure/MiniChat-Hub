using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence.Configurations;

internal sealed class ChatRoomConfiguration : IEntityTypeConfiguration<ChatRoom>
{
    public void Configure(EntityTypeBuilder<ChatRoom> builder)
    {
        builder.ToTable("ChatRooms", table =>
        {
            table.HasCheckConstraint("CK_ChatRooms_Sequence", """ "LastMessageSequence" >= 0 """);
            table.HasCheckConstraint("CK_ChatRooms_Visibility", """ "Visibility" IN ('Public', 'Private') """);
            table.HasCheckConstraint("CK_ChatRooms_Name", """ length(btrim("Name")) > 0 """);
        });
        builder.HasKey(room => room.Id);
        builder.Property(room => room.Id).ValueGeneratedNever();
        builder.Property(room => room.Name).HasMaxLength(100).IsRequired();
        builder.Property(room => room.Description).HasMaxLength(500);
        builder.Property(room => room.Visibility).HasConversion<string>().HasMaxLength(16);
        builder.Property(room => room.CreatedAtUtc).HasColumnType("timestamp with time zone");
        var counter = builder.Property(room => room.LastMessageSequence).HasDefaultValue(0L).ValueGeneratedOnAddOrUpdate();
        counter.Metadata.SetBeforeSaveBehavior(PropertySaveBehavior.Ignore);
        counter.Metadata.SetAfterSaveBehavior(PropertySaveBehavior.Ignore);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(room => room.OwnerId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(room => new { room.Visibility, room.CreatedAtUtc, room.Id });
    }
}

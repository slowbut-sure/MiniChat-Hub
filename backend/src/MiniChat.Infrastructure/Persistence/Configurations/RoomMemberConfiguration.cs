using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniChat.Domain.Rooms;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence.Configurations;

internal sealed class RoomMemberConfiguration : IEntityTypeConfiguration<RoomMember>
{
    public void Configure(EntityTypeBuilder<RoomMember> builder)
    {
        builder.ToTable("RoomMembers");
        builder.HasKey(member => new { member.RoomId, member.UserId });
        builder.Property(member => member.JoinedAtUtc).HasColumnType("timestamp with time zone");
        builder.HasIndex(member => new { member.UserId, member.RoomId });
        builder.HasIndex(member => new { member.RoomId, member.JoinedAtUtc, member.UserId }).IsDescending(false, true, true);
        builder.HasOne<ChatRoom>().WithMany().HasForeignKey(member => member.RoomId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(member => member.UserId).OnDelete(DeleteBehavior.Restrict);
    }
}

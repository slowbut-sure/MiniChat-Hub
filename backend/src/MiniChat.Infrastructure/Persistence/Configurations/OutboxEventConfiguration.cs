using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace MiniChat.Infrastructure.Persistence.Configurations;

public sealed class OutboxEventConfiguration : IEntityTypeConfiguration<OutboxEvent>
{
    public void Configure(EntityTypeBuilder<OutboxEvent> builder)
    {
        builder.ToTable("OutboxEvents");
        builder.HasKey(item => item.EventId);
        builder.Property(item => item.EventType).HasMaxLength(64).IsRequired();
        builder.Property(item => item.Payload).HasColumnType("jsonb").IsRequired();
        builder.Property(item => item.LastErrorType).HasMaxLength(128);
        builder.HasIndex(item => new { item.NextAttemptAtUtc, item.CreatedAtUtc, item.EventId })
            .HasFilter("\"ProcessedAtUtc\" IS NULL");
        // TargetId is a room/user delivery address, not a polymorphic foreign key.
        // Records must survive independently until acknowledgement/retention cleanup.
    }
}

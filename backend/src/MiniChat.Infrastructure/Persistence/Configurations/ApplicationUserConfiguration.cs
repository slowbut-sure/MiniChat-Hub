using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Infrastructure.Persistence.Configurations;

internal sealed class ApplicationUserConfiguration : IEntityTypeConfiguration<ApplicationUser>
{
    public void Configure(EntityTypeBuilder<ApplicationUser> builder)
    {
        builder.Property(user => user.Id).ValueGeneratedNever();
        builder.Property(user => user.UserName).HasMaxLength(32).IsRequired();
        builder.Property(user => user.NormalizedUserName).HasMaxLength(32).IsRequired();
        builder.HasIndex(user => user.NormalizedUserName).IsUnique().HasDatabaseName("UserNameIndex");
        builder.ToTable("AspNetUsers", table =>
        {
            table.HasCheckConstraint("CK_Users_Username", """ "UserName" ~ '^[A-Za-z0-9_]{3,32}$' """);
            table.HasCheckConstraint("CK_Users_NormalizedUsername", """ "NormalizedUserName" = upper("UserName" COLLATE "C") """);
        });
    }
}

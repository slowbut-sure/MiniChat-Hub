using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace MiniChat.Infrastructure.Persistence;

public sealed class MiniChatDbContextFactory : IDesignTimeDbContextFactory<MiniChatDbContext>
{
    public MiniChatDbContext CreateDbContext(string[] args)
    {
        var configuration = new ConfigurationBuilder().AddEnvironmentVariables().Build();
        var options = new DbContextOptionsBuilder<MiniChatDbContext>()
            .UseNpgsql(DatabaseConfiguration.GetConnectionString(configuration)).Options;
        return new MiniChatDbContext(options);
    }
}

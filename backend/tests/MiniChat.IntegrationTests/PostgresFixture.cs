using Microsoft.EntityFrameworkCore;
using MiniChat.Infrastructure.Persistence;
using Testcontainers.PostgreSql;
using Xunit;

namespace MiniChat.IntegrationTests;

public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer container = new PostgreSqlBuilder("postgres:18.3-bookworm")
        .WithDatabase("minichat_tests")
        .WithUsername("minichat_tests")
        .WithPassword(Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)))
        .Build();

    public string ConnectionString => container.GetConnectionString();

    public MiniChatDbContext CreateContext() => new(
        new DbContextOptionsBuilder<MiniChatDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await container.StartAsync();
        await using var context = CreateContext();
        // Apply the checked-in migrations, never EnsureCreated or an in-memory provider.
        await context.Database.MigrateAsync();
    }

    public Task DisposeAsync() => container.DisposeAsync().AsTask();
}

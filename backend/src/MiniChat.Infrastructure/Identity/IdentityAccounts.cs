using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MiniChat.Application.Authentication;
using MiniChat.Infrastructure.Persistence;
using Npgsql;

namespace MiniChat.Infrastructure.Identity;

public sealed class IdentityAccounts(UserManager<ApplicationUser> manager, MiniChatDbContext context,
    IPasswordHasher<ApplicationUser> hasher) : IIdentityAccounts
{
    // Random, process-local dummy hash avoids skipping password work for unknown usernames.
    private static readonly ApplicationUser DummyUser = new() { Id = Guid.NewGuid() };
    private static readonly string DummyHash = new PasswordHasher<ApplicationUser>().HashPassword(
        DummyUser, Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));

    public async Task<RegistrationResult> RegisterAsync(string username, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = new ApplicationUser { Id = Guid.NewGuid(), UserName = username };
        try
        {
            var result = await manager.CreateAsync(user, password);
            if (result.Succeeded) return new(new AccountDto(user.Id, user.UserName!), null);
            return new(null, result.Errors.Any(error => error.Code == "DuplicateUserName")
                ? "username_taken" : "validation_failed");
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "UserNameIndex" })
        {
            // Covers concurrent registration after Identity's pre-check.
            context.ChangeTracker.Clear();
            return new(null, "username_taken");
        }
    }

    public async Task<AccountDto?> VerifyAsync(string username, string password, CancellationToken cancellationToken)
    {
        var normalized = manager.NormalizeName(username);
        var user = await context.Users.SingleOrDefaultAsync(item => item.NormalizedUserName == normalized, cancellationToken);
        if (user is null)
        {
            hasher.VerifyHashedPassword(DummyUser, DummyHash, password);
            return null;
        }
        cancellationToken.ThrowIfCancellationRequested();
        var valid = await manager.CheckPasswordAsync(user, password);
        cancellationToken.ThrowIfCancellationRequested();
        return valid ? new AccountDto(user.Id, user.UserName!) : null;
    }

    public Task<AccountDto?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Users.AsNoTracking().Where(user => user.Id == id)
            .Select(user => new AccountDto(user.Id, user.UserName!)).SingleOrDefaultAsync(cancellationToken);
}

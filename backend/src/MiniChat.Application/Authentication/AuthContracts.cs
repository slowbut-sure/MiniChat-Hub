namespace MiniChat.Application.Authentication;

public sealed record AccountDto(Guid Id, string Username);
public sealed record TokenDto(string AccessToken, string TokenType, DateTime ExpiresAtUtc, AccountDto User);
public sealed record RegistrationResult(AccountDto? Account, string? Error);

public interface IIdentityAccounts
{
    Task<RegistrationResult> RegisterAsync(string username, string password, CancellationToken cancellationToken);
    Task<AccountDto?> VerifyAsync(string username, string password, CancellationToken cancellationToken);
    Task<AccountDto?> FindAsync(Guid id, CancellationToken cancellationToken);
}

public interface IAccessTokenIssuer
{
    TokenDto Issue(AccountDto account);
}

public sealed class AuthenticationService(IIdentityAccounts accounts, IAccessTokenIssuer tokens)
{
    public Task<RegistrationResult> RegisterAsync(string username, string password, CancellationToken cancellationToken) =>
        accounts.RegisterAsync(username, password, cancellationToken);

    public async Task<TokenDto?> LoginAsync(string username, string password, CancellationToken cancellationToken)
    {
        var account = await accounts.VerifyAsync(username, password, cancellationToken);
        return account is null ? null : tokens.Issue(account);
    }

    public Task<AccountDto?> MeAsync(Guid id, CancellationToken cancellationToken) =>
        accounts.FindAsync(id, cancellationToken);
}

using Microsoft.AspNetCore.Identity;

namespace MiniChat.Infrastructure.Identity;

public sealed class AccountPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        var valid = password is { Length: <= 128 } && password.Any(char.IsLetter);
        return Task.FromResult(valid ? IdentityResult.Success : IdentityResult.Failed(
            new IdentityError { Code = "InvalidPassword", Description = "Password must contain a letter and be at most 128 characters." }));
    }
}

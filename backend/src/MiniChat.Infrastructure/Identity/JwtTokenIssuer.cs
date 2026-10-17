using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MiniChat.Application.Authentication;

namespace MiniChat.Infrastructure.Identity;

public sealed class JwtTokenIssuer(IOptions<JwtSettings> settings, TimeProvider clock) : IAccessTokenIssuer
{
    public TokenDto Issue(AccountDto account)
    {
        var options = settings.Value;
        // JWT NumericDate has second precision; expiresAtUtc must describe the same instant.
        var now = DateTimeOffset.FromUnixTimeSeconds(clock.GetUtcNow().ToUnixTimeSeconds()).UtcDateTime;
        var expires = now.AddMinutes(options.LifetimeMinutes);
        var token = new JwtSecurityToken(options.Issuer, options.Audience,
            [new Claim(JwtRegisteredClaimNames.Sub, account.Id.ToString()),
             new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())],
            now, expires, new SigningCredentials(
                new SymmetricSecurityKey(Convert.FromBase64String(options.SigningKeyBase64)),
                SecurityAlgorithms.HmacSha256));
        return new TokenDto(new JwtSecurityTokenHandler().WriteToken(token), "Bearer", expires, account);
    }
}

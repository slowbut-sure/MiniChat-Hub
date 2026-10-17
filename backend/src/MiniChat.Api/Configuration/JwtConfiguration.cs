using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using MiniChat.Infrastructure.Identity;

namespace MiniChat.Api.Configuration;

internal static class JwtConfiguration
{
    public static IServiceCollection AddJwtAuthentication(this IServiceCollection services)
    {
        services.AddOptions<JwtSettings>().BindConfiguration("Jwt")
            .Validate(settings => settings.IsValid(), "JWT requires issuer, audience, a base64 key of at least 32 bytes, and lifetime 1–1440 minutes.")
            .ValidateOnStart();
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtSettings>>((options, settings) =>
            {
                var jwt = settings.Value;
                options.MapInboundClaims = false;
                options.IncludeErrorDetails = false;
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        // Browser WebSocket/SSE APIs cannot set Authorization. Never accept this on REST,
                        // negotiate, or lookalike prefixes such as /hubs/chat-other.
                        if (context.Request.Path == "/hubs/chat" && !context.Request.Headers.ContainsKey("Authorization")
                            && context.Request.Query.TryGetValue("access_token", out var token) && token.Count == 1)
                            context.Token = token[0];
                        return Task.CompletedTask;
                    }
                };
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true, ValidIssuer = jwt.Issuer,
                    ValidateAudience = true, ValidAudience = jwt.Audience,
                    IgnoreTrailingSlashWhenValidatingAudience = false,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Convert.FromBase64String(jwt.SigningKeyBase64)),
                    ValidateLifetime = true, RequireExpirationTime = true, RequireSignedTokens = true,
                    ClockSkew = TimeSpan.Zero, ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
                    NameClaimType = "sub"
                };
            });
        services.AddAuthorization();
        return services;
    }
}

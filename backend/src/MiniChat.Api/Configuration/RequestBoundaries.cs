using Microsoft.Extensions.Options;
using MiniChat.Api.Errors;

namespace MiniChat.Api.Configuration;

internal sealed class RequestBoundaries(RequestDelegate next)
{
    public const int MaxBodyBytes = 16 * 1024;
    public async Task InvokeAsync(HttpContext context, IOptions<CorsSettings> cors)
    {
        // Browsers do not enforce CORS on WebSocket upgrades. Reject their Origin explicitly.
        // Native bearer clients may omit Origin; Origin never replaces JWT/membership checks.
        if (context.Request.Path.StartsWithSegments("/hubs/chat") && context.Request.Headers.TryGetValue("Origin", out var origin)
            && (origin.Count != 1 || !cors.Value.AllowedOrigins.Contains(origin[0], StringComparer.Ordinal)))
        {
            await ApiProblems.WriteAsync(context, 403, context.RequestAborted);
            return;
        }
        if (context.Request.ContentLength > MaxBodyBytes)
        {
            await ApiProblems.WriteAsync(context, 413, context.RequestAborted);
            return;
        }
        await next(context);
    }
}

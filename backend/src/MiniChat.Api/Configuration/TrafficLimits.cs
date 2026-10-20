using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using MiniChat.Api.Errors;

namespace MiniChat.Api.Configuration;

public sealed class TrafficLimits
{
    public int LoginPerMinute { get; init; } = 30;
    public int RegisterPerMinute { get; init; } = 10;
    public int MessagesPerTenSeconds { get; init; } = 60;
    public int HubBurst { get; init; } = 20;
    public int HubPerSecond { get; init; } = 5;
    public int ConnectionsPerUser { get; init; } = 8;
    public int TotalConnections { get; init; } = 4096;
    public int RoomsPerConnection { get; init; } = 32;
    public bool IsValid() => new[] { LoginPerMinute, RegisterPerMinute, MessagesPerTenSeconds, HubBurst,
        HubPerSecond, ConnectionsPerUser, TotalConnections, RoomsPerConnection }.All(value => value is > 0 and <= 10000);
}

internal static class HttpTrafficLimits
{
    public static IServiceCollection AddTrafficLimits(this IServiceCollection services)
    {
        services.AddOptions<TrafficLimits>().BindConfiguration("TrafficLimits").Validate(value => value.IsValid(), "Invalid TrafficLimits configuration.").ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<TrafficLimits>>().Value);
        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<TrafficLimits>((options, limits) =>
        {
            options.RejectionStatusCode = 429;
            options.OnRejected = async (context, ct) =>
            {
                var seconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? Math.Max(1, Math.Ceiling(retry.TotalSeconds)) : 1;
                context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                await ApiProblems.WriteAsync(context.HttpContext, 429, ct);
            };
            options.AddPolicy("login", context => Window(Ip(context), limits.LoginPerMinute, 60));
            options.AddPolicy("register", context => Window(Ip(context), limits.RegisterPerMinute, 60));
            options.AddPolicy("messages", context => Window(context.User.FindFirst("sub")?.Value ?? Ip(context), limits.MessagesPerTenSeconds, 10));
            // Bounds REST/handshake load too; HTTP limiting does not count WebSocket invocations.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                Window(Ip(context), 600, 60));
        });
        return services;
    }
    private static string Ip(HttpContext context) => context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    private static RateLimitPartition<string> Window(string key, int permits, int seconds) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = permits, Window = TimeSpan.FromSeconds(seconds), QueueLimit = 0, AutoReplenishment = true });
}

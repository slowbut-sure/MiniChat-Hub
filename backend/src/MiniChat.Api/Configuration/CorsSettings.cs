namespace MiniChat.Api.Configuration;

public sealed class CorsSettings
{
    public string[] AllowedOrigins { get; init; } = [];

    public bool IsValid() => AllowedOrigins.All(origin =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && uri.Scheme is "http" or "https"
        && string.IsNullOrEmpty(uri.UserInfo)
        && !origin.Contains('*')
        && string.Equals(origin, uri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase));
}

namespace MiniChat.Infrastructure.Identity;

public sealed class JwtSettings
{
    public string Issuer { get; init; } = "";
    public string Audience { get; init; } = "";
    public string SigningKeyBase64 { get; init; } = "";
    public int LifetimeMinutes { get; init; } = 30;

    public bool IsValid()
    {
        if (string.IsNullOrWhiteSpace(Issuer) || string.IsNullOrWhiteSpace(Audience)
            || LifetimeMinutes is < 1 or > 1440) return false;
        try { return Convert.FromBase64String(SigningKeyBase64).Length >= 32; }
        catch (FormatException) { return false; }
    }
}

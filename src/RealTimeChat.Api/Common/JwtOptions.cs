namespace RealTimeChat.Api.Common;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "RealTimeChat";
    public string Audience { get; set; } = "RealTimeChat";
    /// <summary>HMAC-SHA256 signing key; must be at least 32 characters.</summary>
    public string Key { get; set; } = string.Empty;
    public int ExpiryMinutes { get; set; } = 60 * 24;
}

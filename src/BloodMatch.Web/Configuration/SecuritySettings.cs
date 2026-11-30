namespace BloodMatch.Web.Configuration;

public sealed class SecuritySettings
{
    public const string SectionName = "Security";

    public TurnstileSettings Turnstile { get; set; } = new();
    public RateLimitSettings RateLimits { get; set; } = new();
    public DataRetentionSettings Retention { get; set; } = new();
}

public sealed class TurnstileSettings
{
    public bool Enabled { get; set; }
    public string SiteKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
}

public sealed class RateLimitSettings
{
    public int AuthMaxAttemptsPerMinute { get; set; } = 10;
    public int RequestCreateMaxPerHour { get; set; } = 10;
    public int HttpRequestsPerMinute { get; set; } = 120;
}

public sealed class DataRetentionSettings
{
    public bool Enabled { get; set; } = true;
    public int ClosedRequestRetentionDays { get; set; } = 30;
    public int PollHours { get; set; } = 6;
}

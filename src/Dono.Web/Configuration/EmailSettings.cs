namespace BloodMatch.Web.Configuration;

public sealed class EmailSettings
{
    public const string SectionName = "Email";

    public string Provider { get; set; } = "Logging";
    public string FromAddress { get; set; } = "no-reply@bloodmatch.local";
    public string FromName { get; set; } = "BloodMatch";
    public string BaseUrl { get; set; } = "http://localhost:5080";

    public SmtpSettings Smtp { get; set; } = new();
    public ResendSettings Resend { get; set; } = new();
    public OutboxWorkerSettings Outbox { get; set; } = new();
}

public sealed class SmtpSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public bool EnableSsl { get; set; } = true;
}

public sealed class ResendSettings
{
    public string ApiKey { get; set; } = string.Empty;
}

public sealed class OutboxWorkerSettings
{
    public int PollIntervalSeconds { get; set; } = 15;
    public int BatchSize { get; set; } = 20;
    public int MaxAttempts { get; set; } = 5;
    public int EscalationIntervalHours { get; set; } = 2;
    public int EscalationPollMinutes { get; set; } = 5;
}

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using BloodMatch.Web.Configuration;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services.Email;

public sealed class CompositeEmailSender(
    IOptions<EmailSettings> options,
    IHttpClientFactory httpClientFactory,
    ILogger<CompositeEmailSender> logger) : IEmailSender
{
    private readonly EmailSettings _settings = options.Value;

    public Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        var provider = _settings.Provider?.Trim().ToLowerInvariant() ?? "logging";

        return provider switch
        {
            "resend" when !string.IsNullOrWhiteSpace(_settings.Resend.ApiKey)
                => SendViaResendAsync(message, cancellationToken),
            "smtp" when !string.IsNullOrWhiteSpace(_settings.Smtp.Host)
                => SendViaSmtpAsync(message, cancellationToken),
            _ => LogFallbackAsync(message)
        };
    }

    private async Task SendViaResendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient("ResendEmail");
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.Resend.ApiKey);
        req.Content = JsonContent.Create(new
        {
            from = $"{_settings.FromName} <{_settings.FromAddress}>",
            to = new[] { message.ToAddress },
            subject = message.Subject,
            text = message.TextBody,
            html = message.HtmlBody
        });

        using var resp = await client.SendAsync(req, cancellationToken);
        if (!resp.IsSuccessStatusCode)
        {
            var body = await resp.Content.ReadAsStringAsync(cancellationToken);
            throw new InvalidOperationException($"Resend API returned {(int)resp.StatusCode}: {body}");
        }
    }

    private async Task SendViaSmtpAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        using var mail = new MailMessage
        {
            From = new MailAddress(_settings.FromAddress, _settings.FromName),
            Subject = message.Subject,
            Body = message.HtmlBody,
            IsBodyHtml = true
        };
        mail.To.Add(message.ToAddress);
        mail.AlternateViews.Add(AlternateView.CreateAlternateViewFromString(message.TextBody, null, "text/plain"));

        using var smtp = new SmtpClient(_settings.Smtp.Host, _settings.Smtp.Port)
        {
            EnableSsl = _settings.Smtp.EnableSsl
        };

        if (!string.IsNullOrWhiteSpace(_settings.Smtp.Username))
        {
            smtp.Credentials = new NetworkCredential(_settings.Smtp.Username, _settings.Smtp.Password);
        }

        await smtp.SendMailAsync(mail, cancellationToken);
    }

    private Task LogFallbackAsync(EmailMessage message)
    {
        logger.LogInformation(
            "Outbox email (Logging provider) -> To: {To} | Subject: {Subject} | Body: {TextBody}",
            message.ToAddress,
            message.Subject,
            message.TextBody);
        return Task.CompletedTask;
    }
}

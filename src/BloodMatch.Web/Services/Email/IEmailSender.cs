namespace BloodMatch.Web.Services.Email;

public sealed record EmailMessage(
    string ToAddress,
    string Subject,
    string TextBody,
    string HtmlBody);

public interface IEmailSender
{
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken = default);
}

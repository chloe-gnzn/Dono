using System.Net;
using System.Text.Json;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Models;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services.Email;

public sealed class NotificationEmailTemplateBuilder(IOptions<EmailSettings> options)
{
    private readonly EmailSettings _settings = options.Value;

    public EmailMessage Build(string recipientEmail, JsonElement payload)
    {
        var template = GetString(payload, "template");
        var baseUrl = (_settings.BaseUrl ?? "http://localhost:5080").TrimEnd('/');

        return template switch
        {
            "donor_match_alert" => BuildDonorMatchAlert(recipientEmail, payload, baseUrl),
            "moderation_approved" => BuildModerationNotice(
                recipientEmail,
                payload,
                baseUrl,
                "Your blood request was approved",
                "Your blood request has been verified by a moderator and compatible local donors are now being notified."),
            "moderation_denied" => BuildModerationNotice(
                recipientEmail,
                payload,
                baseUrl,
                "Update on your blood request",
                "Your blood request was not approved by moderation."),
            "moderation_info_requested" => BuildModerationNotice(
                recipientEmail,
                payload,
                baseUrl,
                "Action needed on your blood request",
                "A moderator requested clarification or a clearer document on your blood request."),
            _ => new EmailMessage(
                recipientEmail,
                "BloodMatch notification",
                "You have a new update in BloodMatch.",
                "<p>You have a new update in BloodMatch.</p>")
        };
    }

    private static EmailMessage BuildDonorMatchAlert(string recipientEmail, JsonElement payload, string baseUrl)
    {
        var bloodType = GetString(payload, "blood_type_needed");
        var component = BloodRequestLabels.FormatComponent(GetString(payload, "component"));
        var hospital = GetString(payload, "hospital_name");
        var city = GetString(payload, "city");
        var urgency = BloodRequestLabels.FormatUrgency(GetString(payload, "urgency"));
        var publicRef = GetString(payload, "public_ref");
        var respondPath = GetString(payload, "respond_path");
        if (string.IsNullOrWhiteSpace(respondPath))
        {
            var reqId = GetString(payload, "request_id");
            respondPath = $"/donor/requests/{reqId}";
        }

        var link = $"{baseUrl}{respondPath}";
        var subject = $"{bloodType} blood needed at {hospital}, {city} (Ref {publicRef})";

        var text =
            $"{bloodType} ({component}) blood needed at {hospital}, {city}. " +
            $"Urgency: {urgency}. Ref {publicRef}.\n\n" +
            $"Respond here: {link}\n\n" +
            "BloodMatch is 100% non-commercial. Never accept or offer payment for blood.";

        var html =
            $"<p><strong>{E(bloodType)} ({E(component)})</strong> blood needed at <strong>{E(hospital)}, {E(city)}</strong>.</p>" +
            $"<p>Urgency: <strong>{E(urgency)}</strong> &middot; Ref: <code>{E(publicRef)}</code></p>" +
            $"<p><a href=\"{E(link)}\">Respond to this request</a></p>" +
            "<p style=\"color:#5C5C5C;font-size:12px;\">BloodMatch is 100% non-commercial. Patient identities stay private.</p>";

        return new EmailMessage(recipientEmail, subject, text, html);
    }

    private static EmailMessage BuildModerationNotice(
        string recipientEmail,
        JsonElement payload,
        string baseUrl,
        string heading,
        string intro)
    {
        var publicRef = GetString(payload, "public_ref");
        var reason = GetString(payload, "reason");
        var reqId = GetString(payload, "request_id");
        var link = $"{baseUrl}/requester/requests/{reqId}";

        var subject = $"{heading} ({publicRef})";
        var reasonLine = string.IsNullOrWhiteSpace(reason) ? string.Empty : $"\nModerator note: {reason}";

        var text = $"{intro}\nRef: {publicRef}{reasonLine}\nView request: {link}";
        var htmlReason = string.IsNullOrWhiteSpace(reason)
            ? string.Empty
            : $"<p><strong>Moderator note:</strong> {E(reason)}</p>";
        var html =
            $"<p>{E(intro)}</p>" +
            $"<p>Ref: <code>{E(publicRef)}</code></p>" +
            htmlReason +
            $"<p><a href=\"{E(link)}\">View your request</a></p>";

        return new EmailMessage(recipientEmail, subject, text, html);
    }

    private static string GetString(JsonElement el, string prop) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var val) && val.ValueKind == JsonValueKind.String
            ? val.GetString() ?? string.Empty
            : string.Empty;

    private static string E(string s) => WebUtility.HtmlEncode(s);
}

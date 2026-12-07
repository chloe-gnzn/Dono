using System.Text.Json.Serialization;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace BloodMatch.Web.Models;

[Table("consent_documents")]
public sealed class ConsentDocumentModel : BaseModel
{
    [PrimaryKey("id", false)]
    public string Id { get; set; } = string.Empty;

    [Column("consent_type")]
    public string ConsentType { get; set; } = string.Empty;

    [Column("version")]
    public string Version { get; set; } = "1.0";

    [Column("title")]
    public string Title { get; set; } = string.Empty;

    [Column("summary")]
    public string Summary { get; set; } = string.Empty;

    [Column("body_markdown")]
    public string BodyMarkdown { get; set; } = string.Empty;

    [Column("is_active")]
    public bool IsActive { get; set; }
}

[Table("consent_records")]
public sealed class ConsentRecordModel : BaseModel
{
    [PrimaryKey("id", false)]
    public string? Id { get; set; }

    [Column("user_id")]
    public string UserId { get; set; } = string.Empty;

    [Column("consent_type")]
    public string ConsentType { get; set; } = string.Empty;

    [Column("version")]
    public string Version { get; set; } = "1.0";

    [Column("accepted_at")]
    public DateTimeOffset? AcceptedAt { get; set; }
}

public sealed record ConsentClause(
    string ConsentType,
    string Version,
    string Title,
    string Summary,
    string BodyText,
    string CheckboxLabel);

public sealed record AcceptedConsentEntry(
    [property: JsonPropertyName("consent_type")] string ConsentType,
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("accepted_at")] DateTimeOffset AcceptedAtUtc);

public sealed record PendingOnboardingConsent(
    UserRole Role,
    DateTimeOffset AcceptedAtUtc,
    IReadOnlyList<AcceptedConsentEntry> Items);

using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using Supabase.Postgrest.Attributes;
using Supabase.Postgrest.Models;

namespace BloodMatch.Web.Models;

public sealed class FulfillmentClaimItem
{
    [JsonPropertyName("match_id")]
    public string MatchId { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("donor_label")]
    public string DonorLabel { get; set; } = string.Empty;

    [JsonPropertyName("donor_id")]
    public string? DonorId { get; set; }

    [JsonPropertyName("notified_at")]
    public DateTimeOffset NotifiedAt { get; set; }

    [JsonPropertyName("responded_at")]
    public DateTimeOffset? RespondedAt { get; set; }

    [JsonPropertyName("donor_marked_donated_at")]
    public DateTimeOffset? DonorMarkedDonatedAt { get; set; }

    [JsonPropertyName("confirmed_at")]
    public DateTimeOffset? ConfirmedAt { get; set; }

    [JsonPropertyName("units_credited")]
    public int UnitsCredited { get; set; } = 1;

    [JsonPropertyName("report_flag")]
    public string? ReportFlag { get; set; }

    [JsonPropertyName("report_reason")]
    public string? ReportReason { get; set; }
}

public sealed class FulfillmentRpcResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }

    [JsonPropertyName("units_fulfilled")]
    public int? UnitsFulfilled { get; set; }

    [JsonPropertyName("units_needed")]
    public int? UnitsNeeded { get; set; }

    [JsonPropertyName("request_status")]
    public string? RequestStatus { get; set; }

    [JsonPropertyName("report_id")]
    public string? ReportId { get; set; }
}

[Table("abuse_reports")]
public sealed class AbuseReportModel : BaseModel
{
    [PrimaryKey("id", false)]
    public string Id { get; set; } = string.Empty;

    [Column("request_id")]
    public string RequestId { get; set; } = string.Empty;

    [Column("match_id")]
    public string? MatchId { get; set; }

    [Column("reporter_id")]
    public string ReporterId { get; set; } = string.Empty;

    [Column("reporter_role")]
    public string ReporterRole { get; set; } = string.Empty;

    [Column("report_type")]
    public string ReportType { get; set; } = "other";

    [Column("reason")]
    public string Reason { get; set; } = string.Empty;

    [Column("status")]
    public string Status { get; set; } = "open";

    [Column("resolved_by")]
    public string? ResolvedBy { get; set; }

    [Column("resolved_at")]
    public DateTimeOffset? ResolvedAt { get; set; }

    [Column("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ModeratorOverrideInput
{
    [Range(0, 20, ErrorMessage = "Units fulfilled must be between 0 and 20.")]
    public int UnitsFulfilled { get; set; }

    [Required]
    public string NewStatus { get; set; } = "fulfilled";

    [Required(ErrorMessage = "Provide a reason for the override.")]
    [StringLength(400, MinimumLength = 5, ErrorMessage = "Reason must be between 5 and 400 characters.")]
    public string Reason { get; set; } = string.Empty;
}

public sealed class ReportIssueInput
{
    [Required]
    public string ReportType { get; set; } = "no_show";

    [Required(ErrorMessage = "Please describe the issue.")]
    [StringLength(500, MinimumLength = 5, ErrorMessage = "Description must be between 5 and 500 characters.")]
    public string Reason { get; set; } = string.Empty;
}

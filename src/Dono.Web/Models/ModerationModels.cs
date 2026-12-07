using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace BloodMatch.Web.Models;

public sealed class ModerationQueueCounts
{
    [JsonPropertyName("pending")]
    public int Pending { get; set; }

    [JsonPropertyName("critical_pending")]
    public int CriticalPending { get; set; }

    [JsonPropertyName("claimed_by_me")]
    public int ClaimedByMe { get; set; }

    [JsonPropertyName("approved_or_matching")]
    public int ApprovedOrMatching { get; set; }
}

public sealed class ModerationQueueItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("public_ref")]
    public string PublicRef { get; set; } = string.Empty;

    [JsonPropertyName("blood_type_needed")]
    public string BloodTypeNeeded { get; set; } = string.Empty;

    [JsonPropertyName("component")]
    public string Component { get; set; } = string.Empty;

    [JsonPropertyName("units_needed")]
    public int UnitsNeeded { get; set; }

    [JsonPropertyName("units_fulfilled")]
    public int UnitsFulfilled { get; set; }

    [JsonPropertyName("hospital_name")]
    public string HospitalName { get; set; } = string.Empty;

    [JsonPropertyName("city")]
    public string City { get; set; } = string.Empty;

    [JsonPropertyName("province")]
    public string Province { get; set; } = string.Empty;

    [JsonPropertyName("urgency")]
    public string Urgency { get; set; } = string.Empty;

    [JsonPropertyName("needed_by")]
    public DateTimeOffset NeededBy { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [JsonPropertyName("requester_name")]
    public string RequesterName { get; set; } = string.Empty;

    [JsonPropertyName("claimed_by")]
    public string? ClaimedBy { get; set; }

    [JsonPropertyName("claimed_by_name")]
    public string? ClaimedByName { get; set; }

    [JsonPropertyName("claim_expires_at")]
    public DateTimeOffset? ClaimExpiresAt { get; set; }

    public bool IsActivelyClaimed =>
        !string.IsNullOrWhiteSpace(ClaimedBy)
        && ClaimExpiresAt is not null
        && ClaimExpiresAt > DateTimeOffset.UtcNow;
}

public sealed class ModerationQueueResponse
{
    [JsonPropertyName("counts")]
    public ModerationQueueCounts Counts { get; set; } = new();

    [JsonPropertyName("items")]
    public List<ModerationQueueItem> Items { get; set; } = [];
}

public sealed class DuplicateCandidate
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("public_ref")]
    public string PublicRef { get; set; } = string.Empty;

    [JsonPropertyName("blood_type_needed")]
    public string BloodTypeNeeded { get; set; } = string.Empty;

    [JsonPropertyName("component")]
    public string Component { get; set; } = string.Empty;

    [JsonPropertyName("hospital_name")]
    public string HospitalName { get; set; } = string.Empty;

    [JsonPropertyName("city")]
    public string City { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }

    [JsonPropertyName("match_reason")]
    public string MatchReason { get; set; } = string.Empty;
}

public sealed class ClaimReviewResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("locked_by_other")]
    public bool LockedByOther { get; set; }

    [JsonPropertyName("claimed_by")]
    public string? ClaimedBy { get; set; }

    [JsonPropertyName("claimed_by_name")]
    public string? ClaimedByName { get; set; }

    [JsonPropertyName("claim_expires_at")]
    public DateTimeOffset? ClaimExpiresAt { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class ModerationDecisionResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("new_status")]
    public string? NewStatus { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

public sealed class ModerationChecklist
{
    public bool HospitalNameMatches { get; set; }
    public bool BloodTypeMatches { get; set; }
    public bool FormIsLegible { get; set; }
    public bool DatesAreValid { get; set; }
    public bool NoDuplicates { get; set; }

    public bool AllChecked =>
        HospitalNameMatches
        && BloodTypeMatches
        && FormIsLegible
        && DatesAreValid
        && NoDuplicates;
}

public sealed record ModeratorReviewBundle(
    BloodRequestModel Request,
    RequestPrivateModel? PrivateInfo,
    UserProfile? RequesterProfile,
    IReadOnlyList<RequestDocumentModel> Documents,
    IReadOnlyList<DuplicateCandidate> Duplicates);

public sealed class ModeratorInviteInput
{
    [Required(ErrorMessage = "Email address is required.")]
    [EmailAddress(ErrorMessage = "Enter a valid email address.")]
    public string Email { get; set; } = string.Empty;

    [StringLength(60)]
    public string? PrcLicenseNo { get; set; }

    [StringLength(120)]
    public string? Institution { get; set; }
}

public sealed class ModeratorSummary
{
    [JsonPropertyName("user_id")]
    public string UserId { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string? Email { get; set; }

    [JsonPropertyName("full_name")]
    public string FullName { get; set; } = string.Empty;

    [JsonPropertyName("role")]
    public string Role { get; set; } = string.Empty;

    [JsonPropertyName("city")]
    public string? City { get; set; }

    [JsonPropertyName("prc_license_no")]
    public string? PrcLicenseNo { get; set; }

    [JsonPropertyName("institution")]
    public string? Institution { get; set; }

    [JsonPropertyName("appointed_at")]
    public DateTimeOffset AppointedAt { get; set; }

    [JsonPropertyName("reviews_count")]
    public int ReviewsCount { get; set; }
}

public sealed class ModeratorInviteItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("email")]
    public string Email { get; set; } = string.Empty;

    [JsonPropertyName("prc_license_no")]
    public string? PrcLicenseNo { get; set; }

    [JsonPropertyName("institution")]
    public string? Institution { get; set; }

    [JsonPropertyName("created_at")]
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class AdminModeratorsListResponse
{
    [JsonPropertyName("moderators")]
    public List<ModeratorSummary> Moderators { get; set; } = [];

    [JsonPropertyName("invites")]
    public List<ModeratorInviteItem> Invites { get; set; } = [];
}

public sealed class ModerationStatsResponse
{
    [JsonPropertyName("by_status")]
    public Dictionary<string, int> ByStatus { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    [JsonPropertyName("total_reviews")]
    public int TotalReviews { get; set; }

    [JsonPropertyName("average_review_minutes")]
    public double? AverageReviewMinutes { get; set; }
}

public sealed class AdminMutationResult
{
    [JsonPropertyName("ok")]
    public bool Ok { get; set; }

    [JsonPropertyName("outcome")]
    public string? Outcome { get; set; }

    [JsonPropertyName("error")]
    public string? Error { get; set; }
}

using System.Text.Json.Serialization;

namespace BloodMatch.Web.Models;

public sealed class RequesterRequestStats
{
    [JsonPropertyName("donors_notified_count")]
    public int DonorsNotifiedCount { get; set; }

    [JsonPropertyName("donors_accepted_count")]
    public int DonorsAcceptedCount { get; set; }

    [JsonPropertyName("pending_confirmation_count")]
    public int PendingConfirmationCount { get; set; }

    [JsonPropertyName("latest_decision")]
    public string? LatestDecision { get; set; }

    [JsonPropertyName("latest_reason")]
    public string? LatestReason { get; set; }

    [JsonPropertyName("latest_reviewed_at")]
    public DateTimeOffset? LatestReviewedAt { get; set; }
}

public sealed record BloodRequestDetailBundle(
    BloodRequestModel Request,
    RequestPrivateModel? PrivateInfo,
    IReadOnlyList<RequestDocumentModel> Documents,
    RequesterRequestStats Stats);

public sealed record RequestActionResult(
    bool Succeeded,
    string? ErrorMessage = null);

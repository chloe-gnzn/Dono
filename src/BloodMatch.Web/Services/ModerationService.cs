using System.Text.Json;
using BloodMatch.Web.Models;
using static Supabase.Postgrest.Constants;

namespace BloodMatch.Web.Services;

public sealed class ModerationService(
    Supabase.Client supabase,
    ILogger<ModerationService> logger)
{
    public string? CurrentUserId => supabase.Auth.CurrentUser?.Id;

    public async Task<(ModerationQueueResponse? Queue, string? Error)> GetQueueAsync(
        string? bloodType = null,
        string? city = null,
        string? urgency = null,
        string scope = "pending")
    {
        try
        {
            var resp = await supabase.Rpc("get_moderation_queue", new
            {
                p_blood_type = string.IsNullOrWhiteSpace(bloodType) ? null : bloodType,
                p_city = string.IsNullOrWhiteSpace(city) ? null : city,
                p_urgency = string.IsNullOrWhiteSpace(urgency) ? null : urgency,
                p_scope = scope
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (new ModerationQueueResponse(), null);
            }

            var parsed = JsonSerializer.Deserialize<ModerationQueueResponse>(resp.Content);
            return (parsed ?? new ModerationQueueResponse(), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load moderation queue.");
            return (null, "Unable to load the moderation review queue. Ensure Phase 4 migrations are applied.");
        }
    }

    public async Task<(ModeratorReviewBundle? Bundle, string? Error)> GetReviewDetailAsync(string requestId)
    {
        try
        {
            var request = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (request is null)
            {
                return (null, "Blood request not found.");
            }

            RequestPrivateModel? privateInfo = null;
            try
            {
                privateInfo = await supabase
                    .From<RequestPrivateModel>()
                    .Filter("request_id", Operator.Equals, requestId)
                    .Single();
            }
            catch (Exception ex)
            {
                logger.LogDebug(ex, "Could not load request_private for {RequestId}.", requestId);
            }

            UserProfile? requester = null;
            if (!string.IsNullOrWhiteSpace(request.RequesterId))
            {
                try
                {
                    requester = await supabase
                        .From<UserProfile>()
                        .Filter("id", Operator.Equals, request.RequesterId)
                        .Single();
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Could not load requester profile {RequesterId}.", request.RequesterId);
                }
            }

            var docsResp = await supabase
                .From<RequestDocumentModel>()
                .Filter("request_id", Operator.Equals, requestId)
                .Order("uploaded_at", Ordering.Descending)
                .Get();

            var duplicates = await FindDuplicatesAsync(requestId);

            return (new ModeratorReviewBundle(request, privateInfo, requester, docsResp.Models, duplicates), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load review detail for {RequestId}.", requestId);
            return (null, "Unable to load request review details right now.");
        }
    }

    public async Task<IReadOnlyList<DuplicateCandidate>> FindDuplicatesAsync(string requestId)
    {
        try
        {
            var resp = await supabase.Rpc("find_potential_duplicate_requests", new { p_request_id = requestId });
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return [];
            }

            var parsed = JsonSerializer.Deserialize<List<DuplicateCandidate>>(resp.Content);
            return parsed ?? [];
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Duplicate detection RPC failed for {RequestId}.", requestId);
            return [];
        }
    }

    public async Task<ClaimReviewResult> ClaimForReviewAsync(string requestId, int leaseMinutes = 15)
    {
        try
        {
            var resp = await supabase.Rpc("claim_request_for_review", new
            {
                p_request_id = requestId,
                p_lease_minutes = leaseMinutes
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new ClaimReviewResult { Ok = false, Error = "Empty response from claim RPC." };
            }

            return JsonSerializer.Deserialize<ClaimReviewResult>(resp.Content)
                ?? new ClaimReviewResult { Ok = false, Error = "Unable to parse claim status." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to claim request {RequestId}.", requestId);
            return new ClaimReviewResult { Ok = false, Error = "Unable to lock this request for review." };
        }
    }

    public async Task<bool> ReleaseClaimAsync(string requestId)
    {
        try
        {
            var resp = await supabase.Rpc("release_request_claim", new { p_request_id = requestId });
            return string.Equals(resp.Content?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Failed to release claim for {RequestId}.", requestId);
            return false;
        }
    }

    public async Task<ModerationDecisionResult> SubmitDecisionAsync(
        string requestId,
        string decision,
        string? reason,
        ModerationChecklist checklist)
    {
        try
        {
            var resp = await supabase.Rpc("submit_moderation_decision", new
            {
                p_request_id = requestId,
                p_decision = decision,
                p_reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim(),
                p_checklist = new
                {
                    hospital_name_matches = checklist.HospitalNameMatches,
                    blood_type_matches = checklist.BloodTypeMatches,
                    form_is_legible = checklist.FormIsLegible,
                    dates_are_valid = checklist.DatesAreValid,
                    no_duplicates = checklist.NoDuplicates
                }
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new ModerationDecisionResult { Ok = false, Error = "No response from moderation function." };
            }

            return JsonSerializer.Deserialize<ModerationDecisionResult>(resp.Content)
                ?? new ModerationDecisionResult { Ok = false, Error = "Unable to read moderation response." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Moderation decision {Decision} failed for {RequestId}.", decision, requestId);
            return new ModerationDecisionResult { Ok = false, Error = ex.Message };
        }
    }

    public async Task<IReadOnlyList<FulfillmentClaimItem>> GetFulfillmentClaimsAsync(string requestId)
    {
        try
        {
            var resp = await supabase.Rpc("get_request_fulfillment_claims", new { p_request_id = requestId });
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return [];
            }

            return JsonSerializer.Deserialize<List<FulfillmentClaimItem>>(resp.Content) ?? [];
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load fulfillment claims for request {RequestId}.", requestId);
            return [];
        }
    }

    public async Task<IReadOnlyList<AbuseReportModel>> GetAbuseReportsForRequestAsync(string requestId)
    {
        try
        {
            var resp = await supabase
                .From<AbuseReportModel>()
                .Filter("request_id", Operator.Equals, requestId)
                .Order("created_at", Ordering.Descending)
                .Get();

            return resp.Models;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Could not load abuse reports for {RequestId}.", requestId);
            return [];
        }
    }

    public async Task<FulfillmentRpcResult> ConfirmFulfillmentAsync(string matchId, int units = 1)
    {
        try
        {
            var resp = await supabase.Rpc("confirm_donor_fulfillment", new
            {
                p_match_id = matchId,
                p_units = units
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new FulfillmentRpcResult { Ok = false, Error = "Empty response from server." };
            }

            return JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content)
                ?? new FulfillmentRpcResult { Ok = false, Error = "Unable to parse confirmation result." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Moderator confirmation failed for match {MatchId}.", matchId);
            return new FulfillmentRpcResult { Ok = false, Error = ex.Message };
        }
    }

    public async Task<FulfillmentRpcResult> OverrideFulfillmentAsync(
        string requestId,
        int unitsFulfilled,
        string newStatus,
        string reason)
    {
        try
        {
            var resp = await supabase.Rpc("moderator_override_fulfillment", new
            {
                p_request_id = requestId,
                p_units_fulfilled = unitsFulfilled,
                p_new_status = newStatus,
                p_reason = reason.Trim()
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new FulfillmentRpcResult { Ok = false, Error = "Empty response from server." };
            }

            return JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content)
                ?? new FulfillmentRpcResult { Ok = false, Error = "Unable to parse override result." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Moderator fulfillment override failed for {RequestId}.", requestId);
            return new FulfillmentRpcResult { Ok = false, Error = ex.Message };
        }
    }

    public async Task<FulfillmentRpcResult> ReportIssueAsync(
        string requestId,
        string? matchId,
        string reportType,
        string reason)
    {
        try
        {
            var resp = await supabase.Rpc("report_match_issue", new
            {
                p_request_id = requestId,
                p_match_id = string.IsNullOrWhiteSpace(matchId) ? null : matchId,
                p_report_type = reportType,
                p_reason = reason.Trim()
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new FulfillmentRpcResult { Ok = false, Error = "Empty response from server." };
            }

            return JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content)
                ?? new FulfillmentRpcResult { Ok = false, Error = "Unable to parse report response." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to report issue for {RequestId}.", requestId);
            return new FulfillmentRpcResult { Ok = false, Error = ex.Message };
        }
    }

    public async Task<bool> ResolveAbuseReportAsync(string reportId, string status)
    {
        try
        {
            var report = await supabase
                .From<AbuseReportModel>()
                .Filter("id", Operator.Equals, reportId)
                .Single();

            if (report is null)
            {
                return false;
            }

            report.Status = status;
            report.ResolvedBy = CurrentUserId;
            report.ResolvedAt = DateTimeOffset.UtcNow;
            await report.Update<AbuseReportModel>();
            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to resolve abuse report {ReportId}.", reportId);
            return false;
        }
    }
}

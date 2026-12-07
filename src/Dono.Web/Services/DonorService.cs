using System.Text.Json;
using System.Text.Json.Serialization;
using BloodMatch.Web.Models;
using static Supabase.Postgrest.Constants;

namespace BloodMatch.Web.Services;

public sealed class DonorService(
    Supabase.Client supabase,
    ILogger<DonorService> logger)
{
    private sealed class MatchRespondRpcResult
    {
        [JsonPropertyName("ok")]
        public bool Ok { get; set; }

        [JsonPropertyName("match_status")]
        public string? MatchStatus { get; set; }

        [JsonPropertyName("error")]
        public string? Error { get; set; }
    }
    public async Task<(DonorProfileModel? Profile, string? Error)> GetMyProfileAsync()
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return (null, "Please log in again.");
        }

        try
        {
            var profile = await supabase
                .From<DonorProfileModel>()
                .Filter("user_id", Operator.Equals, userId)
                .Single();

            return (profile, null);
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Donor profile not loaded (may not exist yet) for {UserId}.", userId);
            return (null, null);
        }
    }

    public async Task<DonorActionResult> SaveProfileAsync(DonorProfileFormInput input)
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new DonorActionResult(false, ErrorMessage: "Please log in again before saving your donor profile.");
        }

        if (!input.HospitalDisclaimerAccepted)
        {
            return new DonorActionResult(
                false,
                ErrorMessage: "Please acknowledge that the hospital blood bank makes the final eligibility decision.");
        }

        var dob = DateOnly.FromDateTime(input.DateOfBirthLocal);
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (dob >= today)
        {
            return new DonorActionResult(false, ErrorMessage: "Date of birth must be in the past.");
        }

        DateOnly? lastDonation = input.LastDonationDateLocal is null
            ? null
            : DateOnly.FromDateTime(input.LastDonationDateLocal.Value);

        if (lastDonation is not null && lastDonation > today)
        {
            return new DonorActionResult(false, ErrorMessage: "Last donation date cannot be in the future.");
        }

        var rh = input.BloodType.EndsWith('-') ? "-" : "+";
        var answers = new Dictionary<string, bool>
        {
            ["weight_ok"] = input.WeightOk,
            ["feeling_well_today"] = input.FeelingWellToday,
            ["no_recent_tattoo_or_surgery"] = input.NoRecentTattooOrSurgery,
            ["no_disqualifying_condition"] = input.NoDisqualifyingCondition,
            ["hospital_disclaimer_accepted"] = input.HospitalDisclaimerAccepted
        };

        try
        {
            var existing = await supabase
                .From<DonorProfileModel>()
                .Filter("user_id", Operator.Equals, userId)
                .Single();

            if (existing is null)
            {
                var created = new DonorProfileModel
                {
                    UserId = userId,
                    BloodType = input.BloodType,
                    Rh = rh,
                    DateOfBirth = dob,
                    LastDonationDate = lastDonation,
                    WeightOk = input.WeightOk,
                    MedicalDeclaration = input.PassesScreening,
                    IsAvailable = input.IsAvailable,
                    PreferredProvince = input.PreferredProvince.Trim(),
                    PreferredCity = input.PreferredCity.Trim(),
                    SearchRadiusKm = input.SearchRadiusKm,
                    ScreeningAnswers = answers,
                    ScreeningUpdatedAt = DateTimeOffset.UtcNow
                };

                var resp = await supabase.From<DonorProfileModel>().Insert(created);
                return new DonorActionResult(true, Profile: resp.Models.FirstOrDefault() ?? created);
            }

            existing.BloodType = input.BloodType;
            existing.Rh = rh;
            existing.DateOfBirth = dob;
            existing.LastDonationDate = lastDonation;
            existing.WeightOk = input.WeightOk;
            existing.MedicalDeclaration = input.PassesScreening;
            existing.IsAvailable = input.IsAvailable;
            existing.PreferredProvince = input.PreferredProvince.Trim();
            existing.PreferredCity = input.PreferredCity.Trim();
            existing.SearchRadiusKm = input.SearchRadiusKm;
            existing.ScreeningAnswers = answers;
            existing.ScreeningUpdatedAt = DateTimeOffset.UtcNow;

            await existing.Update<DonorProfileModel>();
            return new DonorActionResult(true, Profile: existing);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to save donor profile for {UserId}.", userId);
            return new DonorActionResult(false, ErrorMessage: "Unable to save your donor profile right now. Please try again.");
        }
    }

    public async Task<DonorActionResult> SetAvailabilityAsync(bool isAvailable)
    {
        var (profile, _) = await GetMyProfileAsync();
        if (profile is null)
        {
            return new DonorActionResult(false, ErrorMessage: "Complete your donor profile first.");
        }

        try
        {
            profile.IsAvailable = isAvailable;
            await profile.Update<DonorProfileModel>();
            return new DonorActionResult(true, Profile: profile);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to toggle availability for {UserId}.", profile.UserId);
            return new DonorActionResult(false, ErrorMessage: "Could not update availability right now.");
        }
    }

    public async Task<(IReadOnlyList<DonorMatchedRequestViewModel> Matches, string? Error)> GetMatchedRequestsAsync()
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ([], "Please log in again.");
        }

        try
        {
            var resp = await supabase
                .From<DonorMatchedRequestViewModel>()
                .Filter("donor_id", Operator.Equals, userId)
                .Order("notified_at", Ordering.Descending)
                .Get();

            return (resp.Models, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load donor_matched_requests_view for {UserId}.", userId);
            return ([], "Unable to load your matched requests feed right now.");
        }
    }

    public async Task<(DonorMatchedRequestViewModel? Match, string? Error)> GetMatchedRequestDetailAsync(string requestId)
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return (null, "Please log in again.");
        }

        try
        {
            var item = await supabase
                .From<DonorMatchedRequestViewModel>()
                .Filter("donor_id", Operator.Equals, userId)
                .Filter("request_id", Operator.Equals, requestId)
                .Single();

            return item is null
                ? (null, "Matched blood request not found for your account.")
                : (item, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load matched request detail {RequestId} for {UserId}.", requestId, userId);
            return (null, "Unable to load matched request details right now.");
        }
    }

    public async Task<(bool Succeeded, string? Error)> RespondToMatchAsync(string requestId, bool accept)
    {
        try
        {
            var resp = await supabase.Rpc("respond_to_donor_match", new
            {
                p_request_id = requestId,
                p_accept = accept
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (false, "Empty response from server.");
            }

            var parsed = JsonSerializer.Deserialize<MatchRespondRpcResult>(resp.Content);
            if (parsed is null || !parsed.Ok)
            {
                return (false, parsed?.Error ?? "Could not record your response.");
            }

            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to respond to match {RequestId}.", requestId);
            return (false, "Unable to save your response right now.");
        }
    }

    public async Task<(bool Succeeded, string? Error)> MarkDonatedAsync(string requestId)
    {
        try
        {
            var resp = await supabase.Rpc("donor_mark_donated", new { p_request_id = requestId });
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (false, "Empty response from server.");
            }

            var parsed = JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content);
            return parsed is { Ok: true }
                ? (true, null)
                : (false, parsed?.Error ?? "Could not mark donation as completed.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to mark donation for request {RequestId}.", requestId);
            return (false, "Unable to record donation right now.");
        }
    }

    public async Task<(bool Succeeded, string? Error)> ReportFakeRequestAsync(string requestId, string reason)
    {
        try
        {
            var resp = await supabase.Rpc("report_match_issue", new
            {
                p_request_id = requestId,
                p_match_id = (string?)null,
                p_report_type = "fake_request",
                p_reason = reason.Trim()
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (false, "Empty response from server.");
            }

            var parsed = JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content);
            return parsed is { Ok: true }
                ? (true, null)
                : (false, parsed?.Error ?? "Could not submit report.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to submit fake request report for {RequestId}.", requestId);
            return (false, "Unable to submit report right now.");
        }
    }
}

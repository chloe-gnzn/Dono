using System.Security.Cryptography;
using System.Text.Json;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Models;
using BloodMatch.Web.Services.Security;
using Microsoft.Extensions.Options;
using static Supabase.Postgrest.Constants;

namespace BloodMatch.Web.Services;

public sealed class BloodRequestService(
    Supabase.Client supabase,
    DocumentService documentService,
    AppRateLimiter rateLimiter,
    IOptions<SecuritySettings> securityOptions,
    ILogger<BloodRequestService> logger)
{
    public const int MaxOpenRequestsPerUser = 3;

    private static readonly char[] RefAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789".ToCharArray();
    private readonly SecuritySettings _security = securityOptions.Value;

    public async Task<(IReadOnlyList<BloodRequestModel> Requests, string? Error)> GetMyRequestsAsync()
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return ([], "Your session could not be verified. Please log in again.");
        }

        try
        {
            var response = await supabase
                .From<BloodRequestModel>()
                .Filter("requester_id", Operator.Equals, userId)
                .Order("created_at", Ordering.Descending)
                .Get();

            return (response.Models, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load blood_requests for requester {UserId}.", userId);
            return ([], "Unable to load your blood requests right now. Please try again.");
        }
    }

    public async Task<int> GetOpenRequestCountAsync()
    {
        var (requests, error) = await GetMyRequestsAsync();
        if (error is not null)
        {
            return 0;
        }

        return requests.Count(r => BloodRequestLabels.IsOpenStatus(r.ToRequestStatus()));
    }

    public async Task<(BloodRequestDetailBundle? Bundle, string? Error)> GetRequestDetailAsync(string requestId)
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return (null, "Please log in again.");
        }

        try
        {
            var request = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Filter("requester_id", Operator.Equals, userId)
                .Single();

            if (request is null)
            {
                return (null, "Request not found or you do not have access to view it.");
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
                logger.LogDebug(ex, "No request_private row found for request {RequestId}.", requestId);
            }

            var docsResp = await supabase
                .From<RequestDocumentModel>()
                .Filter("request_id", Operator.Equals, requestId)
                .Order("uploaded_at", Ordering.Descending)
                .Get();

            var stats = await LoadStatsAsync(requestId);

            return (new BloodRequestDetailBundle(request, privateInfo, docsResp.Models, stats), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load detail for request {RequestId}.", requestId);
            return (null, "Unable to load request details right now.");
        }
    }

    public async Task<IReadOnlyList<PhLocationModel>> GetLocationsAsync()
    {
        try
        {
            var response = await supabase
                .From<PhLocationModel>()
                .Filter("is_active", Operator.Equals, "true")
                .Order("province", Ordering.Ascending)
                .Order("city", Ordering.Ascending)
                .Get();

            if (response.Models.Count > 0)
            {
                return response.Models;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load ph_locations; using built-in fallback list.");
        }

        return BloodRequestLabels.FallbackLocations
            .Select((loc, i) => new PhLocationModel
            {
                Id = i + 1,
                Province = loc.Province,
                City = loc.City,
                IsActive = true
            })
            .ToList();
    }

    public async Task<CreateRequestResult> CreateRequestAsync(
        BloodRequestFormInput input,
        string? fileName,
        byte[]? documentBytes,
        bool submitForVerification)
    {
        var userId = supabase.Auth.CurrentUser?.Id;
        if (string.IsNullOrWhiteSpace(userId))
        {
            return new CreateRequestResult(false, ErrorMessage: "Please log in again before submitting a request.");
        }

        var maxPerHour = Math.Max(1, _security.RateLimits.RequestCreateMaxPerHour);
        if (!rateLimiter.TryConsume($"req:create:{userId}", maxPerHour, TimeSpan.FromHours(1), out var retryAfter))
        {
            return new CreateRequestResult(
                false,
                ErrorMessage: $"Request creation limit reached for this hour. Try again in {Math.Max(1, (int)Math.Ceiling(retryAfter.TotalMinutes))} minute(s).");
        }

        if (submitForVerification && (documentBytes is null || documentBytes.Length == 0 || string.IsNullOrWhiteSpace(fileName)))
        {
            return new CreateRequestResult(false, ErrorMessage: "Please upload a photo or PDF of the hospital blood request form.");
        }

        var (existing, loadErr) = await GetMyRequestsAsync();
        if (loadErr is null)
        {
            var openCount = existing.Count(r => BloodRequestLabels.IsOpenStatus(r.ToRequestStatus()));
            if (openCount >= MaxOpenRequestsPerUser)
            {
                return new CreateRequestResult(
                    false,
                    ErrorMessage: $"You already have {openCount} open requests (maximum {MaxOpenRequestsPerUser}). Close or fulfill an existing request before creating another.");
            }
        }

        if (documentBytes is not null && documentBytes.Length > 0 && !string.IsNullOrWhiteSpace(fileName))
        {
            var validation = DocumentService.ValidateDocument(documentBytes, fileName);
            if (!validation.IsValid)
            {
                return new CreateRequestResult(false, ErrorMessage: validation.ErrorMessage);
            }
        }

        var targetStatus = submitForVerification ? "pending_verification" : "draft";
        var publicRef = GeneratePublicRef();
        var neededByUtc = DateTime.SpecifyKind(input.NeededByLocal, DateTimeKind.Local).ToUniversalTime();

        BloodRequestModel? createdRequest = null;

        try
        {
            var reqModel = new BloodRequestModel
            {
                PublicRef = publicRef,
                RequesterId = userId,
                BloodTypeNeeded = input.BloodTypeNeeded,
                Component = input.Component,
                UnitsNeeded = input.UnitsNeeded,
                UnitsFulfilled = 0,
                HospitalName = input.HospitalName.Trim(),
                City = input.City.Trim(),
                Province = input.Province.Trim(),
                Urgency = input.Urgency,
                NeededBy = neededByUtc,
                Status = targetStatus
            };

            var reqResp = await supabase.From<BloodRequestModel>().Insert(reqModel);
            createdRequest = reqResp.Models.FirstOrDefault();

            if (createdRequest is null || string.IsNullOrWhiteSpace(createdRequest.Id))
            {
                return new CreateRequestResult(false, ErrorMessage: "Request record was not returned by the database.");
            }

            var privateModel = new RequestPrivateModel
            {
                RequestId = createdRequest.Id,
                PatientName = input.PatientName.Trim(),
                PatientRelationship = input.PatientRelationship.Trim(),
                WardRoom = string.IsNullOrWhiteSpace(input.WardRoom) ? null : input.WardRoom.Trim(),
                ContactNumber = input.ContactNumber.Trim(),
                Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim()
            };

            await supabase.From<RequestPrivateModel>().Insert(privateModel);

            if (documentBytes is not null && documentBytes.Length > 0 && !string.IsNullOrWhiteSpace(fileName))
            {
                var uploadResult = await documentService.UploadAsync(createdRequest.Id, fileName, documentBytes);
                if (!uploadResult.Succeeded)
                {
                    await CleanupFailedRequestAsync(createdRequest.Id);
                    return new CreateRequestResult(false, ErrorMessage: uploadResult.ErrorMessage ?? "Document upload failed.");
                }
            }

            return new CreateRequestResult(true, Request: createdRequest);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to create blood request for user {UserId}.", userId);
            if (!string.IsNullOrWhiteSpace(createdRequest?.Id))
            {
                await CleanupFailedRequestAsync(createdRequest.Id);
            }

            var msg = ex.Message.Contains("Open request limit", StringComparison.OrdinalIgnoreCase)
                ? $"Maximum {MaxOpenRequestsPerUser} open requests per user reached."
                : "Unable to save your blood request right now. Please check your entries and try again.";

            return new CreateRequestResult(false, ErrorMessage: msg);
        }
    }

    public async Task<RequestActionResult> UpdatePendingRequestAsync(string requestId, BloodRequestFormInput input)
    {
        try
        {
            var existing = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (existing is null)
            {
                return new RequestActionResult(false, "Request not found.");
            }

            var status = existing.ToRequestStatus();
            if (status is not (RequestStatus.Draft or RequestStatus.PendingVerification))
            {
                return new RequestActionResult(false, "Only draft or pending verification requests can be edited.");
            }

            existing.BloodTypeNeeded = input.BloodTypeNeeded;
            existing.Component = input.Component;
            existing.UnitsNeeded = input.UnitsNeeded;
            existing.Urgency = input.Urgency;
            existing.NeededBy = DateTime.SpecifyKind(input.NeededByLocal, DateTimeKind.Local).ToUniversalTime();
            existing.HospitalName = input.HospitalName.Trim();
            existing.City = input.City.Trim();
            existing.Province = input.Province.Trim();

            await existing.Update<BloodRequestModel>();

            var privateRow = await supabase
                .From<RequestPrivateModel>()
                .Filter("request_id", Operator.Equals, requestId)
                .Single();

            if (privateRow is not null)
            {
                privateRow.PatientName = input.PatientName.Trim();
                privateRow.PatientRelationship = input.PatientRelationship.Trim();
                privateRow.WardRoom = string.IsNullOrWhiteSpace(input.WardRoom) ? null : input.WardRoom.Trim();
                privateRow.ContactNumber = input.ContactNumber.Trim();
                privateRow.Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
                await privateRow.Update<RequestPrivateModel>();
            }
            else
            {
                await supabase.From<RequestPrivateModel>().Insert(new RequestPrivateModel
                {
                    RequestId = requestId,
                    PatientName = input.PatientName.Trim(),
                    PatientRelationship = input.PatientRelationship.Trim(),
                    WardRoom = string.IsNullOrWhiteSpace(input.WardRoom) ? null : input.WardRoom.Trim(),
                    ContactNumber = input.ContactNumber.Trim(),
                    Notes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim()
                });
            }

            return new RequestActionResult(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to update request {RequestId}.", requestId);
            return new RequestActionResult(false, "Could not update request details right now.");
        }
    }

    public async Task<RequestActionResult> SubmitDraftAsync(string requestId)
    {
        try
        {
            var docsResp = await supabase
                .From<RequestDocumentModel>()
                .Filter("request_id", Operator.Equals, requestId)
                .Get();

            if (docsResp.Models.Count == 0)
            {
                return new RequestActionResult(false, "Upload a hospital blood request form before submitting for verification.");
            }

            var existing = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (existing is null || existing.ToRequestStatus() != RequestStatus.Draft)
            {
                return new RequestActionResult(false, "Only draft requests can be submitted.");
            }

            existing.Status = "pending_verification";
            await existing.Update<BloodRequestModel>();
            return new RequestActionResult(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to submit draft request {RequestId}.", requestId);
            return new RequestActionResult(false, "Unable to submit draft right now.");
        }
    }

    public async Task<RequestActionResult> CancelRequestAsync(string requestId)
    {
        try
        {
            var existing = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (existing is null)
            {
                return new RequestActionResult(false, "Request not found.");
            }

            if (existing.ToRequestStatus() is not (RequestStatus.Draft or RequestStatus.PendingVerification))
            {
                return new RequestActionResult(false, "Requests can only be cancelled while draft or pending verification.");
            }

            existing.Status = "cancelled";
            await existing.Update<BloodRequestModel>();
            return new RequestActionResult(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to cancel request {RequestId}.", requestId);
            return new RequestActionResult(false, "Unable to cancel this request right now.");
        }
    }

    public async Task<RequestActionResult> MarkFulfilledAsync(string requestId)
    {
        try
        {
            var existing = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (existing is null)
            {
                return new RequestActionResult(false, "Request not found.");
            }

            if (existing.ToRequestStatus() is not (RequestStatus.Approved or RequestStatus.Matching))
            {
                return new RequestActionResult(false, "Only approved or matching requests can be marked fulfilled.");
            }

            existing.UnitsFulfilled = existing.UnitsNeeded;
            existing.Status = "fulfilled";
            await existing.Update<BloodRequestModel>();
            return new RequestActionResult(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to mark request {RequestId} fulfilled.", requestId);
            return new RequestActionResult(false, "Unable to mark request fulfilled right now.");
        }
    }

    public async Task<RequestActionResult> RequestAdditionalUnitsAsync(string requestId, int additionalUnits)
    {
        if (additionalUnits is < 1 or > 10)
        {
            return new RequestActionResult(false, "Specify between 1 and 10 additional units.");
        }

        try
        {
            var existing = await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Single();

            if (existing is null)
            {
                return new RequestActionResult(false, "Request not found.");
            }

            var status = existing.ToRequestStatus();
            if (status is not (RequestStatus.Approved or RequestStatus.Matching or RequestStatus.Fulfilled))
            {
                return new RequestActionResult(false, "Additional units can only be requested on approved, matching, or fulfilled requests.");
            }

            var newTotal = existing.UnitsNeeded + additionalUnits;
            if (newTotal > 20)
            {
                return new RequestActionResult(false, "Total units per request cannot exceed 20.");
            }

            existing.UnitsNeeded = newTotal;
            if (status == RequestStatus.Fulfilled)
            {
                existing.Status = "matching";
            }

            await existing.Update<BloodRequestModel>();
            return new RequestActionResult(true);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to add units to request {RequestId}.", requestId);
            return new RequestActionResult(false, "Unable to update units needed right now.");
        }
    }

    public static string GeneratePublicRef()
    {
        Span<byte> randomBytes = stackalloc byte[4];
        RandomNumberGenerator.Fill(randomBytes);

        Span<char> code = stackalloc char[4];
        for (var i = 0; i < 4; i++)
        {
            code[i] = RefAlphabet[randomBytes[i] % RefAlphabet.Length];
        }

        return $"BR-{DateTime.UtcNow.Year}-{new string(code)}";
    }

    private async Task<RequesterRequestStats> LoadStatsAsync(string requestId)
    {
        try
        {
            var response = await supabase.Rpc("get_requester_request_stats", new { p_request_id = requestId });
            if (!string.IsNullOrWhiteSpace(response.Content))
            {
                var parsed = JsonSerializer.Deserialize<RequesterRequestStats>(response.Content);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "get_requester_request_stats RPC unavailable for {RequestId}; defaulting counts to 0.", requestId);
        }

        return new RequesterRequestStats();
    }

    private async Task CleanupFailedRequestAsync(string requestId)
    {
        try
        {
            await supabase
                .From<BloodRequestModel>()
                .Filter("id", Operator.Equals, requestId)
                .Delete();
        }
        catch
        {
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
            logger.LogDebug(ex, "Could not load fulfillment claims for {RequestId}.", requestId);
            return [];
        }
    }

    public async Task<RequestActionResult> ConfirmFulfillmentAsync(string matchId, int units = 1)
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
                return new RequestActionResult(false, "Empty response from server.");
            }

            var parsed = JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content);
            return parsed is { Ok: true }
                ? new RequestActionResult(true)
                : new RequestActionResult(false, parsed?.Error ?? "Could not confirm donation.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to confirm donor fulfillment for match {MatchId}.", matchId);
            return new RequestActionResult(false, "Unable to confirm donation right now.");
        }
    }

    public async Task<RequestActionResult> ReportNoShowAsync(string requestId, string matchId, string reason)
    {
        try
        {
            var resp = await supabase.Rpc("report_match_issue", new
            {
                p_request_id = requestId,
                p_match_id = matchId,
                p_report_type = "no_show",
                p_reason = reason.Trim()
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new RequestActionResult(false, "Empty response from server.");
            }

            var parsed = JsonSerializer.Deserialize<FulfillmentRpcResult>(resp.Content);
            return parsed is { Ok: true }
                ? new RequestActionResult(true)
                : new RequestActionResult(false, parsed?.Error ?? "Could not report donor no-show.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to report no-show for match {MatchId}.", matchId);
            return new RequestActionResult(false, "Unable to submit report right now.");
        }
    }
}

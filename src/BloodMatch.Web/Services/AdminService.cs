using System.Text.Json;
using BloodMatch.Web.Models;

namespace BloodMatch.Web.Services;

public sealed class AdminService(
    Supabase.Client supabase,
    ILogger<AdminService> logger)
{
    public string? CurrentUserId => supabase.Auth.CurrentUser?.Id;

    public async Task<(AdminModeratorsListResponse? Data, string? Error)> GetModeratorsAsync()
    {
        try
        {
            var resp = await supabase.Rpc("admin_list_moderators", null);
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (new AdminModeratorsListResponse(), null);
            }

            var parsed = JsonSerializer.Deserialize<AdminModeratorsListResponse>(resp.Content);
            return (parsed ?? new AdminModeratorsListResponse(), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load moderators list.");
            return (null, "Unable to load moderators. Ensure Phase 4 admin migration is applied.");
        }
    }

    public async Task<(ModerationStatsResponse? Stats, string? Error)> GetModerationStatsAsync()
    {
        try
        {
            var resp = await supabase.Rpc("admin_get_moderation_stats", null);
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (new ModerationStatsResponse(), null);
            }

            var parsed = JsonSerializer.Deserialize<ModerationStatsResponse>(resp.Content);
            return (parsed ?? new ModerationStatsResponse(), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load moderation stats.");
            return (null, "Unable to load moderation statistics.");
        }
    }

    public async Task<AdminMutationResult> PromoteOrInviteAsync(ModeratorInviteInput input)
    {
        try
        {
            var resp = await supabase.Rpc("admin_promote_or_invite_moderator", new
            {
                p_email = input.Email.Trim(),
                p_prc_license_no = string.IsNullOrWhiteSpace(input.PrcLicenseNo) ? null : input.PrcLicenseNo.Trim(),
                p_institution = string.IsNullOrWhiteSpace(input.Institution) ? null : input.Institution.Trim()
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new AdminMutationResult { Ok = false, Error = "Empty response from server." };
            }

            return JsonSerializer.Deserialize<AdminMutationResult>(resp.Content)
                ?? new AdminMutationResult { Ok = false, Error = "Unable to parse response." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Promote/invite moderator failed for {Email}.", input.Email);
            return new AdminMutationResult { Ok = false, Error = "Unable to invite or promote moderator right now." };
        }
    }

    public async Task<AdminMutationResult> RevokeModeratorAsync(string userId)
    {
        try
        {
            var resp = await supabase.Rpc("admin_revoke_moderator", new { p_user_id = userId });
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return new AdminMutationResult { Ok = false, Error = "Empty response from server." };
            }

            return JsonSerializer.Deserialize<AdminMutationResult>(resp.Content)
                ?? new AdminMutationResult { Ok = false, Error = "Unable to parse response." };
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Revoke moderator failed for {UserId}.", userId);
            return new AdminMutationResult { Ok = false, Error = "Unable to revoke moderator access right now." };
        }
    }

    public async Task<bool> CancelInviteAsync(string inviteId)
    {
        try
        {
            var resp = await supabase.Rpc("admin_cancel_moderator_invite", new { p_invite_id = inviteId });
            return string.Equals(resp.Content?.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Cancel invite failed for {InviteId}.", inviteId);
            return false;
        }
    }

    public async Task<(AuditLogResponse? Data, string? Error)> GetAuditLogAsync(
        string? actionFilter = null,
        string? entityFilter = null,
        int limit = 50,
        int offset = 0)
    {
        try
        {
            var resp = await supabase.Rpc("admin_get_audit_log", new
            {
                p_action = string.IsNullOrWhiteSpace(actionFilter) ? null : actionFilter.Trim(),
                p_entity = string.IsNullOrWhiteSpace(entityFilter) ? null : entityFilter.Trim(),
                p_limit = limit,
                p_offset = offset
            });

            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (new AuditLogResponse(), null);
            }

            var parsed = JsonSerializer.Deserialize<AuditLogResponse>(resp.Content);
            return (parsed ?? new AuditLogResponse(), null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to load audit_log.");
            return (null, "Unable to load audit logs. Ensure Phase 8 migration is applied.");
        }
    }
}

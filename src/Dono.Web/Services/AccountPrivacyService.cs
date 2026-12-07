using System.Net.Http.Headers;
using System.Text.Json;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Models;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services;

/// <summary>
/// Implements RA 10173 Data Privacy Act self-service data export and account deletion.
/// </summary>
public sealed class AccountPrivacyService(
    Supabase.Client supabase,
    ISupabaseServiceClient serviceClient,
    AuthService authService,
    IHttpClientFactory httpClientFactory,
    IOptions<SupabaseSettings> supabaseOptions,
    ILogger<AccountPrivacyService> logger)
{
    private readonly SupabaseSettings _settings = supabaseOptions.Value;

    public async Task<(string? JsonContent, string? Error)> ExportMyDataAsync()
    {
        try
        {
            var resp = await supabase.Rpc("export_my_personal_data", null);
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (null, "No personal data payload returned.");
            }

            using var doc = JsonDocument.Parse(resp.Content);
            var formatted = JsonSerializer.Serialize(doc.RootElement, new JsonSerializerOptions
            {
                WriteIndented = true
            });

            return (formatted, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to export personal data.");
            return (null, "Unable to export personal data right now. Ensure Phase 8 migration is applied.");
        }
    }

    public async Task<(bool Succeeded, string? Error)> DeleteMyAccountAsync()
    {
        try
        {
            var resp = await supabase.Rpc("delete_my_account_data", null);
            if (string.IsNullOrWhiteSpace(resp.Content))
            {
                return (false, "Empty response from account deletion function.");
            }

            var parsed = JsonSerializer.Deserialize<AccountDeleteRpcResult>(resp.Content);
            if (parsed is null || !parsed.Ok)
            {
                return (false, parsed?.Error ?? "Could not delete account data.");
            }

            if (parsed.DeletedStoragePaths.Count > 0)
            {
                try
                {
                    var storageClient = serviceClient.IsConfigured
                        ? serviceClient.GetClient().Storage
                        : supabase.Storage;

                    await storageClient
                        .From(DocumentService.BucketName)
                        .Remove(parsed.DeletedStoragePaths);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Storage cleanup during account deletion failed.");
                }
            }

            if (serviceClient.IsConfigured && !string.IsNullOrWhiteSpace(parsed.UserId))
            {
                await DeleteAuthUserViaAdminApiAsync(parsed.UserId);
            }

            await authService.LogoutAsync();
            return (true, null);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete user account.");
            return (false, "Unable to delete your account right now.");
        }
    }

    private async Task DeleteAuthUserViaAdminApiAsync(string userId)
    {
        try
        {
            var client = httpClientFactory.CreateClient("SupabaseAdmin");
            var endpoint = $"{_settings.Url.TrimEnd('/')}/auth/v1/admin/users/{Uri.EscapeDataString(userId)}";
            using var req = new HttpRequestMessage(HttpMethod.Delete, endpoint);
            req.Headers.Add("apikey", _settings.ServiceRoleKey);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _settings.ServiceRoleKey);

            using var resp = await client.SendAsync(req);
            if (!resp.IsSuccessStatusCode)
            {
                logger.LogWarning("Supabase Auth Admin user deletion returned {StatusCode} for {UserId}.", resp.StatusCode, userId);
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete Auth user via Supabase Admin API.");
        }
    }
}

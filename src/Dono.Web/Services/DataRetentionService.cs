using System.Text.Json;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Models;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services;

/// <summary>
/// Periodically purges private patient records and hospital document files N days
/// after a blood request has closed (fulfilled, denied, expired, cancelled).
/// </summary>
public sealed class DataRetentionService(
    ISupabaseServiceClient serviceClient,
    IOptions<SecuritySettings> securityOptions,
    ILogger<DataRetentionService> logger) : BackgroundService
{
    private readonly DataRetentionSettings _settings = securityOptions.Value.Retention;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_settings.Enabled)
        {
            logger.LogInformation("Data retention background service disabled by configuration.");
            return;
        }

        if (!serviceClient.IsConfigured)
        {
            logger.LogInformation("Data retention skipped because Supabase:ServiceRoleKey is not configured.");
            return;
        }

        var interval = TimeSpan.FromHours(Math.Clamp(_settings.PollHours, 1, 168));
        logger.LogInformation(
            "Data retention worker active (retention={Days}d, interval={Hours}h).",
            _settings.ClosedRequestRetentionDays,
            interval.TotalHours);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunPurgeOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Data retention purge iteration failed.");
            }

            await Task.Delay(interval, stoppingToken);
        }
    }

    public async Task<RetentionPurgeResult?> RunPurgeOnceAsync(CancellationToken ct = default)
    {
        if (!serviceClient.IsConfigured)
        {
            return null;
        }

        var adminClient = serviceClient.GetClient();
        var resp = await adminClient.Rpc("purge_expired_request_sensitive_data", new
        {
            p_retention_days = Math.Max(1, _settings.ClosedRequestRetentionDays)
        });

        if (string.IsNullOrWhiteSpace(resp.Content))
        {
            return null;
        }

        var result = JsonSerializer.Deserialize<RetentionPurgeResult>(resp.Content);
        if (result is null || !result.Ok)
        {
            return result;
        }

        if (result.DeletedStoragePaths.Count > 0)
        {
            try
            {
                await adminClient.Storage
                    .From(DocumentService.BucketName)
                    .Remove(result.DeletedStoragePaths);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to delete {Count} expired storage document(s).", result.DeletedStoragePaths.Count);
            }
        }

        if (result.PurgedRequestsCount > 0)
        {
            logger.LogInformation(
                "Data retention purged sensitive data for {Count} closed request(s) and {DocCount} file(s).",
                result.PurgedRequestsCount,
                result.DeletedStoragePaths.Count);
        }

        return result;
    }
}

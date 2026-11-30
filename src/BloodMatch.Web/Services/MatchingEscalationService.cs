using BloodMatch.Web.Configuration;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services;

public sealed class MatchingEscalationService(
    ISupabaseServiceClient serviceClient,
    IOptions<EmailSettings> emailOptions,
    ILogger<MatchingEscalationService> logger) : BackgroundService
{
    private readonly OutboxWorkerSettings _settings = emailOptions.Value.Outbox;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!serviceClient.IsConfigured)
        {
            logger.LogInformation("Supabase ServiceRoleKey is not configured; MatchingEscalationService is inactive.");
            return;
        }

        var delay = TimeSpan.FromMinutes(Math.Max(1, _settings.EscalationPollMinutes));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var admin = serviceClient.GetClient();
                await admin.Rpc("run_matching_escalation_and_expiry", new
                {
                    p_wave_interval_hours = _settings.EscalationIntervalHours,
                    p_wave_size = 10
                });
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error running matching escalation and auto-expiry job.");
            }

            await Task.Delay(delay, stoppingToken);
        }
    }
}

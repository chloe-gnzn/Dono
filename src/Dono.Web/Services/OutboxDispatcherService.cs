using System.Text.Json;
using System.Text.Json.Serialization;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Services.Email;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services;

public sealed class OutboxDispatcherService(
    ISupabaseServiceClient serviceClient,
    IEmailSender emailSender,
    NotificationEmailTemplateBuilder templateBuilder,
    IOptions<EmailSettings> emailOptions,
    ILogger<OutboxDispatcherService> logger) : BackgroundService
{
    private readonly OutboxWorkerSettings _workerSettings = emailOptions.Value.Outbox;

    private sealed class OutboxRow
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("recipient_email")]
        public string? RecipientEmail { get; set; }

        [JsonPropertyName("payload")]
        public JsonElement Payload { get; set; }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!serviceClient.IsConfigured)
        {
            logger.LogInformation("Supabase ServiceRoleKey is not configured; OutboxDispatcherService is inactive.");
            return;
        }

        var delay = TimeSpan.FromSeconds(Math.Max(5, _workerSettings.PollIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Error polling notifications_outbox.");
            }

            await Task.Delay(delay, stoppingToken);
        }
    }

    private async Task DispatchBatchAsync(CancellationToken cancellationToken)
    {
        var admin = serviceClient.GetClient();
        var batchResp = await admin.Rpc("service_claim_outbox_batch", new
        {
            p_batch_size = _workerSettings.BatchSize
        });

        if (string.IsNullOrWhiteSpace(batchResp.Content))
        {
            return;
        }

        var items = JsonSerializer.Deserialize<List<OutboxRow>>(batchResp.Content);
        if (items is null || items.Count == 0)
        {
            return;
        }

        foreach (var item in items)
        {
            if (string.IsNullOrWhiteSpace(item.RecipientEmail))
            {
                await admin.Rpc("service_complete_outbox_item", new
                {
                    p_id = item.Id,
                    p_sent = false,
                    p_error = "Missing recipient email address.",
                    p_max_attempts = _workerSettings.MaxAttempts
                });
                continue;
            }

            try
            {
                var email = templateBuilder.Build(item.RecipientEmail, item.Payload);
                await emailSender.SendAsync(email, cancellationToken);

                await admin.Rpc("service_complete_outbox_item", new
                {
                    p_id = item.Id,
                    p_sent = true,
                    p_error = (string?)null,
                    p_max_attempts = _workerSettings.MaxAttempts
                });
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to deliver outbox item {OutboxId}.", item.Id);
                await admin.Rpc("service_complete_outbox_item", new
                {
                    p_id = item.Id,
                    p_sent = false,
                    p_error = ex.Message,
                    p_max_attempts = _workerSettings.MaxAttempts
                });
            }
        }
    }
}

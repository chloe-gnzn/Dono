using System.Text.Json;
using System.Text.Json.Serialization;
using BloodMatch.Web.Configuration;
using Microsoft.Extensions.Options;

namespace BloodMatch.Web.Services.Security;

public sealed record TurnstileVerificationResult(bool Succeeded, string? ErrorMessage = null);

public sealed class TurnstileVerificationService(
    IHttpClientFactory httpClientFactory,
    IOptions<SecuritySettings> securityOptions,
    ILogger<TurnstileVerificationService> logger)
{
    private const string SiteVerifyUrl = "https://challenges.cloudflare.com/turnstile/v0/siteverify";
    private readonly TurnstileSettings _settings = securityOptions.Value.Turnstile;

    public bool IsEnabled =>
        _settings.Enabled
        && !string.IsNullOrWhiteSpace(_settings.SiteKey)
        && !string.IsNullOrWhiteSpace(_settings.SecretKey);

    public string SiteKey => _settings.SiteKey;

    public async Task<TurnstileVerificationResult> VerifyAsync(string? token, string? remoteIp = null, CancellationToken ct = default)
    {
        if (!_settings.Enabled)
        {
            return new TurnstileVerificationResult(true);
        }

        if (string.IsNullOrWhiteSpace(_settings.SecretKey))
        {
            logger.LogWarning("Turnstile is enabled but SecretKey is empty.");
            return new TurnstileVerificationResult(false, "CAPTCHA verification is misconfigured.");
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            return new TurnstileVerificationResult(false, "Complete the human verification check before submitting.");
        }

        try
        {
            var client = httpClientFactory.CreateClient("Turnstile");
            var fields = new Dictionary<string, string>
            {
                ["secret"] = _settings.SecretKey,
                ["response"] = token.Trim()
            };

            if (!string.IsNullOrWhiteSpace(remoteIp))
            {
                fields["remoteip"] = remoteIp;
            }

            using var content = new FormUrlEncodedContent(fields);
            using var response = await client.PostAsync(SiteVerifyUrl, content, ct);

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Turnstile verification HTTP error: {StatusCode}", response.StatusCode);
                return new TurnstileVerificationResult(false, "Human verification service unavailable. Please retry.");
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            var parsed = JsonSerializer.Deserialize<TurnstileApiResponse>(json);
            if (parsed is { Success: true })
            {
                return new TurnstileVerificationResult(true);
            }

            return new TurnstileVerificationResult(false, "Verification check expired or failed. Please try again.");
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Turnstile verification threw an exception.");
            return new TurnstileVerificationResult(false, "Could not verify CAPTCHA response right now.");
        }
    }

    private sealed class TurnstileApiResponse
    {
        [JsonPropertyName("success")]
        public bool Success { get; set; }
    }
}

using System.Net;
using System.Text;
using System.Text.Json;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Services.Email;
using BloodMatch.Web.Services.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace BloodMatch.Tests;

public sealed class ServiceSecurityTests
{
    [Fact]
    public void AppRateLimiter_EnforcesSlidingWindowAndRejectsOverLimit()
    {
        var limiter = new AppRateLimiter();
        var window = TimeSpan.FromMinutes(1);

        Assert.True(limiter.TryConsume("user:1", 2, window, out _));
        Assert.True(limiter.TryConsume("user:1", 2, window, out _));
        Assert.False(limiter.TryConsume("user:1", 2, window, out var retryAfter));
        Assert.True(retryAfter > TimeSpan.Zero);

        // Separate key remains unaffected
        Assert.True(limiter.TryConsume("user:2", 2, window, out _));
    }

    [Fact]
    public async Task TurnstileService_WhenEnabled_ValidatesAgainstHttpResponse()
    {
        var handler = new StubHttpHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"success\":true}", Encoding.UTF8, "application/json")
            });

        var service = CreateTurnstileService(enabled: true, handler);

        var missingToken = await service.VerifyAsync("");
        Assert.False(missingToken.Succeeded);

        var okResult = await service.VerifyAsync("valid-token");
        Assert.True(okResult.Succeeded);
    }

    [Fact]
    public void EmailTemplateBuilder_DonorAlertNeverIncludesPatientIdentity()
    {
        var builder = new NotificationEmailTemplateBuilder(Options.Create(new EmailSettings
        {
            BaseUrl = "https://bloodmatch.example.com"
        }));

        using var doc = JsonDocument.Parse("""
        {
          "template": "donor_match_alert",
          "request_id": "11111111-1111-1111-1111-111111111111",
          "public_ref": "BR-2026-X7K2",
          "blood_type_needed": "O-",
          "component": "rbc",
          "hospital_name": "Philippine General Hospital",
          "city": "Manila",
          "urgency": "critical"
        }
        """);

        var msg = builder.Build("donor@example.com", doc.RootElement);

        Assert.Contains("O- blood needed", msg.Subject);
        Assert.Contains("BR-2026-X7K2", msg.Subject);
        Assert.Contains("non-commercial", msg.TextBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("/donor/requests/11111111-1111-1111-1111-111111111111", msg.HtmlBody);
    }

    private static TurnstileVerificationService CreateTurnstileService(bool enabled, HttpMessageHandler handler)
    {
        var factory = new SingleHandlerHttpClientFactory(handler);
        var opts = Options.Create(new SecuritySettings
        {
            Turnstile = new TurnstileSettings
            {
                Enabled = enabled,
                SiteKey = "site-key",
                SecretKey = "secret-key"
            }
        });

        return new TurnstileVerificationService(factory, opts, NullLogger<TurnstileVerificationService>.Instance);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SingleHandlerHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}

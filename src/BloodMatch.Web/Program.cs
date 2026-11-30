using System.Threading.RateLimiting;
using BloodMatch.Web.Auth;
using BloodMatch.Web.Components;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Services;
using BloodMatch.Web.Services.Email;
using BloodMatch.Web.Services.Security;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console());

    builder.Services.AddRazorComponents()
        .AddInteractiveServerComponents();

    builder.Services.AddCascadingAuthenticationState();
    builder.Services.AddAuthorizationCore(AuthPolicies.Configure);
    builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");

    builder.Services.AddOptions<SupabaseSettings>()
        .BindConfiguration(SupabaseSettings.SectionName);
    builder.Services.AddOptions<EmailSettings>()
        .BindConfiguration(EmailSettings.SectionName);
    builder.Services.AddOptions<SecuritySettings>()
        .BindConfiguration(SecuritySettings.SectionName);

    var rateLimits = builder.Configuration
        .GetSection($"{SecuritySettings.SectionName}:RateLimits")
        .Get<RateLimitSettings>() ?? new RateLimitSettings();

    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        options.AddPolicy("auth-ip", httpContext =>
        {
            var key = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"auth:{key}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(5, rateLimits.AuthMaxAttemptsPerMinute * 2),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
        });

        options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
        {
            var path = httpContext.Request.Path.Value ?? string.Empty;
            if (path.StartsWith("/_blazor", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/_framework", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/css/", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("/js/", StringComparison.OrdinalIgnoreCase))
            {
                return RateLimitPartition.GetNoLimiter("static");
            }

            var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            return RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: $"http:{ip}",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(30, rateLimits.HttpRequestsPerMinute),
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                });
        });
    });

    builder.Services.AddHttpClient("SupabaseHealth");
    builder.Services.AddHttpClient("SupabaseAdmin");
    builder.Services.AddHttpClient("ResendEmail");
    builder.Services.AddHttpClient("Turnstile");

    builder.Services.AddScoped<Supabase.Client>(sp =>
    {
        var settings = sp.GetRequiredService<IOptions<SupabaseSettings>>().Value;
        var url = string.IsNullOrWhiteSpace(settings.Url) ? "https://placeholder.supabase.co" : settings.Url.TrimEnd('/');
        var anonKey = string.IsNullOrWhiteSpace(settings.AnonKey) ? "placeholder-anon-key" : settings.AnonKey;

        return new Supabase.Client(url, anonKey, new Supabase.SupabaseOptions
        {
            AutoRefreshToken = true,
            AutoConnectRealtime = false
        });
    });

    builder.Services.AddSingleton<ISupabaseServiceClient, SupabaseServiceClient>();
    builder.Services.AddSingleton<AppRateLimiter>();
    builder.Services.AddSingleton<TurnstileVerificationService>();

    builder.Services.AddScoped<SupabaseHealthService>();
    builder.Services.AddHealthChecks()
        .AddCheck<SupabaseHealthCheck>("supabase");

    builder.Services.AddScoped<AppLocalizationService>();
    builder.Services.AddScoped<CurrentUserState>();
    builder.Services.AddScoped<CircuitSessionStore>();
    builder.Services.AddScoped<SupabaseAuthenticationStateProvider>();
    builder.Services.AddScoped<AuthenticationStateProvider>(sp =>
        sp.GetRequiredService<SupabaseAuthenticationStateProvider>());
    builder.Services.AddScoped<ConsentService>();
    builder.Services.AddScoped<AuthService>();
    builder.Services.AddScoped<RoleRedirectService>();
    builder.Services.AddScoped<BloodRequestService>();
    builder.Services.AddScoped<DocumentService>();
    builder.Services.AddScoped<ModerationService>();
    builder.Services.AddScoped<AdminService>();
    builder.Services.AddScoped<DonorService>();
    builder.Services.AddScoped<AccountPrivacyService>();

    builder.Services.AddSingleton<IEmailSender, CompositeEmailSender>();
    builder.Services.AddSingleton<NotificationEmailTemplateBuilder>();
    builder.Services.AddHostedService<OutboxDispatcherService>();
    builder.Services.AddHostedService<MatchingEscalationService>();
    builder.Services.AddHostedService<DataRetentionService>();

    var app = builder.Build();

    var supabaseHost = string.Empty;
    var supabaseUrl = builder.Configuration[$"{SupabaseSettings.SectionName}:Url"];
    if (Uri.TryCreate(supabaseUrl, UriKind.Absolute, out var supabaseUri))
    {
        supabaseHost = $"{supabaseUri.Scheme}://{supabaseUri.Authority}";
    }

    app.UseSerilogRequestLogging();

    if (!app.Environment.IsDevelopment())
    {
        app.UseExceptionHandler("/Error", createScopeForErrors: true);
        app.UseHsts();
        app.UseHttpsRedirection();
    }

    // Security headers and Content-Security-Policy
    app.Use(async (context, next) =>
    {
        var headers = context.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers["X-Frame-Options"] = "DENY";
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";

        var connectSrc = string.IsNullOrWhiteSpace(supabaseHost)
            ? "'self' https: wss:"
            : $"'self' {supabaseHost} wss://{new Uri(supabaseHost).Authority} https://challenges.cloudflare.com";

        var imgSrc = string.IsNullOrWhiteSpace(supabaseHost)
            ? "'self' data: blob: https:"
            : $"'self' data: blob: {supabaseHost}";

        var frameSrc = string.IsNullOrWhiteSpace(supabaseHost)
            ? "'self' https://challenges.cloudflare.com"
            : $"'self' {supabaseHost} https://challenges.cloudflare.com";

        headers["Content-Security-Policy"] =
            $"default-src 'self'; " +
            $"base-uri 'self'; " +
            $"object-src 'none'; " +
            $"frame-ancestors 'none'; " +
            $"script-src 'self' 'unsafe-inline' https://challenges.cloudflare.com; " +
            $"style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
            $"font-src 'self' https://fonts.gstatic.com data:; " +
            $"img-src {imgSrc}; " +
            $"connect-src {connectSrc}; " +
            $"frame-src {frameSrc};";

        await next();
    });

    app.UseRateLimiter();
    app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

    app.UseStaticFiles();
    app.UseAntiforgery();

    app.MapHealthChecks("/healthz");

    app.MapRazorComponents<App>()
        .AddInteractiveServerRenderMode();

    app.Run();
}
catch (Exception ex) when (ex is not HostAbortedException)
{
    Log.Fatal(ex, "BloodMatch.Web terminated unexpectedly.");
}
finally
{
    Log.CloseAndFlush();
}

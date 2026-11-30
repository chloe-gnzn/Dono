using BloodMatch.Web.Auth;
using BloodMatch.Web.Components;
using BloodMatch.Web.Configuration;
using BloodMatch.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Options;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddAuthorizationCore(AuthPolicies.Configure);

builder.Services.AddOptions<SupabaseSettings>()
    .BindConfiguration(SupabaseSettings.SectionName);

builder.Services.AddHttpClient("SupabaseHealth");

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

builder.Services.AddScoped<SupabaseHealthService>();
builder.Services.AddHealthChecks()
    .AddCheck<SupabaseHealthCheck>("supabase");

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

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseStaticFiles();
app.UseAntiforgery();

app.MapHealthChecks("/healthz");

app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

# Deployment, Configuration, and Supabase Migration Guide

## 1. Supabase Migration Instructions

Apply every migration in `supabase/migrations/` in exact chronological order (via Supabase CLI or Supabase Dashboard **SQL Editor**):

1. `202611260001_initial_schema.sql`
2. `202611260002_rls_policies.sql`
3. `202611260003_compatibility_and_seed.sql`
4. `202611260004_profile_signup_trigger.sql`
5. `202611260005_consent_flow.sql`
6. `202611300001_storage_request_documents.sql`
7. `202611300002_request_ref_and_rate_limit.sql`
8. `202611300003_requester_detail_stats_and_actions.sql`
9. `202611300004_moderation_workflow.sql`
10. `202611300005_admin_moderator_management.sql`
11. `202611300006_donor_screening_and_grants.sql`
12. `202611300007_matching_engine.sql`
13. `202611300008_matching_dispatch_and_escalation.sql`
14. `202611300009_fulfillment_and_reports.sql`
15. `202611300010_hardening_audit_retention_and_privacy.sql`
16. `202612070001_rebrand_to_dono.sql`

If using Supabase CLI:

```bash
supabase link --project-ref YOUR_PROJECT_REF
supabase db push
```

After migrating, verify SQL tests inside **SQL Editor**:
- `supabase/tests/matching_compatibility_test.sql`
- `supabase/tests/rls_security_test.sql`

---

## 2. Environment Variables & Secrets

Never commit secrets (`ServiceRoleKey`, SMTP passwords, Resend API key, or Turnstile secret) to source control. In production, configure environment variables (double underscore `__` maps nested JSON sections in ASP.NET Core):

| Environment Variable | Required | Description |
|---|---|---|
| `ASPNETCORE_ENVIRONMENT` | Yes | `Production` |
| `Supabase__Url` | Yes | `https://<project-ref>.supabase.co` |
| `Supabase__AnonKey` | Yes | Supabase project `anon` public key |
| `Supabase__ServiceRoleKey` | Yes (Server) | Supabase `service_role` key used ONLY by background workers (`OutboxDispatcherService`, `MatchingEscalationService`, `DataRetentionService`) and account deletion cleanup |
| `Email__Provider` | Yes | `Logging` (dev), `Resend`, or `Smtp` |
| `Email__BaseUrl` | Yes | Public URL of the app (e.g. `https://dono.example.org`) |
| `Email__FromAddress` | Yes | Sender address (e.g. `no-reply@dono.example.org`) |
| `Email__Resend__ApiKey` | If `Resend` | Resend API key |
| `Email__Smtp__Host` | If `Smtp` | SMTP hostname, plus `Port`, `Username`, `Password` |
| `Security__Turnstile__Enabled` | Recommended | `true` to enforce Cloudflare Turnstile CAPTCHA on `/register` |
| `Security__Turnstile__SiteKey` | If enabled | Cloudflare Turnstile public site key |
| `Security__Turnstile__SecretKey` | If enabled | Cloudflare Turnstile secret key |
| `Security__RateLimits__AuthMaxAttemptsPerMinute` | Optional | Default `10` |
| `Security__RateLimits__RequestCreateMaxPerHour` | Optional | Default `10` |
| `Security__Retention__ClosedRequestRetentionDays` | Optional | Days after request closure before patient PII & form photos are purged (default `30`) |

---

## 3. Running with Docker

Build and run locally or in any container runtime:

```bash
docker build -t dono:latest .
docker run -d -p 8080:8080 \
  -e Supabase__Url="https://YOUR_PROJECT_REF.supabase.co" \
  -e Supabase__AnonKey="YOUR_ANON_KEY" \
  -e Supabase__ServiceRoleKey="YOUR_SERVICE_ROLE_KEY" \
  -e Email__Provider="Logging" \
  -e Email__BaseUrl="http://localhost:8080" \
  --name dono dono:latest
```

Verify health endpoint: `GET http://localhost:8080/healthz` returns `Healthy`.

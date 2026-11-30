# BloodMatch

A non-commercial blood matching portal compliant with **RA 7719** (National Blood Services Act) and **RA 10173** (Data Privacy Act of 2012). It connects families who need blood with compatible volunteer donors, with trained moderators verifying every request before alerts go out. Patient identities are isolated behind database Row Level Security (`request_private`) and never shown to donors.

## Stack

| Layer | Technology |
|---|---|
| Web App | .NET 10 Blazor Web App (Interactive Server) |
| Styling | Tailwind CSS 3 (standalone CLI, no Node.js required) |
| Database & Auth | Supabase (Postgres, RLS, Auth, Private Storage) |
| Observability & Security | Serilog, Cloudflare Turnstile, Rate Limiting, Security Headers + CSP |
| Testing | xUnit, bUnit, Postgres RLS & Compatibility SQL scripts |

## Quick Start (Local Development)

1. **Install Tailwind CSS standalone CLI** (once per clone):
   ```bash
   chmod +x scripts/*.sh
   ./scripts/setup-tailwind.sh
   ```
   *(Windows PowerShell: `.\scripts\setup-tailwind.ps1`)*

2. **Configure Supabase secrets**:
   ```bash
   cd src/BloodMatch.Web
   dotnet user-secrets set "Supabase:Url" "https://YOUR_PROJECT_REF.supabase.co"
   dotnet user-secrets set "Supabase:AnonKey" "YOUR_ANON_KEY"
   dotnet user-secrets set "Supabase:ServiceRoleKey" "YOUR_SERVICE_ROLE_KEY"
   ```

3. **Apply Supabase SQL migrations**:
   Run all files in `supabase/migrations/` in chronological order (`202611260001` through `202611300010`). See [docs/DEPLOYMENT.md](docs/DEPLOYMENT.md).

4. **Run the app & tests**:
   ```bash
   dotnet test BloodMatch.sln
   dotnet run --project src/BloodMatch.Web --launch-profile http
   ```
   Open `http://localhost:5080`. Health check: `/healthz`.

## Key Features by Role

- **Entry & Consent (`/`, `/start/{role}`, `/register`)**: English/Filipino toggle, RA 10173 & RA 7719 scroll-to-accept consents, optional Cloudflare Turnstile signup protection, and `/account/privacy` self-service JSON export + account deletion.
- **Requesters (`/requester`, `/requester/new`)**: Multi-step request intake with client-side EXIF stripping, magic-byte file verification, anonymized live timeline, anonymized donation claim confirmation, and no-show reporting.
- **Donors (`/donor`, `/donor/requests/{id}`)**: Self-screening, 56-day donation eligibility tracker, anonymized matched request feed, **"I donated"** confirmation workflow, and suspicious request reporting.
- **Moderators & Admins (`/moderator`, `/admin/moderators`, `/admin/audit-log`)**: Queue sorted by urgency and age, 15-minute claim locking, zoom/rotate signed document viewer, duplicate detection, fulfillment overrides, incident report resolution, and immutable audit log viewer.

## Documentation

- [Architecture & Privacy Boundaries](docs/ARCHITECTURE.md)
- [Moderator & Admin Handbook](docs/MODERATOR_HANDBOOK.md)
- [Deployment, Environment Variables & Migration Guide](docs/DEPLOYMENT.md)
- [Commit Plan](docs/COMMIT_PLAN.md)

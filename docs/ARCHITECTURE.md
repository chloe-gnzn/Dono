# Architecture Overview

BloodMatch is a **non-commercial blood matching intermediary** built on Blazor Web App (.NET 10 Interactive Server) and Supabase (Postgres + Auth + Private Storage + Row Level Security). It never buys, sells, or stores blood inventory, and enforces strict database-level separation so donors never see patient identity or requester contact information.

## System Architecture

```mermaid
flowchart LR
    U[Requester / Donor / Moderator Browser] -->|HTTPS + CSP + Turnstile| WEB[BloodMatch.Web<br/>.NET 10 Blazor Server]

    subgraph APP[Application Services & Workers]
        AUTH[Auth & ConsentService<br/>AppRateLimiter + Turnstile]
        REQ[BloodRequestService & DocumentService<br/>Magic-byte + EXIF strip]
        MOD[ModerationService & AdminService]
        DON[DonorService & PrivacyService]
        BG1[OutboxDispatcherService]
        BG2[MatchingEscalationService]
        BG3[DataRetentionService]
    end

    WEB --> APP

    subgraph SUPA[Supabase Platform]
        S_AUTH[Supabase Auth]
        S_DB[(Postgres + RLS + RPCs)]
        S_STG[(Private Bucket: request-documents)]
    end

    APP -->|User JWT| S_DB
    APP -->|User JWT| S_AUTH
    APP -->|User JWT / Signed URLs| S_STG
    BG1 & BG2 & BG3 -->|service_role key| S_DB
    BG1 -->|SMTP / Resend API| EMAIL[Email Delivery]
```

## Privacy & Security Boundary

- **Public vs. Private Request Split**:
  - `public.blood_requests` holds non-identifying medical/logistics fields (`public_ref`, `blood_type_needed`, `component`, `hospital_name`, `city`, `urgency`).
  - `public.request_private` holds `patient_name`, `patient_relationship`, `ward_room`, `contact_number`, and `notes`. Row Level Security grants read access **only** to `requester_id = auth.uid()` and `is_moderator_or_admin()`.
  - Matched donors only query `public.donor_matched_requests_view`, which omits `requester_id` and all `request_private` fields.
- **Document Security**:
  - Client-side canvas re-encoding strips EXIF/GPS metadata from JPEG/PNG/WebP photos before upload.
  - Server-side `DocumentService` enforces a 5 MB cap and file magic-byte signatures.
  - Moderators view documents via short-lived (180s) Supabase Storage signed URLs.
- **Automated Retention (RA 10173)**:
  - `DataRetentionService` invokes `purge_expired_request_sensitive_data(retention_days)` to delete `request_private` rows and `request-documents` files *N* days after request closure.

## Matching & Fulfillment Lifecycle

```mermaid
stateDiagram-v2
    [*] --> draft
    draft --> pending_verification: Submit with hospital slip
    pending_verification --> approved: Moderator approves (atomic lock + audit)
    pending_verification --> denied: Moderator denies (reason required)
    approved --> matching: dispatch_matching_wave() + outbox email
    matching --> matching: Escalation job notifies next wave
    matching --> fulfilled: Donor marks donated + requester/mod confirms
    matching --> expired: Auto-expired past needed_by
    pending_verification --> cancelled: Requester cancels
```

# BloodMatch Moderator & Admin Handbook

Welcome to the BloodMatch moderation team. Every blood request passes through human verification before compatible donors are alerted.

## Core Principles

1. **Non-Commercial Compliance (RA 7719)**: BloodMatch strictly prohibits buying, selling, or offering monetary compensation for blood. Deny and report any request mentioning payment or fees.
2. **Patient Privacy (RA 10173)**: Never share patient names, ward numbers, phone numbers, or hospital document screenshots outside the `/moderator` workspace.
3. **Emergency Rule**: BloodMatch is a volunteer coordination portal. If a requester reports an acute life-threatening hemorrhage without hospital care, advise them to contact the hospital blood bank or emergency services immediately.

---

## Step-by-Step Verification Workflow (`/moderator`)

### 1. Triage Order
The moderation queue sorts pending requests by **Urgency** (`Critical` → `Urgent` → `Routine`) and then by **Age** (oldest first). Prioritize `Critical` requests first.

### 2. Claim & Concurrency Lock
Opening `/moderator/review/{id}` automatically claims a **15-minute review lease** on the request (`claim_request_for_review`).
- If another moderator holds an active claim, decision buttons are locked so two reviewers cannot double-process the same request.
- Use **Release lock** if you step away before completing your review.

### 3. Five-Point Verification Checklist
Inspect the side-by-side **Hospital request document** (zoom/rotate controls available; signed links auto-refresh every 3 minutes):
1. **Hospital name matches** the submitted request.
2. **Blood type & component match** the written physician/blood bank order.
3. **Document is legible** (doctor/hospital stamp, patient context, and blood details clearly readable without cropping).
4. **Dates are valid** (request date is recent and `needed_by` is not already expired).
5. **No duplicates** (check the automatic **Duplicate detection** panel for matching blood type/hospital/patient within 14 days).

### 4. Decision Actions
- **Approve**: Transitions status to `approved`, writes `moderation_reviews` and `audit_log`, queues requester email, and immediately triggers `dispatch_matching_wave` to notify compatible local donors.
- **Request clarification (`info_requested`)**: Requires a clear note telling the requester what needs fixing (e.g., cropped photo, mismatched blood type).
- **Deny**: Requires a specific reason (e.g., illegible/forged form, commercial solicitation, duplicate).

---

## Fulfillment, Overrides & Incident Reports

Once donors respond and donate:
- Donors click **I donated** after visiting the hospital blood bank.
- Requesters (or moderators) click **Confirm donation (+1 unit)**, which increments `units_fulfilled`, updates `last_donation_date` (56-day cooldown), and marks the request `fulfilled` once `units_needed` is met.
- **Moderator Override**: On `/moderator/review/{id}`, use **Moderator override & incident reports** to adjust `units_fulfilled` or status if a hospital confirmed units directly. A reason is mandatory and logged in `audit_log`.
- **No-Show & Fake Request Reports**:
  - Review incoming `abuse_reports` on the request page and mark them **Reviewed** or **Dismissed**.
  - Flag confirmed no-shows (automatically closes the donor match as `declined` so new donor waves can be dispatched) or flag fraudulent requests and deny/cancel them via override.

---

## Admin Tools

- **Moderator Roster & Stats (`/admin/moderators`)**: Invite new moderators by email (optionally recording PRC license no. and hospital/institution), promote/revoke access, and review status totals & average review turnaround time.
- **System Audit Log (`/admin/audit-log`)**: Inspect filterable security, moderation, retention, and privacy audit entries.

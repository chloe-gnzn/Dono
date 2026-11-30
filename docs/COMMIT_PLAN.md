# Commit plan

Progress tracker. Tick a box when the commit has been applied to the repo.

## Phase 0: Foundation
- [x] 1. `chore: scaffold Blazor Web App and repo structure`
- [x] 2. `chore: integrate Tailwind CSS`
- [x] 3. `feat: base layout and shared UI components`

## Phase 1: Database and auth
- [x] 4. `feat(db): initial schema migration`
- [x] 5. `feat(db): Row Level Security policies`
- [x] 6. `feat(db): blood compatibility table and seed data`
- [x] 7. `feat: Supabase client and configuration`
- [x] 8. `feat(auth): registration, login, logout`
- [x] 9. `feat(auth): role-based authorization`

## Phase 2: Entry flow
- [x] 10. `feat(ui): landing page`
- [x] 11. `feat(flow): role selection and consent forms`

## Phase 3: Requester
- [x] 12. `feat(requester): dashboard`
- [x] 13. `feat(storage): private bucket and upload service`
- [x] 14. `feat(requester): create blood request form`
- [x] 15. `feat(requester): request detail and status tracker`

## Phase 4: Moderator
- [x] 16. `feat(moderator): review queue`
- [x] 17. `feat(moderator): review detail with document viewer`
- [x] 18. `feat(moderator): approve / deny / request-info actions`
- [x] 19. `feat(admin): moderator management`

## Phase 5: Donor
- [x] 20. `feat(donor): onboarding and donor profile`
- [x] 21. `feat(donor): dashboard`

## Phase 6: Matching and broadcast
- [x] 22. `feat(db): compatible donor matching function`
- [x] 23. `feat(matching): auto-trigger on approval`
- [x] 24. `feat(notifications): outbox dispatcher and email`
- [x] 25. `feat(donor): respond to request`

## Phase 7: Fulfillment
- [x] 26. `feat: fulfillment confirmation`

## Phase 8: Hardening and release
- [x] 27. `feat(security): audit, rate limiting, and abuse controls`
- [x] 28. `test: unit and integration tests`
- [x] 29. `chore: error handling, logging, and accessibility pass`
- [x] 30. `chore: deployment and docs`

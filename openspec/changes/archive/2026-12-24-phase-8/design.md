# Design: Phase 8 — User & Admin Reactivation

Full architectural spec, locking rules, error codes, and frontend contracts live in [docs/designs/phase-8.md](file:///C:/Users/harshal.bhoyar/TMS_AI_Assignment/TMS/docs/designs/phase-8.md).

## Key Architectural Decisions
1. **Single endpoint (`PATCH /api/users/{userId:guid}/reactivate`):** Matches the `POST /api/users/{userId}/reset-password` precedent for both `Standard` and `Admin` targets under `Policies.AdminOrSuperAdmin`. Avoids duplicating handlers, routes, and hooks, and keeps `["users"]` + `ADMINS_QUERY_KEY` invalidation centralized in `useReactivateUser`.
2. **Global ascending .NET `Guid` locking:** Hint-read `user.AdminId` without lock, sort distinct non-null IDs `{ userId, userHint.AdminId, requestedTargetAdminId }` ascending via `Guid.CompareTo`, acquire `UPDLOCK, HOLDLOCK` via `FromSqlInterpolated` (track `user`; `.AsNoTracking()` for read-only admin rows).
3. **Enumeration-safe check order:** `401` (missing auth or non-`SuperAdmin` missing `AdminId`) → `404` (missing user) → `404` (`Admin` targeting cross-silo or non-`Standard`) → `409` (`user.AdminId != userHint.AdminId`) → `409` (`SuperAdmin` target) → `409` (`Standard` missing `AdminId`).
4. **Inactive owning `Admin` move-during-reactivation:** When a `Standard` user's owning `Admin` is inactive (`ownerAdmin == null || !ownerAdmin.IsActive || ownerAdmin.Role != SystemRole.Admin`), `SuperAdmin` must pass an active `targetAdminId` (`409` if omitted, `422` if invalid). Moving updates `user.AdminId` and `user.IsActive = true` atomically.
5. **Consistent cache invalidation:** `useReactivateUser` invalidates `["users"]` + `ADMINS_QUERY_KEY` on success and on `400`/`404`/`409`/`422`; `useDeactivateAdmin` invalidates `["users"]` alongside `ADMINS_QUERY_KEY` on success and on `404`/`409` errors.
6. **Separate modal component:** Dedicated `ReactivateUserModal.tsx` (following `RestoreTeamModal.tsx` within the ~150-line ceiling) rather than pushing `ReassignUserModal.tsx` (already 155 lines) past `AGENTS.md` §4.1.

# Tasks: Phase 8 — User & Admin Reactivation

References:
- Design spec: [docs/designs/phase-8.md](file:///C:/Users/harshal.bhoyar/TMS_AI_Assignment/TMS/docs/designs/phase-8.md)
- Delta spec: [specs/governance/spec.md](file:///C:/Users/harshal.bhoyar/TMS_AI_Assignment/TMS/openspec/changes/phase-8/specs/governance/spec.md)
- Gates: [GATES.md](file:///C:/Users/harshal.bhoyar/TMS_AI_Assignment/TMS/GATES.md)

## Gate Mapping

| Gate | Task(s) |
| :--- | :--- |
| G1 (`dotnet build TMS.slnx`) | T1, T2, T3, T7 |
| G2 (Backend xUnit incl. `UserAndAdminReactivationTests`) | T1, T2, T3, T7 |
| G3 (`npx tsc --noEmit`) | T4, T5, T6, T8 |
| G4 (Frontend Vitest >= 24 files incl. `ReactivateUserModal.test.tsx`) | T4, T5, T6, T8 |
| G5 (Production Vite build + Brand Kit) | T4, T5, T6 |
| G6 (Hygiene & scope checks) | T1, T2, T3, T4, T5, T6 |
| G7 (Manual E2E walkthrough + Phase 7 carry-over) | T9 |

---

## Backend Tasks

- [x] T1: Add `AdminIsActive` (`bool`) to `src/TMS.Api/DTOs/Users/ManagedUserDto.cs`, populate in `src/TMS.Api/Features/Users/GetUsersHandler.cs` (`u.Admin!.IsActive`, guaranteed non-null by `Role == SystemRole.Standard && AdminId != null`) and `src/TMS.Api/Features/Users/CreateUserHandler.cs` (`targetAdmin.IsActive`). *(Gates: G1, G2, G6)*
- [x] T2: Add `src/TMS.Api/DTOs/Users/ReactivateUserRequest.cs` (`public Guid? TargetAdminId { get; init; }`). *(Gates: G1, G2, G6)*
- [x] T3: Add `src/TMS.Api/Features/Users/ReactivateUserHandler.cs` with `401` guards (incl. non-`SuperAdmin` missing `AdminId`), `Guid.Empty` normalization, `READ COMMITTED` transaction, hint-read + global ascending .NET `Guid` locking via `FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {id}")` (track `user`; `.AsNoTracking()` for read-only admin rows), cross-silo/non-`Standard` `404` **before** `user.AdminId != userHint.AdminId` (`409`), `SuperAdmin` `409`, missing-`AdminId` `409`, idempotent `204` with cache eviction (or `400` on conflicting non-empty `targetAdminId`), active/inactive owning `Admin` handling, `PasswordHash`/`MustChangePassword`/`TeamMemberships` preservation, `SecurityStamp` rotation, post-commit `_stampValidator.Evict(userId)`, and structured log (`User {UserId} reactivated by {ActorId} (ownerChanged={OwnerChanged})`). Wire `[HttpPatch("{userId:guid}/reactivate")]` in `src/TMS.Api/Features/Users/UsersController.cs` (`[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)]`) and register `AddScoped<ReactivateUserHandler>()` in `src/TMS.Api/Program.cs`. *(Gates: G1, G2, G6)*

## Frontend Tasks

- [x] T4: Add optional `confirmVariant?: "danger" | "primary"` (default `"danger"`) to `src/TMS.Web/src/components/ConfirmDialog.tsx`. Update `src/TMS.Web/src/types/api.ts` (`adminIsActive: boolean` on `ManagedUserDto`, `ReactivateUserRequest`). Add `useReactivateUser` in `src/TMS.Web/src/features/teams/useUsers.ts` (omits `body` when `targetAdminId` is absent/null/`""`; invalidates `["users"]` and `ADMINS_QUERY_KEY` on success and on `400`/`404`/`409`/`422`). Update `useDeactivateAdmin` in `src/TMS.Web/src/features/super-admin/useAdmins.ts` to invalidate `["users"]` alongside `ADMINS_QUERY_KEY` on success and on `404`/`409` errors. *(Gates: G3, G4, G5, G6)*
- [x] T5: Create `src/TMS.Web/src/features/teams/ReactivateUserModal.tsx` (follows `RestoreTeamModal.tsx` structure; filters `useAdmins(open)` client-side to `admin.isActive`; disables Submit when pending, 0 active Admins, or no valid target selected; ignores async responses whose user ID does not match `activeUserIdRef.current`; displays `400`/`409`/`422` `ApiError` inline in `role="alert"`). *(Gates: G3, G4, G5, G6)*
- [x] T6: Update `src/TMS.Web/src/features/teams/UsersDirectoryPanel.tsx` (swap `Deactivate` ↔ `Reactivate`; add `onReactivate?` and `canReactivateOrphan?`; disable with native `title="Owner Admin is inactive"` when `!user.adminIsActive && !canReactivateOrphan`), `src/TMS.Web/src/features/teams/TeamManagementPage.tsx` (wire `ConfirmDialog` with `confirmVariant="primary"` for active-owner reactivation, `ReactivateUserModal` for inactive-owner reactivation as `SuperAdmin`, keep `ConfirmDialog` open with error on concurrent `409`, reset `reactivateTarget`, `reactivateError`, and `reactivateModalUser` on `selectedAdminId` change with `selectedAdminIdRef` guard), and `src/TMS.Web/src/features/super-admin/AdminManagementPage.tsx` (swap `Deactivate` ↔ `Reactivate`, reuse `ConfirmDialog` with `confirmVariant="primary"` and `useReactivateUser`, display `reactivateError` inline). *(Gates: G3, G4, G5, G6)*

## Automated Tests

- [x] T7: Add `tests/TMS.Api.Tests/UserAndAdminReactivationTests.cs` covering `401` (unauthenticated & non-`SuperAdmin` missing `AdminId`), `403`, missing user / malformed GUID `404`, cross-silo/non-`Standard` `404`-before-`409` (incl. `Admin` self-target `404`), `SuperAdmin` self-target `409`, missing `AdminId` on `Standard` `409`, concurrent `user.AdminId != userHint.AdminId` `409`, idempotent `204` & active-user `400` (incl. active `Admin` with non-empty `targetAdminId`), empty body / `{}` / `null` / `Guid.Empty`, active owner in-place reactivation (`204` when `targetAdminId == ownerAdmin.Id`, `400` otherwise) & login with old password, inactive owner `409`/`422`/atomic move + computed `ActiveUserCount`, `Admin` reactivation & `400` with non-empty `targetAdminId`, `AdminIsActive` on `GET`/`POST /api/users`, duplicate email still `409`, and concurrent cross-targeting deadlock test (`204`/`409`, zero `1205`/`500`). *(Gates: G1, G2)*
- [x] T8: Add `src/TMS.Web/src/__tests__/features/teams/ReactivateUserModal.test.tsx` (bringing total frontend test files from 23 to 24; covers filtering active Admins, empty-list disabled submit, `400`/`409`/`422` inline error, and stale response ignored via `activeUserIdRef`), add `adminIsActive: true` to every existing `ManagedUserDto` literal in `src/TMS.Web/src/__tests__/`, and add tests in `TeamManagementPage.test.tsx` (active-owner `ConfirmDialog`, inactive-owner modal, non-`SuperAdmin` disabled button with tooltip, `selectedAdminId` reset), `AdminManagementPage.test.tsx` (`Reactivate` `ConfirmDialog` calling `PATCH /api/users/{userId}/reactivate` + inline error), and `useDeactivateAdmin` invalidating `["users"]` on success and `404`/`409`. *(Gates: G3, G4)*

## Verification

- [ ] T9: Run all `GATES.md` automated gates (`G1`–`G6`) via `node .agents/skills/unlazy/scripts/gate-check.mjs` (or exact `CHECK` commands) and perform manual E2E browser walkthrough (`G7`: Phase 8 reactivation + Phase 7 carry-over). *(Gates: G7; verifies G1–G6)*

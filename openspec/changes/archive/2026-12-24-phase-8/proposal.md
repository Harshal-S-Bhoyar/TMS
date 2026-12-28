# Proposal: Phase 8 — User & Admin Reactivation

## Why
Currently in TMS, once a `SuperAdmin` or `Admin` deactivates a user (`Standard` or `Admin`), the account cannot transition back to `IsActive = true`, and its email cannot be reused to create a new account (due to `UX_Users_Email`). Users need an Admin-silo-isolated, reversible reactivation flow that preserves audit history (`Done` tasks, `CreatedById`, `DeletedById`).

## What Changes
- **Backend (Single Endpoint):**
  - Add `AdminIsActive` (`bool`) to `ManagedUserDto`, populated in `GetUsersHandler.cs` (`u.Admin!.IsActive`) and `CreateUserHandler.cs` (`targetAdmin.IsActive`).
  - Add `ReactivateUserRequest` (`Guid? TargetAdminId`; `Guid.Empty` normalized to `null` in `ReactivateUserHandler.cs`).
  - Add `ReactivateUserHandler` and `PATCH /api/users/{userId:guid}/reactivate` (`Policies.AdminOrSuperAdmin`) handling both `Standard` (`Admin` own-silo & `SuperAdmin`, supporting target `Admin` selection when owning `Admin` is inactive) and `Admin` (`SuperAdmin` only).
  - Global sorted .NET `Guid` locking prevents AB-BA deadlocks across concurrent reactivation calls.
  - Keep `UX_Users_Email` unique across active and inactive rows (`409` on duplicate create), keep existing `PasswordHash` and `MustChangePassword`, rotate `SecurityStamp` + evict cache, and do not restore deleted `TeamMemberships` or reassign open tasks.
- **Frontend:**
  - Add optional `confirmVariant?: "danger" | "primary"` (default `"danger"`) to `ConfirmDialog.tsx`.
  - Add `adminIsActive` to `ManagedUserDto` and `ReactivateUserRequest` in `src/TMS.Web/src/types/api.ts`.
  - Add `useReactivateUser` in `useUsers.ts` (omits body when `targetAdminId` is absent; invalidates `["users"]` and `ADMINS_QUERY_KEY` on success and on `400`/`404`/`409`/`422`).
  - Update `useDeactivateAdmin` in `useAdmins.ts` to invalidate `["users"]` alongside `ADMINS_QUERY_KEY` on success and on `404`/`409` errors.
  - Add `ReactivateUserModal.tsx` (follows `RestoreTeamModal.tsx` structure) for `SuperAdmin` when reactivating a `Standard` user whose owning `Admin` is inactive.
  - Update `UsersDirectoryPanel.tsx`, `TeamManagementPage.tsx`, and `AdminManagementPage.tsx` to swap `Deactivate` ↔ `Reactivate` based on `isActive`.

## Non-Goals
- No database migration and no filtered email index.
- No duplicate `/api/super-admin/admins/{userId}/reactivate` endpoint.
- No restoring deleted `TeamMemberships` or old task assignments.
- No password reset or forced `MustChangePassword = true` during reactivation.
- No new NuGet or npm packages.

# Proposal: Phase 5 & 6 — Soft Delete, Trash/Restore, Safe Deactivation & Hardening

## Why
Phases 0–4 delivered auth, governance, Task CRUD with `RowVersion`, and real-time SignalR sync. To complete the MVP lifecycle safely, teams need soft-delete with `Done` protection, Admin-isolated Trash & Restore, safe user/Admin deactivation with immediate HTTP + SignalR revocation, and automated Phase 6 verification of SQL query plans and RFC 9457 error responses.

## What Changes
- **Backend (`src/TMS.Api/`):**
  - Add `DeletedTaskDto`, `DeleteTaskHandler`, `GetTaskTrashHandler`, `RestoreTaskHandler` to `TasksController`.
  - Add `DeactivateUserHandler` to `UsersController` and `DeactivateAdminHandler` to `SuperAdminController`.
  - Register handlers in `Program.cs`.
- **Frontend (`src/TMS.Web/`):**
  - Add shared `ConfirmDialog.tsx` reusing existing `ui/dialog.tsx`.
  - Add soft-delete buttons (disabled on `Done` with tooltip) to `TaskTablePage.tsx` and `TaskDetailModal.tsx`.
  - Add `TrashPage.tsx` at `/trash` (`Admin`/`SuperAdmin` only, plain `Trash` link in `SidebarNav.tsx` under `MANAGE`).
  - Add **Deactivate** buttons + `ConfirmDialog` to `UsersDirectoryPanel.tsx` and `AdminManagementPage.tsx`.
  - Extend `useTeamTasks.ts`, `useUsers.ts`, and `useAdmins.ts`.
- **Tests (`tests/TMS.Api.Tests/` & `src/TMS.Web/src/__tests__/`):**
  - Add `LifecycleIntegrationTests.cs` (Phase 5) and `HardeningAndVerificationTests.cs` (Phase 6).
  - Add `ConfirmDialog.test.tsx`, `TrashPage.test.tsx`, and update existing component tests.

## Non-Goals
- No new npm or NuGet packages.
- No `/trash/count` API endpoint.
- No hard-deleting users or tasks.
- No bare `.IgnoreQueryFilters()` calls.

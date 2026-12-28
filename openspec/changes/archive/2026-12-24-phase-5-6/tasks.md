# Tasks: Phase 5 & 6 — Soft Delete, Trash/Restore, Safe Deactivation & Hardening

## Backend (G1, G2, G6)
- [x] **T1** Add `src/TMS.Api/DTOs/Tasks/DeletedTaskDto.cs` (with `AssigneeIsActive` for Trash UI).
- [x] **T2** Add `src/TMS.Api/Features/Tasks/DeleteTaskHandler.cs` and `DELETE /api/teams/{teamId}/tasks/{taskId}` in `TasksController.cs` (uses `TeamAccessHelper.GetTeamAccessAsync(..., forUpdate: true, ct)` in a `READ COMMITTED` transaction, returns `404` if missing/already deleted, blocks `Done` with `409`, soft-deletes, broadcasts `TaskDeleted`).
- [x] **T3** Add `src/TMS.Api/Features/Tasks/GetTaskTrashHandler.cs` and `GET /api/teams/{teamId}/tasks/trash` in `TasksController.cs` (`.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])`, `AdminOrSuperAdmin`, verifies team exists in `"Admin"` scope first, projects nullable `DeletedById`/`DeletedByEmail`).
- [x] **T4** Add `src/TMS.Api/Features/Tasks/RestoreTaskHandler.cs` and `POST /api/teams/{teamId}/tasks/{taskId}/restore` in `TasksController.cs` (passes `_currentUser.Role.Value` to `ValidAssigneePool.IsValidAssigneeAsync`, auto-clears invalid `AssigneeId` to `null`, broadcasts `TaskCreated`).
- [x] **T5** Add `src/TMS.Api/Features/Users/DeactivateUserHandler.cs` and `PATCH /api/users/{userId}/deactivate` in `UsersController.cs` (idempotent, blocks self `400` and single `SuperAdmin` `409`, cross-silo `404`, shares `teamCount`/`activeUserCount` `409` check when `SuperAdmin` targets an `Admin`, locks `Users -> TeamMemberships -> Tasks` to match `RemoveTeamMemberHandler`, re-applies `AssigneeId == userId && Status != Done && DeletedAt == null` in `ExecuteUpdateAsync`, drops memberships, revokes stamp + SignalR post-commit, broadcasts `TaskUpdated`).
- [x] **T6** Add `src/TMS.Api/Features/SuperAdmin/DeactivateAdminHandler.cs` and `PATCH /api/super-admin/admins/{adminId}/deactivate` in `SuperAdminController.cs` (blocks `teamCount > 0` or `activeUserCount > 0` with `409`, revokes stamp + SignalR), and register all 5 handlers in `src/TMS.Api/Program.cs`.

## Backend Tests (G2)
- [x] **T7** Add `tests/TMS.Api.Tests/LifecycleIntegrationTests.cs` covering soft-delete, `Done` `409`, Trash cross-Admin `404` & Lead/Member `403`, Restore auto-clear + `TaskCreated`, user deactivation (open tasks unassigned, `Done` preserved, memberships deleted, Lead slot freed, HTTP `401`, SignalR disconnected, `TaskUpdated`), and Admin deactivation (`409` blocked when non-empty, `204` when clean, `409` on single `SuperAdmin`).
- [x] **T8** Add `tests/TMS.Api.Tests/HardeningAndVerificationTests.cs` covering `IX_Tasks_Team_Status_DueDate` covering-index plan via `SET SHOWPLAN_XML ON` (no key lookups) and RFC 9457 `ProblemDetails` + zero `passwordHash`/`securityStamp`/cross-Admin ID leaks across `400`/`401`/`403`/`404`/`409`/`422`.

## Frontend (G3, G4, G5, G6)
- [x] **T9** Add `DeletedTaskDto` to `src/TMS.Web/src/types/api.ts` and hooks (`useDeleteTask`, `useTaskTrash`, `useRestoreTask` in `useTeamTasks.ts`; `useDeactivateUser` in `useUsers.ts`; `useDeactivateAdmin` in `useAdmins.ts`).
- [x] **T10** Add shared `src/TMS.Web/src/components/ConfirmDialog.tsx` reusing `ui/dialog.tsx` with inline `role="alert"` error banner.
- [x] **T11** Wire soft-delete button (disabled on `Done` with tooltip) + `ConfirmDialog` in `taskColumns.tsx`, `TaskTablePage.tsx`, and `TaskDetailModal.tsx`.
- [x] **T12** Add `src/TMS.Web/src/features/tasks/TrashPage.tsx`, add `/trash` route in `App.tsx`, and add plain `Trash` link under `MANAGE` in `SidebarNav.tsx`.
- [x] **T13** Wire **Deactivate** button + `ConfirmDialog` in `UsersDirectoryPanel.tsx` and `TeamManagementPage.tsx`.
- [x] **T14** Wire **Deactivate** button (disabled when `!isActive` or `teamCount > 0 || activeUserCount > 0` with tooltip) + `ConfirmDialog` in `AdminManagementPage.tsx`.

## Frontend Tests (G4)
- [x] **T15** Add `src/__tests__/components/ConfirmDialog.test.tsx` (render, confirm, cancel, inline `role="alert"` error) and `src/__tests__/features/tasks/TrashPage.test.tsx` (Admin list, empty states, `SuperAdmin` `?adminId=` reset, restore + `Unassigned` notice, `404` invalidate, non-Admin blocked), and extend `TaskTablePage.test.tsx` (Delete disabled on `Done`, Delete opens `ConfirmDialog` + calls `DELETE`), `TaskDetailModal.test.tsx` (Delete button + disabled on `Done` + closes detail modal on click), `TeamManagementPage.test.tsx` (Deactivate user via `ConfirmDialog` + error banner), and `AdminManagementPage.test.tsx` (Deactivate disabled tooltips + clean Admin confirm) (21+ suites passing).

## Verification (G1–G7)
- [x] **T16** Run `dotnet build TMS.slnx`, `dotnet test TMS.slnx`, `npx tsc --noEmit`, `npm run test -- --run`, `npm run build`, and `G6` static hygiene check.
- [ ] **T17** Perform manual E2E browser walkthrough (`G7`: Phase 4 live sync + Phase 5 Trash/Deactivation).

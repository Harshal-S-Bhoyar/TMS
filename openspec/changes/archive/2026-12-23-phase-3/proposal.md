# Proposal

## Why

Phase 2 delivered governance (`SuperAdmin`, `Admin`, `Standard` system roles; `TeamLead` and `Member` team roles), Admin-scoped teams and users, and role-based routing, but `StandardWorkspace.tsx` is still a placeholder with no task endpoints or Task Hub UI. Phase 3 delivers the core task lifecycle: task CRUD, reassignment, optimistic `RowVersion` concurrency, strict assignee-only status updates with `LastStatusChanged*` attribution, and the wireframe left-sidebar Unified Task Hub.

## What Changes

- **Schema migration (`AddTaskLastStatusChange`):** Add nullable `LastStatusChangedById` (FK `Users`, `Restrict`, filtered index `IX_Tasks_LastStatusChangedById`), `LastStatusChangedAt` (`DateTimeOffset?`), and `LastStatusChangedFrom` (`WorkStatus?`, `nvarchar(32)`) on `Tasks`.
- **Amendment — Single `SuperAdmin` (`AddSingleSuperAdminIndex`):** Enforce max 1 `SuperAdmin` in SQL Server via filtered unique index `UX_Users_SingleSuperAdmin` (`WHERE [Role] = 'SuperAdmin'`).
- **Amendment — Role-Scoped `ValidAssigneePool` & `?forFilter=true`:** `SuperAdmin` users are never returned by `GET /api/teams/{teamId}/assignees` and are rejected with `422` on `POST`/`PUT`. Default `GET /api/teams/{teamId}/assignees` (`forFilter` omitted or `false`) returns active `TeamLead` and `Member` users for `Standard` callers (`TeamLead` and `Member`), and adds the team's active owning `Admin` for `Admin` and `SuperAdmin` callers. On `POST`/`PUT`, `TeamLead` may assign only active `TeamLead` and `Member` users (`Member` gets `403`). With `?forFilter=true`, all team participants receive active `TeamLead`, `Member`, and owning `Admin` users (no `SuperAdmin`). `UpdateTaskHandler` checks `RowVersion.SequenceEqual` (`409`) before `IsValidAssigneeAsync` (`422`) and skips assignee validation when `AssigneeId` is unchanged.
- **Policies & shared auth helpers:** Register `TeamParticipant`, `TeamLeadOrHigher`, and `TaskAssigneeOnly` baseline claim policies (`admin_id` required **only** for `SystemRole.Standard`, never `Admin`); add `TeamAccessHelper` (`404` missing/cross-Admin `teamId`, `403` in-scope denial) and `ValidAssigneePool` (`IsValidAssigneeAsync` + `GetAssignableUsersAsync`).
- **New endpoint `GET /api/teams/{teamId}/assignees`:** `TeamParticipant`-scoped endpoint returning role-scoped eligible assignees (or filter options with `?forFilter=true`), excluding `SuperAdmin`. Keeps `GET /api/teams/{teamId}/members` locked to `AdminOrSuperAdmin`.
- **`TasksController` (4 VSA slices):**
  - `GET /api/teams/{teamId}/tasks` (`TeamParticipant`) — filters, semantic sort with deterministic fallback, pagination, whole-team non-deleted `statusCounts`.
  - `POST /api/teams/{teamId}/tasks` (`TeamLeadOrHigher`) — forces `ToDo`, validates `ValidAssigneePool`.
  - `PUT /api/teams/{teamId}/tasks/{taskId}` (`TeamLeadOrHigher`) — details + reassignment, `byte[]? RowVersion` (`400`/`409`), ignores extra `status` JSON.
  - `PATCH /api/teams/{teamId}/tasks/{taskId}/status` (`TaskAssigneeOnly`) — strict assignee-only across all 4 roles, `RowVersion` check before no-op guard, persists `LastStatusChanged*`.
- **Frontend shell, routing & Unified Task Hub:**
  - Add `src/TMS.Web/src/lib/adminFilter.ts` (`parseAdminIdParam`, `withAdminId`).
  - Rebuild `DashboardLayout.tsx` with `SidebarNav.tsx` component and URL-synced `?adminId=...` filter for `SuperAdmin`.
  - Remove local `adminFilter` from `TeamManagementPage.tsx`; add `"View tasks"` link in `TeamsPanel.tsx`; invalidate task/assignee caches in `useReassignTeam`.
  - Allow `/teams/:teamId/tasks` in `AuthGuard.tsx`; update `App.tsx` so `/team-lead` and `/member` mount `TaskTablePage`; **delete** `StandardWorkspace.tsx` and `StandardWorkspace.test.tsx`.
  - Add `features/tasks/` files: `useTeamTasks.ts`, `TaskTablePage.tsx` (TanStack Table v9 `useTable` + `tableFeatures({})`), `TaskFiltersBar.tsx`, `TaskFormModal.tsx` (no `Status` dropdown), `StatusDropdown.tsx` (plain mutation + refetch).
- **Tests & doc sync:** Update `SchemaAndFilterTests.cs`, `GovernanceIntegrationTests.cs`, `AuthIntegrationTests.cs`, `DashboardLayoutLogout.test.tsx`, `AuthGuard.test.tsx`, and `TeamManagementPage.test.tsx`; add `TasksIntegrationTests.cs` and 4 frontend task test suites; update all 9 baseline docs (`Documents/data_models_and_er_diagrams.md`, `Documents/feature_specifications.md`, `Documents/architecture_decisions_and_folder_structure.md`, `Documents/project_rules.md`, `Documents/development_plan.md`, `Documents/prd_and_brd.md`, `Documents/ui_wireframes.md`, `Documents/user_flows_and_user_stories.md`, `project_context.md`).

## Capabilities

- Single `SuperAdmin` database constraint (`UX_Users_SingleSuperAdmin`)
- Role-scoped valid assignee pool lookup (`GET /api/teams/{teamId}/assignees` + `?forFilter=true`) excluding `SuperAdmin`
- Task CRUD, reassignment, optimistic `RowVersion` concurrency, and whole-team `statusCounts`
- Strict assignee-only status transitions with `LastStatusChanged*` attribution
- Left-sidebar navigation shell with URL-synced `SuperAdmin` `Admin` filter and Unified Task Hub UI

## Impact

- Backend: `TaskItem.cs`, `AppDbContext.cs`, migrations `AddTaskLastStatusChange` and `AddSingleSuperAdminIndex`, `Policies.cs`, `Program.cs`, `TeamAccessHelper.cs`, `ValidAssigneePool.cs`, `TeamsController.cs`, `TasksController.cs`, DTOs, 5 handlers, `SchemaAndFilterTests.cs`, `GovernanceIntegrationTests.cs`, `AuthIntegrationTests.cs`, `TasksIntegrationTests.cs`.
- Frontend: `types/api.ts`, `lib/adminFilter.ts`, `AuthGuard.tsx`, `App.tsx`, `DashboardLayout.tsx`, `SidebarNav.tsx`, `useAdmins.ts`, `TeamManagementPage.tsx`, `TeamsPanel.tsx`, `features/tasks/*`, deleted `StandardWorkspace.{tsx,test.tsx}`, updated & new Vitest suites.
- Docs: `Documents/data_models_and_er_diagrams.md`, `Documents/feature_specifications.md`, `Documents/architecture_decisions_and_folder_structure.md`, `Documents/project_rules.md`, `Documents/development_plan.md`, `Documents/prd_and_brd.md`, `Documents/ui_wireframes.md`, `Documents/user_flows_and_user_stories.md`, `project_context.md`.
- Dependencies: **zero** new npm or NuGet packages.

## Out of Scope

- Phase 4: SignalR `/hubs/tasks`, `TaskHub`, `ConnectionTracker`, `signalr.ts`, `Live Sync` badge, TanStack Query `onMutate` optimistic rollback.
- Phase 5: `DELETE /api/teams/{teamId}/tasks/{taskId}`, Trash, Restore, `DeactivateUser`, `DeactivateAdmin`, Delete UI button.
- Phase 6: covering-index `INCLUDE` tuning on `IX_Tasks_Team_Status_DueDate`.

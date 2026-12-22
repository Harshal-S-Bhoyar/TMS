# Tasks

## 1. Database Migration, Policies & Shared Helpers (G1, G2, G7)

- [ ] 1.1 Add `LastStatusChangedById`, `LastStatusChangedAt`, `LastStatusChangedFrom`, and `LastStatusChangedBy` navigation to `src/TMS.Api/Common/Data/Entities/TaskItem.cs`; configure FK (`DeleteBehavior.Restrict`), `nvarchar(32)` conversion, and filtered index `IX_Tasks_LastStatusChangedById` in `src/TMS.Api/Common/Data/AppDbContext.cs`.
- [ ] 1.2 Generate EF Core migration `AddTaskLastStatusChange` in `src/TMS.Api/Common/Data/Migrations/`.
- [ ] 1.3 Add `TeamParticipant`, `TeamLeadOrHigher`, and `TaskAssigneeOnly` constants to `src/TMS.Api/Common/Auth/Policies.cs` and register baseline claim policies in `src/TMS.Api/Program.cs` (requiring `admin_id` claim **only** when `Role == SystemRole.Standard`, never for `Admin`; `401` unauthenticated, `403` invalid/missing claims).
- [ ] 1.4 Implement `src/TMS.Api/Common/Auth/TeamAccessHelper.cs` (`LockTeamAsync` requiring caller-opened transaction, `GetTeamAccessAsync` returning `404` for missing/cross-Admin `teamId` and `403` for in-scope denial) and register scoped in `Program.cs`.
- [ ] 1.5 Implement `src/TMS.Api/Common/Auth/ValidAssigneePool.cs` (`IsValidAssigneeAsync` with explicit `Standard && AdminId == teamAdminId`, `Admin`, and `SuperAdmin` branches; `GetAssignableUsersAsync` ordered `TeamLead → Member → Admin → SuperAdmin`, then `Email`) and register scoped in `Program.cs`.

## 2. Assignees & Tasks REST API (G1, G2, G7)

- [ ] 2.1 Add DTOs in `src/TMS.Api/DTOs/Teams/AssigneeOptionDto.cs` and `src/TMS.Api/DTOs/Tasks/` (`TaskStatusCountsDto.cs`, `TaskDto.cs`, `PagedTasksDto.cs`, `CreateTaskRequest.cs`, `UpdateTaskRequest.cs`, `UpdateTaskStatusRequest.cs` with `byte[]? RowVersion`).
- [ ] 2.2 Add `src/TMS.Api/Features/Teams/GetTeamAssigneesHandler.cs` and `GET {teamId}/assignees` action on `TeamsController` (`Policies.TeamParticipant`; keep `GET {teamId}/members` locked to `AdminOrSuperAdmin`).
- [ ] 2.3 Add `src/TMS.Api/Features/Tasks/GetTeamTasksHandler.cs` (3 flat queries: whole-team `statusCounts`, filtered `totalCount`, paginated `items` with `Title`-only search, default `sortBy=dueDate`/`sortDir=asc`, invalid values falling back to defaults, `NULL` `DueDate` last, semantic sort `High > Medium > Low` / `ToDo < InProgress < Done`, `.ThenBy(t => t.Id)`, and inactive-safe user email joins).
- [ ] 2.4 Add `TasksController.cs` and 3 write handlers (each wrapped in a `READ COMMITTED` transaction locking `Teams` first via `TeamAccessHelper.LockTeamAsync`), and register all handlers in `Program.cs`:
  - `CreateTaskHandler.cs` (`POST`, trims `Title`/`Description`, forces `ToDo`, validates `ValidAssigneePool` → `422`, returns `201 TaskDto`).
  - `UpdateTaskHandler.cs` (`PUT`, validates `byte[]? RowVersion` `Length != 8` → `400`, skips `ValidAssigneePool` when `assigneeId` unchanged, allows clearing `assigneeId`/`dueDate` to `null`, ignores extra `status` JSON, returns `200 TaskDto`).
  - `UpdateTaskStatusHandler.cs` (`PATCH /status`, validates `byte[]? RowVersion` `Length != 8` → `400`, strict `TaskAssigneeOnly` across all 4 roles, checks `RowVersion.SequenceEqual` before no-op guard → `409`, identical status returns `200` untouched, updates `LastStatusChanged*` on real change).

## 3. Backend Tests (G1, G2)

- [ ] 3.1 Update `tests/TMS.Api.Tests/SchemaAndFilterTests.cs`: assert 10 FKs (`9` `Restrict` + `1` `Cascade`), add `LastStatusChangedFrom` to `Schema_EnumColumns_AreNvarchar32`, and add `IX_Tasks_LastStatusChangedById` to `Schema_Indexes_AllSevenDocumentedIndexesExist` (rename or update assertion).
- [ ] 3.2 Add `tests/TMS.Api.Tests/TasksIntegrationTests.cs` covering:
  - Baseline claim policy: `Admin` passes without `admin_id` claim; `Standard` missing `admin_id` gets `403`.
  - Precedence & isolation: cross-Admin `teamId` → `404`; non-member `Standard` and `Member` writes → `403` (before task lookup); soft-deleted (seeded directly via `DeletedAt` in DB) and wrong-team `taskId` → `404`; `FromSqlInterpolated` + EF `"Admin"` filter composition (`404`).
  - `GET /api/teams/{teamId}/assignees` (`TeamLead` gets `200` sorted `TeamLead → Member → Admin → SuperAdmin` then `Email`, inactive excluded) vs `GET /api/teams/{teamId}/members` (`403` for `Standard`).
  - `GET /api/teams/{teamId}/tasks`: filters, `Title`-only search, invalid `sortBy`/`sortDir` fallback to `dueDate`/`asc`, `NULL` `DueDate` last, semantic sort + `.ThenBy(t => t.Id)`, pagination, whole-team `statusCounts`, ignored `?adminId`.
  - `POST /api/teams/{teamId}/tasks`: forces `ToDo`, whitespace `Title` (`400`), `Description` trim, invalid/inactive/other-team/cross-Admin `assigneeId` (`422`).
  - `PUT /api/teams/{teamId}/tasks/{taskId}`: whitespace `Title` (`400`), reassignment/`null` clearing for `assigneeId` and `dueDate`, cross-Admin `assigneeId` (`422`), ignored extra `status`, unchanged `Done` historical assignee edit (`200`), bad `rowVersion` (`400`), stale `rowVersion` (`409`).
  - `PATCH /api/teams/{teamId}/tasks/{taskId}/status`: strict `TaskAssigneeOnly` across all 4 roles, unassigned (`403`), invalid enum (`400`), bad `rowVersion` (`400`), stale-before-no-op (`409`), identical status no-op (`200` untouched), attribution persisted on real change.
  - Multi-`SuperAdmin` schema regression stays passing.

## 4. Frontend Layout, Routing & Task Hub UI (G3, G4, G5, G7)

- [ ] 4.1 Add Phase 3 interfaces (`rowVersion: string`) to `src/TMS.Web/src/types/api.ts` and URL helper `src/TMS.Web/src/lib/adminFilter.ts` (`parseAdminIdParam`, `withAdminId`).
- [ ] 4.2 Update `src/TMS.Web/src/features/auth/AuthGuard.tsx` to allow `/^\/teams\/[^/]+\/tasks$/` for all authenticated roles; update `src/TMS.Web/src/App.tsx` (`/teams/:teamId/tasks`, `/team-lead`, and `/member` mounting `TaskTablePage`); delete `src/TMS.Web/src/features/teams/StandardWorkspace.tsx`.
- [ ] 4.3 Add required `src/TMS.Web/src/components/SidebarNav.tsx` and rebuild `src/TMS.Web/src/components/DashboardLayout.tsx` (under ~150 lines each):
  - `SidebarNav`: stacks above main content below `md`, fixed `w-64` at `md+`; renders `TEAMS` list (`enabled: Boolean(user) && !user.mustChangePassword`, flat API order), `MANAGE` (`Teams & Users`), `SYSTEM` (`Admins`). No `Live Sync` badge, no `Trash` link.
  - Top bar: `SuperAdmin`-only `Admin` filter `Select` (`"all"` sentinel → `undefined`) synced to `?adminId=...`, redirecting off `/teams/:teamId/tasks` to `/teams` when changed.
- [ ] 4.4 Remove local `adminFilter` state/dropdown from `src/TMS.Web/src/features/teams/TeamManagementPage.tsx` (read `?adminId=...` via `useSearchParams()`); add `"View tasks"` link in `TeamsPanel.tsx` preserving `?adminId=...`; extend `useReassignTeam` in `src/TMS.Web/src/features/super-admin/useAdmins.ts` to invalidate `["team-tasks", variables.teamId]` and `["team-assignees", variables.teamId]`.
- [ ] 4.5 Add `src/TMS.Web/src/features/tasks/useTeamTasks.ts` (`enabled: Boolean(teamId)`, scoped `placeholderData` strictly for same `teamId`, `409` invalidation, `ApiError` typing, no `onMutate`), `StatusDropdown.tsx` (UI labels `"To Do"`/`"In Progress"`/`"Done"`, disabled when `task.assigneeId !== currentUserId || mutation.isPending`, `onError` callback), and `TaskFormModal.tsx` (Create/Edit/Reassign from `/assignees`, `"unassigned"` sentinel → `null`, default `Priority = "Medium"`, `<input type="date">` → ISO UTC midnight or `null`, client validation, NO `Status` dropdown, `400`/`409`/`422` `ApiError` display, refetch on `409`).
- [ ] 4.6 Add required `src/TMS.Web/src/features/tasks/TaskFiltersBar.tsx` (`"all"` sentinels → `undefined`, `Title` search, `"My Tasks"` toggle, `"Clear filters"`, role-gated `"+ New Task"`, resets `page` to `1`).
- [ ] 4.7 Add `src/TMS.Web/src/features/tasks/TaskTablePage.tsx` (under ~150 lines; static `const features = tableFeatures({})`, TanStack Table v9 `useTable` + `table.FlexRender`, columns `Title`/`Status`/`Priority`/`Assignee`/`Due Date`/`Last Status Change`/`Actions`, `teamsQuery.isPending`/`isError` states before `0 teams` empty state, direct API fetch + inline `404`/`403` alert, whole-team `statusCounts` chips, pagination, `"<email> changed <from> → <status> at <time>"`, `activeTeam?.leadUserId` role gating, Brand Kit tokens).

## 5. Frontend Tests (G3, G4)

- [ ] 5.1 Delete `src/TMS.Web/src/__tests__/components/StandardWorkspace.test.tsx`.
- [ ] 5.2 Update existing suites:
  - `src/TMS.Web/src/__tests__/features/auth/DashboardLayoutLogout.test.tsx`: mock `GET /api/teams`, assert `SidebarNav` sections and absence of `Live Sync`/`Trash`.
  - `src/TMS.Web/src/__tests__/features/auth/AuthGuard.test.tsx`: allow `/teams/:teamId/tasks`.
  - `src/TMS.Web/src/__tests__/features/teams/TeamManagementPage.test.tsx`: wrap in `<MemoryRouter>`, replace non-UUID `"a2"` fixture with a valid UUID, remove `"Filter by Admin"` combobox check, assert `?adminId=...` URL filtering.
- [ ] 5.3 Add new suites under `src/TMS.Web/src/__tests__/features/tasks/`:
  - `useTeamTasks.test.ts`: query keys, `enabled: Boolean(teamId)`, same-team scoped `placeholderData`, `409` invalidation, `useTeamAssignees`.
  - `TaskTablePage.test.tsx`: `statusCounts`, filters, `"My Tasks"`, pagination, empty states (`0 teams`, `0 filtered rows`), `teamsQuery` loading/error states, attribution `"<email> changed <from> → <status> at <time>"`, hidden `+ New Task`/`Edit` for `Member`.
  - `TaskFormModal.test.tsx`: Create/Edit/Reassign with `"unassigned"` sentinel, no `Status` dropdown, default `Medium`, validation, `400`/`409`/`422` `ApiError` display.
  - `StatusDropdown.test.tsx`: disabled when non-assignee or `isPending`, UI status labels, `onError` callback on `403`/`409`.

## 6. Verification & Doc Sync (G6, G8)

- [ ] 6.1 Run manual live browser walkthrough (`G6`) across all 4 roles using illustrative test accounts (`SuperAdmin`, `Admin A`, `Admin B`, `TeamLead`, `Member`, `Bob`, `Team A/B/C`) after implementation.
- [x] 6.2 Update `Documents/data_models_and_er_diagrams.md` (`LastStatusChanged*`, `IX_Tasks_LastStatusChangedById`), `Documents/feature_specifications.md` (`GET /api/teams/{teamId}/assignees`, `statusCounts`, `LastStatusChangedById`/`LastStatusChangedAt`/`LastStatusChangedFrom`), and `Documents/architecture_decisions_and_folder_structure.md` (`GET /api/teams/{teamId}/assignees`, `statusCounts`, `LastStatusChangedById`, `TeamAccessHelper`).

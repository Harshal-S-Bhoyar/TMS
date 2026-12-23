# Tasks

## 1. Database Migration, Policies & Shared Helpers (G1, G2, G7)

- [x] 1.1 Add `LastStatusChangedById`, `LastStatusChangedAt`, `LastStatusChangedFrom`, and `LastStatusChangedBy` navigation to `src/TMS.Api/Common/Data/Entities/TaskItem.cs`; configure FK (`DeleteBehavior.Restrict`), `nvarchar(32)` conversion, and filtered index `IX_Tasks_LastStatusChangedById` in `src/TMS.Api/Common/Data/AppDbContext.cs`.
- [x] 1.2 Generate EF Core migration `AddTaskLastStatusChange` in `src/TMS.Api/Common/Data/Migrations/`.
- [x] 1.3 Add `TeamParticipant`, `TeamLeadOrHigher`, and `TaskAssigneeOnly` constants to `src/TMS.Api/Common/Auth/Policies.cs` and register baseline claim policies in `src/TMS.Api/Program.cs` (requiring `admin_id` claim **only** when `Role == SystemRole.Standard`, never for `Admin`; `401` unauthenticated, `403` invalid/missing claims).
- [x] 1.4 Implement `src/TMS.Api/Common/Auth/TeamAccessHelper.cs` (`LockTeamAsync` requiring caller-opened transaction, `GetTeamAccessAsync` returning `404` for missing/cross-Admin `teamId` and `403` for in-scope denial) and register scoped in `Program.cs`.
- [x] 1.5 Implement `src/TMS.Api/Common/Auth/ValidAssigneePool.cs` (`IsValidAssigneeAsync` with explicit `Standard && AdminId == teamAdminId`, `Admin`, and `SuperAdmin` branches; `GetAssignableUsersAsync` ordered `TeamLead → Member → Admin → SuperAdmin`, then `Email`) and register scoped in `Program.cs`. *(baseline; updated by 7.2)*

## 2. Assignees & Tasks REST API (G1, G2, G7)

- [x] 2.1 Add DTOs in `src/TMS.Api/DTOs/Teams/AssigneeOptionDto.cs` and `src/TMS.Api/DTOs/Tasks/` (`TaskStatusCountsDto.cs`, `TaskDto.cs`, `PagedTasksDto.cs`, `CreateTaskRequest.cs`, `UpdateTaskRequest.cs`, `UpdateTaskStatusRequest.cs` with `byte[]? RowVersion`).
- [x] 2.2 Add `src/TMS.Api/Features/Teams/GetTeamAssigneesHandler.cs` and `GET {teamId}/assignees` action on `TeamsController` (`Policies.TeamParticipant`; keep `GET {teamId}/members` locked to `AdminOrSuperAdmin`).
- [x] 2.3 Add `src/TMS.Api/Features/Tasks/GetTeamTasksHandler.cs` (3 flat queries: whole-team `statusCounts`, filtered `totalCount`, paginated `items` with `Title`-only search, default `sortBy=dueDate`/`sortDir=asc`, invalid values falling back to defaults, `NULL` `DueDate` last, semantic sort `High > Medium > Low` / `ToDo < InProgress < Done`, `.ThenBy(t => t.Id)`, and inactive-safe user email joins).
- [x] 2.4 Add `TasksController.cs` and 3 write handlers (each wrapped in a `READ COMMITTED` transaction locking `Teams` first via `TeamAccessHelper.LockTeamAsync`), and register all handlers in `Program.cs`:
  - `CreateTaskHandler.cs` (`POST`, trims `Title`/`Description`, forces `ToDo`, validates `ValidAssigneePool` → `422`, returns `201 TaskDto`).
  - `UpdateTaskHandler.cs` (`PUT`, validates `byte[]? RowVersion` `Length != 8` → `400`, skips `ValidAssigneePool` when `assigneeId` unchanged, allows clearing `assigneeId`/`dueDate` to `null`, ignores extra `status` JSON, returns `200 TaskDto`).
  - `UpdateTaskStatusHandler.cs` (`PATCH /status`, validates `byte[]? RowVersion` `Length != 8` → `400`, strict `TaskAssigneeOnly` across all 4 roles, checks `RowVersion.SequenceEqual` before no-op guard → `409`, identical status returns `200` untouched, updates `LastStatusChanged*` on real change).

## 3. Backend Tests (G1, G2)

- [x] 3.1 Update `tests/TMS.Api.Tests/SchemaAndFilterTests.cs`: assert 10 FKs (`9` `Restrict` + `1` `Cascade`), add `LastStatusChangedFrom` to `Schema_EnumColumns_AreNvarchar32`, and add `IX_Tasks_LastStatusChangedById` to `Schema_Indexes_AllEightDocumentedIndexesExist` (renamed from `AllSeven`; updated to `AllNine` in 7.6).
- [x] 3.2 Add `tests/TMS.Api.Tests/TasksIntegrationTests.cs` covering:
  - Baseline claim policy: `Admin` passes without `admin_id` claim; `Standard` missing `admin_id` gets `403`.
  - Precedence & isolation: cross-Admin `teamId` → `404`; non-member `Standard` and `Member` writes → `403` (before task lookup); soft-deleted (seeded directly via `DeletedAt` in DB) and wrong-team `taskId` → `404`; `FromSqlInterpolated` + EF `"Admin"` filter composition (`404`).
  - `GET /api/teams/{teamId}/assignees` (`TeamLead` gets `200` sorted `TeamLead → Member → Admin → SuperAdmin` then `Email`, inactive excluded) vs `GET /api/teams/{teamId}/members` (`403` for `Standard`). *(baseline; updated by 7.6)*
  - `GET /api/teams/{teamId}/tasks`: filters, `Title`-only search, invalid `sortBy`/`sortDir` fallback to `dueDate`/`asc`, `NULL` `DueDate` last, semantic sort + `.ThenBy(t => t.Id)`, pagination, whole-team `statusCounts`, ignored `?adminId`.
  - `POST /api/teams/{teamId}/tasks`: forces `ToDo`, whitespace `Title` (`400`), `Description` trim, invalid/inactive/other-team/cross-Admin `assigneeId` (`422`).
  - `PUT /api/teams/{teamId}/tasks/{taskId}`: whitespace `Title` (`400`), reassignment/`null` clearing for `assigneeId` and `dueDate`, cross-Admin `assigneeId` (`422`), ignored extra `status`, unchanged `Done` historical assignee edit (`200`), bad `rowVersion` (`400`), stale `rowVersion` (`409`).
  - `PATCH /api/teams/{teamId}/tasks/{taskId}/status`: strict `TaskAssigneeOnly` across all 4 roles, unassigned (`403`), invalid enum (`400`), bad `rowVersion` (`400`), stale-before-no-op (`409`), identical status no-op (`200` untouched), attribution persisted on real change.
  - Multi-`SuperAdmin` schema regression stays passing. *(baseline; superseded by 7.1 & 7.6)*

## 4. Frontend Layout, Routing & Task Hub UI (G3, G4, G5, G7)

- [x] 4.1 Add Phase 3 interfaces (`rowVersion: string`) to `src/TMS.Web/src/types/api.ts` and URL helper `src/TMS.Web/src/lib/adminFilter.ts` (`parseAdminIdParam`, `withAdminId`).
- [x] 4.2 Update `src/TMS.Web/src/features/auth/AuthGuard.tsx` to allow `/^\/teams\/[^/]+\/tasks$/` for all authenticated roles; update `src/TMS.Web/src/App.tsx` (`/teams/:teamId/tasks`, `/team-lead`, and `/member` mounting `TaskTablePage`); delete `src/TMS.Web/src/features/teams/StandardWorkspace.tsx`.
- [x] 4.3 Add required `src/TMS.Web/src/components/SidebarNav.tsx` and rebuild `src/TMS.Web/src/components/DashboardLayout.tsx` (under ~150 lines each):
  - `SidebarNav`: stacks above main content below `md`, fixed `w-64` at `md+`; renders `TEAMS` list (`enabled: Boolean(user) && !user.mustChangePassword`, flat API order), `MANAGE` (`Teams & Users`), `SYSTEM` (`Admins`). No `Live Sync` badge, no `Trash` link.
  - Top bar: `SuperAdmin`-only `Admin` filter `Select` (`"all"` sentinel → `undefined`) synced to `?adminId=...`, redirecting off `/teams/:teamId/tasks` to `/teams` when changed.
- [x] 4.4 Remove local `adminFilter` state/dropdown from `src/TMS.Web/src/features/teams/TeamManagementPage.tsx` (read `?adminId=...` via `useSearchParams()`); add `"View tasks"` link in `TeamsPanel.tsx` preserving `?adminId=...`; extend `useReassignTeam` in `src/TMS.Web/src/features/super-admin/useAdmins.ts` to invalidate `["team-tasks", variables.teamId]` and `["team-assignees", variables.teamId]`.
- [x] 4.5 Add `src/TMS.Web/src/features/tasks/useTeamTasks.ts` (`enabled: Boolean(teamId)`, scoped `placeholderData` strictly for same `teamId`, `409` invalidation, `ApiError` typing, no `onMutate`), `StatusDropdown.tsx` (UI labels `"To Do"`/`"In Progress"`/`"Done"`, disabled when `task.assigneeId !== currentUserId || mutation.isPending`, `onError` callback), and `TaskFormModal.tsx` (Create/Edit/Reassign from `/assignees`, `"unassigned"` sentinel → `null`, default `Priority = "Medium"`, `<input type="date">` → ISO UTC midnight or `null`, client validation, NO `Status` dropdown, `400`/`409`/`422` `ApiError` display, refetch on `409`). *(baseline; `useTeamAssignees` updated by 7.5)*
- [x] 4.6 Add required `src/TMS.Web/src/features/tasks/TaskFiltersBar.tsx` (`"all"` sentinels → `undefined`, `Title` search, `"My Tasks"` toggle, `"Clear filters"`, role-gated `"+ New Task"`, resets `page` to `1`).
- [x] 4.7 Add `src/TMS.Web/src/features/tasks/TaskTablePage.tsx` (static `const features = tableFeatures({})`, TanStack Table v9 `useTable` + `table.FlexRender`, columns `Title`/`Status`/`Priority`/`Assignee`/`Due Date`/`Last Status Change`/`Actions`, `teamsQuery.isPending`/`isError` states before `0 teams` empty state, direct API fetch + inline `404`/`403` alert, whole-team `statusCounts` chips, pagination, `"<email> changed <from> → <status> at <time>"`, `activeTeam?.leadUserId` role gating, Brand Kit tokens). *(Currently 301 lines; ceiling exception noted in 7.5.)*

## 5. Frontend Tests (G3, G4)

- [x] 5.1 Delete `src/TMS.Web/src/__tests__/components/StandardWorkspace.test.tsx`.
- [x] 5.2 Update existing suites:
  - `src/TMS.Web/src/__tests__/features/auth/DashboardLayoutLogout.test.tsx`: mock `GET /api/teams`, assert `SidebarNav` sections and absence of `Live Sync`/`Trash`.
  - `src/TMS.Web/src/__tests__/features/auth/AuthGuard.test.tsx`: allow `/teams/:teamId/tasks`.
  - `src/TMS.Web/src/__tests__/features/teams/TeamManagementPage.test.tsx`: wrap in `<MemoryRouter>`, replace non-UUID `"a2"` fixture with a valid UUID, remove `"Filter by Admin"` combobox check, assert `?adminId=...` URL filtering.
- [x] 5.3 Add new suites under `src/TMS.Web/src/__tests__/features/tasks/`:
  - `useTeamTasks.test.ts`: query keys, `enabled: Boolean(teamId)`, same-team scoped `placeholderData`, `409` invalidation, `useTeamAssignees`.
  - `TaskTablePage.test.tsx`: `statusCounts`, filters, `"My Tasks"`, pagination, empty states (`0 teams`, `0 filtered rows`), `teamsQuery` loading/error states, attribution `"<email> changed <from> → <status> at <time>"`, hidden `+ New Task`/`Edit` for `Member`.
  - `TaskFormModal.test.tsx`: Create/Edit/Reassign with `"unassigned"` sentinel, no `Status` dropdown, default `Medium`, validation, `400`/`409`/`422` `ApiError` display.
  - `StatusDropdown.test.tsx`: disabled when non-assignee or `isPending`, UI status labels, `onError` callback on `403`/`409`.

## 6. Verification & Doc Sync (G6, G8)

- [x] 6.1 Run manual live browser walkthrough (`G6`) across all 4 roles using illustrative test accounts (`SuperAdmin`, `Admin A`, `Admin B`, `TeamLead`, `Member`, `Bob`, `Team A/B/C`) — *(confirmed by user)*.
- [x] 6.2 Update `Documents/data_models_and_er_diagrams.md` (`LastStatusChanged*`, `IX_Tasks_LastStatusChangedById`), `Documents/feature_specifications.md` (`GET /api/teams/{teamId}/assignees`, `statusCounts`, `LastStatusChangedById`/`LastStatusChangedAt`/`LastStatusChangedFrom`), and `Documents/architecture_decisions_and_folder_structure.md` (`GET /api/teams/{teamId}/assignees`, `statusCounts`, `LastStatusChangedById`, `TeamAccessHelper`). *(baseline; amendment updates in 7.8)*

## 7. Amendment: Single `SuperAdmin` & Role-Scoped Assignee Hierarchy (G1–G5, G8–G11)

*(Run per-task gates in parentheses; re-verify `G1`–`G5`, `G8` and complete `G6` walkthrough after Section 7 finishes.)*

- [x] 7.1 *(G9, G1)* Add `UX_Users_SingleSuperAdmin` filtered unique index (`WHERE [Role] = 'SuperAdmin'`) to `src/TMS.Api/Common/Data/AppDbContext.cs` and generate index-only EF Core migration `AddSingleSuperAdminIndex` in `src/TMS.Api/Common/Data/Migrations/` (no auto-delete; `Tasks.*` FKs use `DeleteBehavior.Restrict`). Pre-step: run `SELECT COUNT(*) FROM Users WHERE Role = 'SuperAdmin'` on dev/prod DBs (if `> 1`, stop and reassign tasks / manually reconcile before migrating); drop/recreate `TMS_Test` before `dotnet test` (e.g., `dotnet ef database drop --force` with `TMS_Test` connection string or run `SchemaAndFilterTests` first).
- [x] 7.2 *(G10, G1)* Update `src/TMS.Api/Common/Auth/ValidAssigneePool.cs`:
  - `IsValidAssigneeAsync(AppDbContext db, Guid teamId, Guid teamAdminId, SystemRole callerRole, Guid assigneeId, CancellationToken ct)`: remove `SuperAdmin` branch; allow `u.Id == teamAdminId && u.Role == SystemRole.Admin && u.IsActive` only when `callerRole == SystemRole.Admin || callerRole == SystemRole.SuperAdmin`.
  - `GetAssignableUsersAsync(AppDbContext db, Guid teamId, Guid teamAdminId, bool includeAdmin, CancellationToken ct)`: remove `SuperAdmin` query; query owning `Admin` via `FirstOrDefaultAsync(u => u.Id == teamAdminId && u.Role == SystemRole.Admin && u.IsActive, ct)` only when `includeAdmin` is `true`; simplify private `RoleSortOrder` to 2 `if` blocks + fallback `return 3;` (`TeamLead` → 1, `Member` → 2, `Admin` → 3).
- [x] 7.3 *(G10, G1)* Update `src/TMS.Api/Features/Teams/TeamsController.cs` (`[FromQuery] bool forFilter = false`) and `src/TMS.Api/Features/Teams/GetTeamAssigneesHandler.cs` (add `using TMS.Api.Common.Data.Entities;`, update signature to `HandleAsync(Guid teamId, bool forFilter, CancellationToken ct)`): add defensive non-null guard `if (!_currentUser.Role.HasValue)` returning `Result.Fail<List<AssigneeOptionDto>>(403, "Missing role claim.")`, declare `SystemRole role = _currentUser.Role.Value;`, and compute `bool includeAdmin = forFilter || role == SystemRole.Admin || role == SystemRole.SuperAdmin;`.
- [x] 7.4 *(G10, G1)* Update `src/TMS.Api/Features/Tasks/CreateTaskHandler.cs` and `src/TMS.Api/Features/Tasks/UpdateTaskHandler.cs`:
  - `CreateTaskHandler.cs`: move `!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue` guard directly after `!accessResult.Value.IsLeadOrHigher` (`:87`, before `IsValidAssigneeAsync`); pass `_currentUser.Role.Value`.
  - `UpdateTaskHandler.cs`: place defensive `!_currentUser.Role.HasValue` guard directly after `!accessResult.Value.IsLeadOrHigher` (`:95`, before task lookup); move `RowVersion.SequenceEqual` (`409`) **before** `IsValidAssigneeAsync` (`422`); update stale comment at line `125`; pass `_currentUser.Role.Value`; keep skipping `IsValidAssigneeAsync` when `request.AssigneeId == task.AssigneeId`.
- [x] 7.5 *(G11, G3, G5)* Update frontend assignee queries *(accept pre-existing 301-line ceiling on `TaskTablePage.tsx` to keep amendment diff minimal)*:
  - `src/TMS.Web/src/features/tasks/useTeamTasks.ts`: change signature to `useTeamAssignees(teamId?: string, forFilter = false, enabled = true)`, query key `["team-assignees", teamId ?? "", forFilter ? "filter" : "assign"]`, append `?forFilter=true` only when `forFilter` is `true`, and set `enabled: Boolean(teamId) && enabled`.
  - `src/TMS.Web/src/features/tasks/TaskTablePage.tsx`: inside child component `TeamTasksView` (hoisting `activeTeam` / `canManageTasks` above `assignQuery`), call both hooks **unconditionally** on every render (Rules of Hooks):
    - `assignQuery = useTeamAssignees(teamId, false, hasUser && (isAdminOrSuperAdmin || (canManageTasks && modalOpen)))`
    - `filterOnlyQuery = useTeamAssignees(teamId, true, hasUser && !isAdminOrSuperAdmin)`
    - `filterAssigneesQuery = isAdminOrSuperAdmin ? assignQuery : filterOnlyQuery` (wired to `TaskFiltersBar`)
    - `modalAssigneesQuery = assignQuery` (wired to `TaskFormModal`).
- [x] 7.6 *(G9, G10, G2)* Update backend tests:
  - `tests/TMS.Api.Tests/SchemaAndFilterTests.cs`: rename `Schema_Indexes_AllEightDocumentedIndexesExist` (`:133`) to `Schema_Indexes_AllNineDocumentedIndexesExist`, assert `UX_Users_SingleSuperAdmin` has `is_unique = true` and `has_filter = true`, and add `User_SecondSuperAdmin_ThrowsDbUpdateException`.
  - `tests/TMS.Api.Tests/GovernanceIntegrationTests.cs`: add `using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;` (avoids `CS0104` with `Microsoft.AspNetCore.Identity`); in `SeedUserAsync`, reuse any existing `SuperAdmin` (leaving `Email` unchanged, updating `PasswordHash`, `IsActive`, `MustChangePassword`, `SecurityStamp`) and call `scope.ServiceProvider.GetRequiredService<SecurityStampValidator>().Evict(existing.Id)` (instance method, not static). In `Users_ResetPassword_EnforcesBoundariesAndEvictsOldCookie` (`:406-407, :488, :495-497`), remove `otherSuperAdmin`, update line `488` comment, and remove its `403` assertion (line `498` is `inactiveAdmin` `422` — keep it).
  - `tests/TMS.Api.Tests/AuthIntegrationTests.cs`: add defensive `SuperAdmin` reuse in `SeedUserAsync` (`:254-295`, applying `isActive` and `mustChangePassword` params + `Evict`; alias already exists at `:33`). In `SuperAdminSeeder_WeakPassword_ThrowsWithoutLeakingPassword` (`:1574-1601`), remove `PasswordResetOtps` `ExecuteDeleteAsync()` (`:1580-1582`) and replace `Users` delete (`:1583-1585`) with `ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, SystemRole.Admin))` inside the rolled-back transaction (avoids SQL FK error `547`).
  - `tests/TMS.Api.Tests/TasksIntegrationTests.cs`: add `SecurityStampValidator` alias + `SuperAdmin` reuse/`Evict` in `SeedUserAsync` (`:622-650`). Update `AssigneesAndIsolation_EnforcePrecedenceOrderingAndMembersLock` (`:149-162`) to assert `SuperAdmin` is absent, `TeamLead` default excludes `Admin`, and `?forFilter=true` includes `Admin` (still no `SuperAdmin`). Add `AssigneeHierarchy_EnforcesRoleScopeFilterAndUnchangedEdit` covering: `adminA`, `superAdmin`, `leadA`, and `memberA` on both default and `?forFilter=true`; `SuperAdmin` rejected (`422`) on `POST`/`PUT` for all callers; `TeamLead` assigning/reassigning to `Admin` (`422`); `TeamLead` editing title of existing `Admin`-assigned task (`200`); `TeamLead` reassigning away to `Member`/`null` (`200`); stale `rowVersion` on `Admin`-assigned task (`409`, not `422`); `Admin`/`SuperAdmin` assigning to owning `Admin` (`201`/`200`).
- [x] 7.7 *(G11, G3, G4)* Update `src/TMS.Web/src/__tests__/features/tasks/useTeamTasks.test.ts` and `src/TMS.Web/src/__tests__/features/tasks/TaskTablePage.test.tsx` to inspect `new URL(request.url).searchParams.get("forFilter")` in MSW handlers (include literal `forFilter` in the `it(...)` test titles so `G11` `--reporter=verbose` matches): assert `TeamLead` sends `?forFilter=true` for `TaskFiltersBar` and omits it for `TaskFormModal`, `Admin`/`SuperAdmin` send 1 call omitting it, and `Member` sends 1 call with `?forFilter=true`. Run `TaskFormModal.test.tsx` in `G11` for regression verification (no mock change expected).
- [x] 7.8 *(G8)* Sync all 9 baseline docs (`AGENTS.md` is a wrapper needing no edit):
  - `Documents/project_rules.md` (`:72`: remove `SuperAdmin` from Valid Assignee Pool, document `UX_Users_SingleSuperAdmin` single `SuperAdmin` & role-scoped pool).
  - `project_context.md` (`:19` Valid Assignee Pool without `Super Admin`, `:29` single `SuperAdmin` rule — leave `:28` Admin rule intact).
  - `Documents/data_models_and_er_diagrams.md` (`:185`, `:204`, `:261`, §4: remove `>1 active SuperAdmin`, `SuperAdmin`-assigned, and `User/SuperAdmin deactivation` wording; add `UX_Users_SingleSuperAdmin`).
  - `Documents/feature_specifications.md` (`:176`, `:243`, `:340`, `:353`, `:359`, `:363`, `:365`: role-scoped pool, `?forFilter=true`, single `SuperAdmin`).
  - `Documents/architecture_decisions_and_folder_structure.md` (`:158`, `:180`, `:185`: `?forFilter=true`, single `SuperAdmin`, `TeamLead → Member → Admin`).
  - `Documents/development_plan.md` (`:63`, `:97`, `:106`, `:119`: role-scoped pool, single `SuperAdmin` seeder/deactivation wording).
  - `Documents/prd_and_brd.md` (`:37`, `:43`, `:51`: role-scoped pool, single `SuperAdmin` wording — leave `:42` Admin rule intact).
  - `Documents/ui_wireframes.md` (`:83`, `:101`, `:164`: note `My Tasks` hidden for `SuperAdmin`, role-scoped `Assignee` dropdown, single `SuperAdmin`).
  - `Documents/user_flows_and_user_stories.md` (`:37`, `:39`, `:110`, `:121`: remove `Last SuperAdmin` / `incl. all Teams for SuperAdmin` / `>1 active` wording; note role-scoped pool).

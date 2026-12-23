# TMS Phase 3 Design Spec — Task CRUD, Reassignment, Concurrency & Unified Task Hub

## 1. Grounding & Terminology

### 1.1 Terminology, Role Model & Contract Glossary
- Use **`cross-Admin`** (not `cross-silo`), **`in-scope`** (not `valid-silo`), and **`filtered by "Admin"`** (not `silo-filtered`) across all Phase 3 docs.
- Use backticked identifiers for enum/code tokens (`` `SuperAdmin` ``, `` `Admin` ``, `` `Standard` ``, `` `TeamLead` ``, `` `Member` ``, `` `ToDo` ``, `` `InProgress` ``, `` `Done` ``, `` `Low` ``, `` `Medium` ``, `` `High` ``) and plain prose for UI labels (`"To Do"`, `"In Progress"`, `"Done"`).
- **Two-Enum Role Model ("all 4 roles"):** `SystemRole` has `SuperAdmin`, `Admin`, `Standard`. For `Standard` users, `TeamRole` assigns `TeamLead` or `Member` per team in `TeamMemberships`. `Admin` users have `User.AdminId == null` and no `admin_id` claim (`CurrentUser.AdminId` returns `UserId` for `Admin`).
- **EF Core Named Query Filters (`AppDbContext`) vs UI Dropdown:**
  - EF `"Admin"` filter (`AppDbContext.AdminFilter`): restricts `Teams` and `Tasks` rows to the caller's `AdminId` (disabled for `SuperAdmin`). Distinct from the top-bar UI **`Admin` filter dropdown** (`SuperAdmin` only, `?adminId=...`).
  - EF `"SoftDelete"` filter (`AppDbContext.SoftDeleteFilter`): hides `Tasks` where `DeletedAt != null`.
  - `Users` and `TeamMemberships` have **no** named query filters — handlers and helpers scope explicitly by `AdminId`, `Role`, and `IsActive`.
- **`VSA`:** Vertical Slice Architecture — thin `[ApiController]` delegating each action via `[FromServices]` to a dedicated `*Handler.cs`.
- **`rowVersion`:** SQL Server 8-byte concurrency token. On the wire, `System.Text.Json` serializes `byte[]` as a Base64 `string` (`rowVersion: string` in TypeScript).
- **`ApiError`:** `src/TMS.Web/src/lib/apiClient.ts` throws a plain `{ status, title, detail?, code? }` object (not an `Error` instance). Type mutation error states as `ApiError`.
- **Attribution format (single canonical string):** `"<email> changed <from> → <status> at <time>"` (using UI status labels and locale short date/time; `"—"` when `lastStatusChangedAt` is `null`).
- **Existing Baseline:** Built on Phase 2 commit `2ef06e9` (Phase 1 archived at `a0d85a9`), branch `phase-3-Task-CRUD-Assignment`. `GlobalExceptionHandler` maps `DbUpdateConcurrencyException` → `409` (`"Concurrent modification conflict. Please retry."` / `"The record was modified by another request. Reload and retry."`), direct/wrapped `SqlException` `2601`/`2627` → `409`, and SQL `1205` deadlock → `409`. Controllers use `new JsonStringEnumConverter(null, allowIntegerValues: false)`.
- **TanStack Table v9.3.3:** Installed in `src/TMS.Web/package.json`. Exports `useTable`, `tableFeatures`, `flexRender`, and `table.FlexRender` (NOT v8 `useReactTable`).

### 1.2 Locked Scope & Non-Goals
- **Included (`G1`–`G11` in `GATES.md`; see §5 for amendment rules):**
  - EF Core migration `AddTaskLastStatusChange` adding `LastStatusChangedById`, `LastStatusChangedAt`, `LastStatusChangedFrom` (`nvarchar(32)`) + filtered FK index on `Tasks`.
  - Baseline claim policies `TeamParticipant`, `TeamLeadOrHigher`, `TaskAssigneeOnly` in `Policies.cs` / `Program.cs` + `Common/Auth/TeamAccessHelper.cs`.
  - `Common/Auth/ValidAssigneePool.cs` + `GET /api/teams/{teamId}/assignees` (`TeamParticipant`; `GET /api/teams/{teamId}/members` stays `AdminOrSuperAdmin`). *(Role-scoped & `?forFilter=true` per §5.)*
  - `TasksController` + `GetTeamTasksHandler`, `CreateTaskHandler`, `UpdateTaskHandler`, `UpdateTaskStatusHandler`.
  - Single `SuperAdmin` filtered unique index (`UX_Users_SingleSuperAdmin`) via migration `AddSingleSuperAdminIndex` *(see §5; supersedes original multi-`SuperAdmin` baseline)*.
  - Left-sidebar `DashboardLayout.tsx` rebuild + `SidebarNav.tsx` component (`TEAMS` list, `MANAGE`, `SYSTEM`, top-bar `Admin` filter via `?adminId=...` for `SuperAdmin` only).
  - `AuthGuard.tsx` allowing `/teams/:teamId/tasks`; `/team-lead` and `/member` mounting `TaskTablePage`; `StandardWorkspace.tsx` and `StandardWorkspace.test.tsx` deleted.
  - `features/tasks/`: `useTeamTasks.ts`, `TaskTablePage.tsx`, `TaskFiltersBar.tsx`, `TaskFormModal.tsx` (no `Status` dropdown), `StatusDropdown.tsx` (enabled only for assignee; plain mutation + refetch).
  - `SchemaAndFilterTests.cs`, `GovernanceIntegrationTests.cs`, `AuthIntegrationTests.cs`, `TasksIntegrationTests.cs`, and `TeamManagementPage.test.tsx` updates + baseline doc sync across all 9 docs (`Documents/data_models_and_er_diagrams.md`, `Documents/feature_specifications.md`, `Documents/architecture_decisions_and_folder_structure.md`, `Documents/project_rules.md`, `Documents/development_plan.md`, `Documents/prd_and_brd.md`, `Documents/ui_wireframes.md`, `Documents/user_flows_and_user_stories.md`, `project_context.md`).
- **Excluded:**
  - Phase 4: `TaskHub.cs`, `ConnectionTracker.cs`, `signalr.ts`, SignalR broadcasts, `Live Sync` badge, TanStack Query `onMutate` optimistic rollback, and SignalR `JsonStringEnumConverter` alignment in `Program.cs` (`AddSignalR()` at line 41, `JsonStringEnumConverter` at line 44).
  - Phase 5: `DELETE /api/teams/{teamId}/tasks/{taskId}`, `DeleteTaskHandler`, `GetTaskTrashHandler`, `RestoreTaskHandler`, `DeactivateUserHandler`, `DeactivateAdminHandler`, Delete UI button, `TrashPage.tsx`.
  - Phase 6: covering-index `INCLUDE` tuning on `IX_Tasks_Team_Status_DueDate`.
  - Zero new npm or NuGet packages.

### 1.3 Impacted Existing Seams
- `src/TMS.Api/Common/Data/Entities/TaskItem.cs`: add 3 nullable properties + `LastStatusChangedBy` navigation property.
- `src/TMS.Api/Common/Data/AppDbContext.cs`: configure FK (`DeleteBehavior.Restrict`), `nvarchar(32)` string conversion on `LastStatusChangedFrom`, filtered FK index `IX_Tasks_LastStatusChangedById`.
- `src/TMS.Api/Common/Auth/Policies.cs`: add `TeamParticipant`, `TeamLeadOrHigher`, `TaskAssigneeOnly` constants.
- `src/TMS.Api/Program.cs`: register 3 policies + `TeamAccessHelper`, `ValidAssigneePool`, and 5 scoped handlers (`GetTeamAssigneesHandler`, `GetTeamTasksHandler`, `CreateTaskHandler`, `UpdateTaskHandler`, `UpdateTaskStatusHandler`).
- `src/TMS.Api/Features/Teams/TeamsController.cs`: add `GET {teamId}/assignees` action (`[FromQuery] bool forFilter = false`).
- `src/TMS.Api/Features/Teams/GetTeamAssigneesHandler.cs`, `src/TMS.Api/Features/Tasks/CreateTaskHandler.cs`, `src/TMS.Api/Features/Tasks/UpdateTaskHandler.cs`: role-scoped `ValidAssigneePool`, defensive role guard, `RowVersion.SequenceEqual` before `IsValidAssigneeAsync` *(§5)*.
- `tests/TMS.Api.Tests/SchemaAndFilterTests.cs`: update hardcoded FK assertion from `9` (`8` `Restrict`) to `10` (`9` `Restrict`), add `LastStatusChangedFrom` to `Schema_EnumColumns_AreNvarchar32`, add `IX_Tasks_LastStatusChangedById`, and rename index test to `Schema_Indexes_AllNineDocumentedIndexesExist` with `UX_Users_SingleSuperAdmin`.
- `tests/TMS.Api.Tests/GovernanceIntegrationTests.cs`, `AuthIntegrationTests.cs`, `TasksIntegrationTests.cs`: single-`SuperAdmin` reuse + `SecurityStampValidator` alias (already present in `AuthIntegrationTests.cs:33`) / `.Evict`, and `AssigneeHierarchy_EnforcesRoleScopeFilterAndUnchangedEdit` *(§5.5)*.
- `src/TMS.Web/src/types/api.ts`: add `AssigneeOptionDto`, `TaskStatusCountsDto`, `TaskDto`, `PagedTasksDto`, `CreateTaskRequest`, `UpdateTaskRequest`, `UpdateTaskStatusRequest` (`rowVersion: string`).
- `src/TMS.Web/src/features/auth/AuthGuard.tsx`: allow `/^\/teams\/[^/]+\/tasks$/` in `isProtectedRoleRoute` and `isRoleAllowedForPath`.
- `src/TMS.Web/src/components/DashboardLayout.tsx`: rebuild into wireframe left sidebar (extracting required `SidebarNav.tsx` so `DashboardLayout.tsx`, currently 151 lines, stays under ~150 lines) + top-bar `SuperAdmin` `Admin` filter backed by `?adminId=...`.
- `src/TMS.Web/src/features/super-admin/useAdmins.ts`: extend `useReassignTeam` `onSuccess` to also invalidate `["team-tasks", variables.teamId]` and `["team-assignees", variables.teamId]`.
- `src/TMS.Web/src/features/teams/TeamManagementPage.tsx`: remove local `adminFilter` `useState("all")` and dropdown (read `?adminId=...` via `useSearchParams()`).
- `src/TMS.Web/src/features/teams/TeamsPanel.tsx`: add `"View tasks"` link per team pointing to `/teams/${team.id}/tasks` (preserving valid `?adminId=...`).
- `src/TMS.Web/src/App.tsx`: add `/teams/:teamId/tasks`; mount `TaskTablePage` on `/team-lead` and `/member`; remove `StandardWorkspace` import.
- **Delete** `src/TMS.Web/src/features/teams/StandardWorkspace.tsx` and `src/TMS.Web/src/__tests__/components/StandardWorkspace.test.tsx` (`App.tsx` is the only importer; test asserts old placeholder copy at `/team-lead` and `/member`).
- `src/TMS.Web/src/__tests__/features/auth/DashboardLayoutLogout.test.tsx` & `AuthGuard.test.tsx`: mock `GET /api/teams` and cover `/teams/:teamId/tasks`.
- `src/TMS.Web/src/__tests__/features/teams/TeamManagementPage.test.tsx`: wrap renders in `<MemoryRouter>`, replace non-UUID `"a2"` fixture with a valid UUID, remove `"Filter by Admin"` combobox assertion, and assert URL `?adminId=...` filtering.
- `Documents/data_models_and_er_diagrams.md`, `Documents/feature_specifications.md`, `Documents/architecture_decisions_and_folder_structure.md`, `Documents/project_rules.md`, `Documents/development_plan.md`, `Documents/prd_and_brd.md`, `Documents/ui_wireframes.md`, `Documents/user_flows_and_user_stories.md`, `project_context.md`.

---

## 2. Design Decisions & Alternatives Considered

### 2.1 Interface & Architecture Comparisons

| Seam | Chosen Design | Rejected Alternative | Why Chosen |
|---|---|---|---|
| **Policies vs `404`/`403`** | Baseline claim policies (`TeamParticipant`, `TeamLeadOrHigher`, `TaskAssigneeOnly`) in `Program.cs` + single `TeamAccessHelper` inside handlers returning `404` (missing/cross-Admin) or `403` (in-scope denial) | Custom `IAuthorizationMiddlewareResultHandler` + 3 DB-querying `IAuthorizationHandler` classes | Avoids duplicate DB queries, route-string parsing, TOCTOU window, and hidden middleware `404`/`403` control flow. |
| **`RowVersion` DTO Type** | `byte[]? RowVersion` with `[Required]` + handler check `Length != 8` → `400` | `string RowVersion` + manual `Convert.TryFromBase64String` | `System.Text.Json` natively binds Base64 ↔ `byte[]` and returns `400 ProblemDetails` on malformed Base64. |
| **Write Locking** | `READ COMMITTED` transaction locking `Teams WITH (UPDLOCK, HOLDLOCK)` first (sole explicit lock; matches `RemoveTeamMemberHandler.cs:45-48`, `UpsertTeamMemberHandler.cs:62-65`, `ReassignOrphanedTeamHandler.cs:50-53`) | Unlocked `SaveChangesAsync` on task writes | Prevents `Admin` isolation corruption during concurrent team reassignment, removed-member assignees during member removal, and SQL `1205` deadlocks. |
| **No-Op `PATCH /status`** | Verify `TaskAssigneeOnly` + `RowVersion.SequenceEqual` (`409` if stale) first; if `task.Status == request.Status`, return `200 TaskDto` untouched | Short-circuit before `RowVersion`, or overwrite `LastStatusChanged*` | Stale clients still get `409`; valid identical calls never write spurious `LastStatusChanged*` updates or churn `RowVersion`. |
| **`SuperAdmin` `Admin` Filter State** | URL query param `?adminId=...` via `useSearchParams()` with strict UUID validation helper | React Context / Zustand / duplicate `useState` | Zero extra Context/deps (`project_rules.md` §4.4), survives refresh, single source of truth shared by sidebar, `TeamManagementPage`, and `TaskTablePage`. |
| **Whole-Team `statusCounts`** | 3 flat EF Core queries (`CountAsync`, paged `Select`, team-wide `GroupBy(t => t.Status)`) | Single correlated SQL subquery | Readable top-to-bottom (`project_rules.md` §3.1); unaffected by pagination or status filters. |
| **Table Library API** | Native TanStack Table v9 `useTable` + static `const features = tableFeatures({})` + `table.FlexRender` (server-side sorting/filtering/paging) | `@tanstack/react-table/legacy` `useLegacyTable` | Matches locked v9.3.3 install without relying on the legacy compatibility shim. |

---

## 3. Backend Contract & Data Model

### 3.1 Migration: `AddTaskLastStatusChange`
Add to `TaskItem.cs`:
```csharp
public Guid? LastStatusChangedById { get; set; }
public DateTimeOffset? LastStatusChangedAt { get; set; }
public WorkStatus? LastStatusChangedFrom { get; set; }
public User? LastStatusChangedBy { get; set; }
```
Configure in `AppDbContext.ConfigureTaskItem`:
- `entity.Property(x => x.LastStatusChangedFrom).HasConversion<string>().HasMaxLength(32);`
- `entity.HasOne(x => x.LastStatusChangedBy).WithMany().HasForeignKey(x => x.LastStatusChangedById).OnDelete(DeleteBehavior.Restrict);`
- `entity.HasIndex(x => x.LastStatusChangedById).HasFilter("[LastStatusChangedById] IS NOT NULL").HasDatabaseName("IX_Tasks_LastStatusChangedById");`

*(No change to `Users`, `Teams`, `TeamMemberships`, or `PasswordResetOtps`.)*

### 3.2 Authorization Policies & `TeamAccessHelper`
- `src/TMS.Api/Common/Auth/Policies.cs`: add constants `TeamParticipant`, `TeamLeadOrHigher`, `TaskAssigneeOnly`.
- `Program.cs`: register each as a baseline claim policy requiring an authenticated user (`401` if unauthenticated; `403` if claims fail) with:
  - valid `NameIdentifier` (`Guid`) and valid `Role` (`SystemRole`) claims;
  - valid `admin_id` (`Guid`) claim **only when `Role == SystemRole.Standard`**. *(Do NOT require `admin_id` for `Admin` — `Admin` has `AdminId == null` and no `admin_id` claim; `CurrentUser.AdminId` returns `UserId` for `Admin`.)*
- `src/TMS.Api/Common/Auth/TeamAccessHelper.cs` (concrete scoped helper, no interface):
  - `LockTeamAsync(AppDbContext db, Guid teamId, CancellationToken ct)`: **requires caller-opened transaction**. Runs `.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}").FirstOrDefaultAsync(ct)` so EF `"Admin"` filter composes in the outer `WHERE` (`null` → `404`). Only the `Teams` row acquires `UPDLOCK, HOLDLOCK` (per-team mutex matching Phase 2's `Teams → TeamMemberships → Tasks` lock order in `RemoveTeamMemberHandler` and `ReassignOrphanedTeamHandler`); subsequent reads of `TeamMemberships`/`Tasks` are plain EF queries inside that transaction.
  - `GetTeamAccessAsync(AppDbContext db, ICurrentUser currentUser, Guid teamId, bool forUpdate, CancellationToken ct)`:
    - Loads team (locked when `forUpdate = true`; filtered by `"Admin"`). Missing or cross-Admin → `Result.Fail(404, "Team not found.")`.
    - For `SuperAdmin` or `Admin` (already filtered by `"Admin"`): returns `TeamAccess(team, isLeadOrHigher: true)`.
    - For `Standard`: queries `TeamMemberships.AsNoTracking()` for `(teamId, userId)`. Missing → `Result.Fail(403, "You are not a member of this team.")`. Returns `TeamAccess(team, isLeadOrHigher: membership.Role == TeamRole.TeamLead)`.
- **`404` vs `403` Precedence (all task & assignee endpoints):**
  1. Missing or cross-Admin `teamId` → `404` (checked first via `TeamAccessHelper`).
  2. In-scope team, non-member `Standard` (all endpoints) or `Member` on write endpoints (`POST`, `PUT`) → `403` (before task lookup).
  3. Authorized participant, missing/soft-deleted/wrong-team `taskId` → `404`.
  4. On `PATCH /status`, unassigned task or non-assignee (`task.AssigneeId != currentUserId`, across all 4 roles) → `403`.

### 3.3 `ValidAssigneePool` (`src/TMS.Api/Common/Auth/ValidAssigneePool.cs`)
*[Baseline below; updated by §5 to remove `SuperAdmin` and scope `Admin` by caller role / `?forFilter=true`.]*
Concrete class (no interface, no caching):
- `IsValidAssigneeAsync(AppDbContext db, Guid teamId, Guid teamAdminId, Guid assigneeId, CancellationToken ct)`:
  - Single `AnyAsync` on `Users.AsNoTracking()` matching `u.Id == assigneeId && u.IsActive` AND one of:
    1. `u.Role == SystemRole.SuperAdmin` *(do NOT check `AdminId` — `SuperAdmin.AdminId` is `null`)*,
    2. `u.Role == SystemRole.Admin && u.Id == teamAdminId`, or
    3. `u.Role == SystemRole.Standard && u.AdminId == teamAdminId && db.TeamMemberships.Any(m => m.TeamId == teamId && m.UserId == u.Id)`.
- `GetAssignableUsersAsync(AppDbContext db, Guid teamId, Guid teamAdminId, CancellationToken ct)`:
  - Projects `{ UserId, Email, RoleLabel }` (`"TeamLead" | "Member" | "Admin" | "SuperAdmin"`), active users only.
  - Deterministic sort: `TeamLead → Member → Admin → SuperAdmin`, then alphabetical by `Email`.

### 3.4 DTOs (`src/TMS.Api/DTOs/Teams/` & `src/TMS.Api/DTOs/Tasks/`)
- `AssigneeOptionDto`: `Guid UserId`, `string Email`, `string RoleLabel`.
- `TaskStatusCountsDto`: `int ToDo`, `int InProgress`, `int Done`.
- `TaskDto`: `Guid Id`, `Guid TeamId`, `string Title`, `string? Description`, `WorkStatus Status`, `TaskPriority Priority`, `Guid? AssigneeId`, `string? AssigneeEmail`, `Guid CreatedById`, `string CreatedByEmail`, `DateTimeOffset? DueDate`, `DateTimeOffset CreatedAt`, `DateTimeOffset UpdatedAt`, `Guid? LastStatusChangedById`, `string? LastStatusChangedByEmail`, `WorkStatus? LastStatusChangedFrom`, `DateTimeOffset? LastStatusChangedAt`, `byte[] RowVersion`.
  - *(Email projections join `Users` regardless of `IsActive` so historical deactivated users still display on existing tasks.)*
- `PagedTasksDto`: `List<TaskDto> Items`, `int TotalCount`, `int Page`, `int PageSize`, `TaskStatusCountsDto StatusCounts`.
- `CreateTaskRequest`: `[Required, MaxLength(200)] string Title`, `[MaxLength(2000)] string? Description`, `[Required] TaskPriority? Priority`, `Guid? AssigneeId`, `DateTimeOffset? DueDate`.
- `UpdateTaskRequest`: `[Required, MaxLength(200)] string Title`, `[MaxLength(2000)] string? Description`, `[Required] TaskPriority? Priority`, `Guid? AssigneeId`, `DateTimeOffset? DueDate`, `[Required] byte[]? RowVersion`. *(Extra `"status"` JSON property is ignored by default `System.Text.Json` deserialization — never mutates `Status`.)*
- `UpdateTaskStatusRequest`: `[Required] WorkStatus? Status`, `[Required] byte[]? RowVersion`.

### 3.5 Endpoints & Handlers
1. **`GET /api/teams/{teamId}/assignees`** (`TeamsController`, `Policies.TeamParticipant`) → `GetTeamAssigneesHandler`:
   - Calls `TeamAccessHelper` (`404` missing/cross-Admin, `403` non-member `Standard`).
   - Returns `200 List<AssigneeOptionDto>` via `ValidAssigneePool.GetAssignableUsersAsync`.
   - `GET /api/teams/{teamId}/members` stays `[Authorize(Policy = Policies.AdminOrSuperAdmin)]`.
2. **`GET /api/teams/{teamId}/tasks`** (`TasksController`, `Policies.TeamParticipant`) → `GetTeamTasksHandler`:
   - Query params: `WorkStatus? status`, `TaskPriority? priority`, `Guid? assigneeId`, `string? search`, `string? sortBy`, `string? sortDir`, `int page = 1`, `int pageSize = 20`. *(Any extra `?adminId` query param is ignored by `/teams/{teamId}/*` endpoints — UI/list-only.)*
   - Clamp `page < 1 ? 1 : page`, `pageSize` clamped to `[1..100]`.
   - Sorting contract: defaults `sortBy = "dueDate"`, `sortDir = "asc"`. Case-insensitive allowlist: `sortBy` ∈ `{dueDate, priority, status, title, createdAt, updatedAt}`; `sortDir` ∈ `{asc, desc}`. Invalid values silently fall back to defaults (`dueDate` / `asc`). `NULL` `DueDate` always sorts last (`OrderBy(t => t.DueDate == null)` then `t.DueDate` asc/desc). Every sort ends with `.ThenBy(t => t.Id)`.
   - Search: trims whitespace (empty ignored); matches `t.Title.Contains(trimmed)` only. *(Unassigned-only filter is intentionally deferred; `assigneeId` filters specific users.)*
   - Check `TeamAccessHelper` (`404` missing/cross-Admin, `403` non-member `Standard`).
   - **Query 1 (`statusCounts`):** `_db.Tasks.AsNoTracking().Where(t => t.TeamId == teamId).GroupBy(t => t.Status)` → populate `{ ToDo, InProgress, Done }` defaulting missing keys to `0` (`"Admin"` + `"SoftDelete"` active).
   - **Query 2 (`totalCount`):** `filtered.CountAsync(ct)`.
   - **Query 3 (`items`):** semantic sort expressions for `priority` (`High=3, Medium=2, Low=1`) and `status` (`ToDo=1, InProgress=2, Done=3`), `.Skip((page - 1) * pageSize).Take(pageSize)`, projecting directly into `TaskDto`. *(Projecting `Description`/`CreatedAt`/`UpdatedAt`/`LastStatusChanged*` triggers key lookups on `IX_Tasks_Team_Status_DueDate`; deferred to Phase 6.)*
3. **`POST /api/teams/{teamId}/tasks`** (`TasksController`, `Policies.TeamLeadOrHigher`) → `CreateTaskHandler`:
   - Trim `Title` (whitespace-only → `400`). Trim `Description` (`""` → `null`).
   - `READ COMMITTED` transaction, lock team first (`TeamAccessHelper.GetTeamAccessAsync(..., forUpdate: true)`). Missing/cross-Admin → `404`; `!isLeadOrHigher` → `403`.
   - If `request.AssigneeId.HasValue`: check `ValidAssigneePool.IsValidAssigneeAsync`; false → `422`.
   - Insert `TaskItem` (`Id = Guid.CreateVersion7()`, `AdminId = team.AdminId`, `TeamId = teamId`, `Status = WorkStatus.ToDo`, `CreatedById = currentUserId`, `CreatedAt/UpdatedAt = now`). Commit, re-project `TaskDto`, return `201`.
4. **`PUT /api/teams/{teamId}/tasks/{taskId}`** (`TasksController`, `Policies.TeamLeadOrHigher`) → `UpdateTaskHandler`:
   - Validate `request.RowVersion.Length == 8` → `400`. Trim `Title` (whitespace-only → `400`), trim `Description` (`""` → `null`).
   - `READ COMMITTED` transaction, lock team first (`404` missing/cross-Admin, `403` if `!isLeadOrHigher`).
   - Load `TaskItem` where `t.Id == taskId && t.TeamId == teamId` (`"Admin"` + `"SoftDelete"` active). Missing/soft-deleted/wrong-team → `404`.
   - If `request.AssigneeId.HasValue && request.AssigneeId != task.AssigneeId`: check `ValidAssigneePool.IsValidAssigneeAsync`; false → `422`. *(Skipping when unchanged keeps `Done` tasks with historical inactive/removed assignees editable. Per §5, `RowVersion.SequenceEqual` `409` check runs before this validation.)*
   - Set `_db.Entry(task).Property(t => t.RowVersion).OriginalValue = request.RowVersion;`.
   - Update `Title`, `Description`, `Priority`, `AssigneeId` (nullable), `DueDate` (nullable), `UpdatedAt = DateTimeOffset.UtcNow`. Never touch `Status` or `LastStatusChanged*`.
   - Save (`DbUpdateConcurrencyException` → `GlobalExceptionHandler` `409`: `"The record was modified by another request. Reload and retry."`). Commit and return `200 TaskDto`.
5. **`PATCH /api/teams/{teamId}/tasks/{taskId}/status`** (`TasksController`, `Policies.TaskAssigneeOnly`) → `UpdateTaskStatusHandler`:
   - Validate `request.RowVersion.Length == 8` → `400`.
   - `READ COMMITTED` transaction, lock team first (`404` missing/cross-Admin, `403` non-member `Standard`).
   - Load `TaskItem` where `t.Id == taskId && t.TeamId == teamId`. Missing/soft-deleted/wrong-team → `404`.
   - Strict check across **all 4 roles**: `if (!task.AssigneeId.HasValue || task.AssigneeId.Value != currentUserId)` → rollback and `403`.
   - Explicit stale check BEFORE no-op short-circuit: `if (!task.RowVersion.SequenceEqual(request.RowVersion))` → rollback and `409` (`"The record was modified by another request. Reload and retry."`).
   - No-op check: `if (task.Status == request.Status)` → commit and return `200 TaskDto` unchanged (no spurious `LastStatusChanged*` update, no `RowVersion` bump).
   - Update `LastStatusChangedFrom = task.Status`, `LastStatusChangedById = currentUserId`, `LastStatusChangedAt = now`, `Status = request.Status.Value`, `UpdatedAt = now`.
   - Set `OriginalValue = request.RowVersion`, save, commit, and return `200 TaskDto`.

---

## 4. Frontend Design (`src/TMS.Web/`)

### 4.1 URL Filter Helper & Routing
- `src/TMS.Web/src/lib/adminFilter.ts`: `parseAdminIdParam(searchParams)` returns a valid UUID string or `undefined` (prevents malformed `?adminId=foo` from triggering API `400`); `withAdminId(path, adminId)` appends `?adminId=...` when present.
- `src/TMS.Web/src/features/auth/AuthGuard.tsx`: match `/^\/teams\/[^/]+\/tasks$/` in both `isProtectedRoleRoute` and `isRoleAllowedForPath` for all authenticated roles.
- `src/TMS.Web/src/App.tsx`:
  - Add `/teams/:teamId/tasks` → `<AuthGuard><DashboardLayout><TaskTablePage /></DashboardLayout></AuthGuard>`.
  - `/team-lead` and `/member` → `<AuthGuard><DashboardLayout><TaskTablePage /></DashboardLayout></AuthGuard>`.
  - When `teamId` param is absent: check `teamsQuery.isPending` (render loading state) and `teamsQuery.isError` (render inline error with Retry) **before** deciding `teams.length === 0` (`"You have not been assigned to any team yet."`). When `teams.length > 0`, redirect to `<Navigate to={`/teams/${teams[0].id}/tasks`} replace />` (API order).
  - Delete `StandardWorkspace.tsx` and `StandardWorkspace.test.tsx`.

### 4.2 Left-Sidebar `DashboardLayout.tsx` + Required `SidebarNav.tsx`
- Extract left sidebar into **`src/TMS.Web/src/components/SidebarNav.tsx`** so `DashboardLayout.tsx` (currently 151 lines) stays under ~150 lines.
- Layout: below `md` breakpoint, `SidebarNav` stacks cleanly above main content; at `md:` and wider, fixed `w-64` left sidebar beside main content.
- **Top bar:** TMS logo, `SuperAdmin`-only `Admin` scope `Select` (`"all"` sentinel → `undefined` `"All Admins"` + active admins list from `useAdmins(isSuperAdmin)`), current user email + role badge, `Sign Out`.
- **Switching `Admin` filter:** updates `?adminId=...`. If currently on `/teams/:teamId/tasks`, navigates to `/teams` (preserving new `?adminId=...`) so stale tasks from the previous `Admin` are not shown.
- **`SidebarNav.tsx` sections:**
  - `TEAMS`: `useTeams(selectedAdminId, Boolean(user) && !user.mustChangePassword)` (flat API-ordered list even under `"All Admins"`). Clicking a team navigates to `withAdminId('/teams/' + team.id + '/tasks', selectedAdminId)`.
  - `MANAGE` (`Admin`/`SuperAdmin`): `Teams & Users` (`withAdminId(isSuperAdmin ? "/teams" : "/admin", selectedAdminId)`). *(No `Trash` nav until Phase 5.)*
  - `SYSTEM` (`SuperAdmin`): `Admins` (`/super-admin`). *(No `Live Sync` badge until Phase 4.)*

### 4.3 `features/tasks/` Structure (all files required; each < ~150 lines)
- **`useTeamTasks.ts`**:
  - `useTeamAssignees(teamId)`: *[Baseline; updated by §5.4 to `(teamId?, forFilter = false, enabled = true)` with 3-segment query key `["team-assignees", teamId ?? "", forFilter ? "filter" : "assign"]`.]* key `["team-assignees", teamId]`, `enabled: Boolean(teamId)`, calls `GET /api/teams/{teamId}/assignees`.
  - `useTeamTasks(teamId, filters)`: key `["team-tasks", teamId, filters]`, `enabled: Boolean(teamId)`, scoped `placeholderData: (prev, prevQuery) => prevQuery?.queryKey[1] === teamId ? prev : undefined` (keeps rows during same-team filter/page changes without flashing Team A's rows during Team B navigation).
  - `useCreateTask(teamId)`, `useUpdateTask(teamId)`, `useUpdateTaskStatus(teamId)`: type errors as `ApiError`; invalidate `["team-tasks", teamId]` on success **and** on `409 Conflict` so stale `rowVersion` refreshes. **No `onMutate` optimistic rollback** (Phase 4).
- **`StatusDropdown.tsx`**:
  - Uses existing Radix-based `Select` with UI labels `"To Do"`, `"In Progress"`, `"Done"` mapped to enum values `ToDo`, `InProgress`, `Done`.
  - `disabled={task.assigneeId !== currentUserId || mutation.isPending}`.
  - Calls `useUpdateTaskStatus(teamId)` on change; invokes `onError(message)` callback for `TaskTablePage` to render `403`/`409` messages in an inline alert banner.
- **`TaskFormModal.tsx`**:
  - Uses existing `Dialog`, `Input`, `Select`, `Button`.
  - Create / Edit / Reassign modes populated from `useTeamAssignees(teamId)`. Uses non-empty Radix sentinel `"unassigned"` mapped to `null` (Radix `<Item value="">` throws at runtime).
  - **NO `Status` dropdown** anywhere in this modal.
  - Defaults: `Priority` defaults to `"Medium"` on Create.
  - `DueDate`: `<input type="date">`, submitted as ISO UTC midnight (`YYYY-MM-DDT00:00:00Z`) or `null` when empty, displayed in table as locale short date (`"—"` when `null`).
  - Client-side validation: required non-whitespace `Title` (max `200`), `Description` (max `2000`), inline error text; surfaces `400`/`409`/`422` `ProblemDetails` (`ApiError`) in modal alert; refetches on `409`. Existing `(Not in team)` fallback label renders for a task whose current `assigneeId` is absent from the loaded assignable list (retained per §5.1).
- **`TaskFiltersBar.tsx`** (required):
  - Search input (`Title` only; resets `page` to `1` on change).
  - `Status` `Select` (`"all"` sentinel → `undefined`; UI labels `"To Do"`, `"In Progress"`, `"Done"`).
  - `Priority` `Select` (`"all"` sentinel → `undefined`).
  - `Assignee` `Select` (`"all"` sentinel → `undefined`).
  - `"My Tasks"` toggle: sets `assigneeId = currentUser.id` (overrides `Assignee` select while active; toggling off clears `assigneeId` to `undefined`). Resets `page` to `1`.
  - `"Clear filters"` button (resets all filters + `page = 1`) and `"+ New Task"` button (shown only when `canManageTasks`).
- **`TaskTablePage.tsx`**:
  - Reads `teamId` from `useParams()`. Fetches `GET /api/teams/{teamId}/tasks` directly when `teamId` is present and renders API `404`/`403` responses in an inline alert banner (no pre-flight client gating that flashes false denies during load).
  - Uses static module-level `const features = tableFeatures({});` passed to TanStack Table v9 `useTable` (`table.FlexRender`, server-side sort/filter/page).
  - Renders whole-team `statusCounts` chips (`"To Do"`, `"In Progress"`, `"Done"`), `TaskFiltersBar`, table rows, inline alert banner (for `StatusDropdown` `onError` and load errors), and pagination bar (`Prev` / `page / totalPages` / `Next`).
  - Table columns: `Title`, `Status`, `Priority`, `Assignee`, `Due Date`, `Last Status Change`, and `Actions` (`Edit`, hidden for `Member`).
  - `Last Status Change` column renders `"<email> changed <from> → <status> at <time>"` when `lastStatusChangedAt` is non-null; `"—"` otherwise.
  - `canManageTasks`: `currentUser.role === "SuperAdmin" || currentUser.role === "Admin" || activeTeam?.leadUserId === currentUser.id`. Hides `"+ New Task"` and `"Edit"` for `Member`.
  - Empty states: `0 teams` (after `teamsQuery` finishes successfully) → `"You have not been assigned to any team yet."`; `0 filtered rows` → `"No tasks match your filters."` + `"Clear filters"`.
  - Styled strictly with `Documents/TMS_brand_kit.html` tokens, `Space Grotesk` / `Inter`, `Material Symbols Rounded`, zero Framer Motion / custom animations / custom SVGs.

---

## 5. Amendment: Single `SuperAdmin` & Role-Scoped Assignee Hierarchy

*(Supersedes the earlier multi-`SuperAdmin` note and global `ValidAssigneePool` / `useTeamAssignees` rules in §§1.2, 1.3, 3.3, 3.5, and 4.3.)*

### 5.1 Locked Rules
1. **Single `SuperAdmin` in DB:** `Users` allows at most **one** row with `Role = 'SuperAdmin'`, enforced by filtered unique index `UX_Users_SingleSuperAdmin` (`WHERE [Role] = 'SuperAdmin'`).
2. **`SuperAdmin` never assignable / never shown:** `SuperAdmin` is excluded from `GET /api/teams/{teamId}/assignees` (both default and `?forFilter=true`) and rejected with `422 Unprocessable Entity` on `POST` and `PUT`.
3. **Caller-scoped assignee pool (`ValidAssigneePool`):**
   - `GET /api/teams/{teamId}/assignees` (default, `forFilter` omitted or `false`): `Standard` callers (`TeamLead` and `Member`) receive active `TeamLead` and `Member` users only (no `Admin`, no `SuperAdmin`); `Admin` and `SuperAdmin` callers receive active `TeamLead`, `Member`, and the team's active owning `Admin` users (no `SuperAdmin`).
   - `POST`/`PUT` assignee validation: `TeamLead` callers may assign only active `TeamLead` and `Member` users (`Member` receives `403`); `Admin` and `SuperAdmin` callers may assign active `TeamLead`, `Member`, and the team's active owning `Admin` users.
   - Filter dropdown (`GET /api/teams/{teamId}/assignees?forFilter=true`): all team participants receive active `TeamLead`, `Member`, and the team's active owning `Admin` users (no `SuperAdmin`).
4. **Editing an existing `Admin`-assigned task:** `UpdateTaskHandler` checks `RowVersion.SequenceEqual` (`409`) **before** `IsValidAssigneeAsync` (`422`) and keeps skipping `IsValidAssigneeAsync` when `request.AssigneeId == task.AssigneeId`. A `TeamLead` can edit details of an `Admin`-assigned task or reassign it to a `TeamLead`, a `Member`, or `null` (unassigned), but cannot assign or reassign *to* `Admin` or `SuperAdmin` (`422`). The existing `(Not in team)` fallback label in `TaskFormModal.tsx` stays unchanged.

### 5.2 Design Alternatives Considered

| Seam | Chosen Design | Rejected Alternative | Why Chosen |
|---|---|---|---|
| **Single `SuperAdmin`** | Filtered unique index `UX_Users_SingleSuperAdmin` + migration `AddSingleSuperAdminIndex` | App-level `AnyAsync` check only | Closes concurrent startup / direct SQL insert race; matches `UX_TeamMemberships_OneLeadPerTeam` convention. |
| **Filter vs Create/Edit list** | `GET /api/teams/{teamId}/assignees?forFilter=true` (single endpoint, 1 bool param) | (a) Two separate endpoints; (b) client-only filtering in `TaskTablePage.tsx` | Returns only assignable users from default `GET /assignees` for `TeamLead` callers, matching `POST`/`PUT` validation, without adding a new route. Client-only filtering needs less backend code but includes `Admin` in the default assignees response for `TeamLead` callers. |
| **Frontend fetch efficiency** | Unconditional `useTeamAssignees` hooks gated by `enabled` in `TaskTablePage.tsx` (1 call for `Admin`/`SuperAdmin` and `Member`; lazy modal fetch for `TeamLead`) | Calling both `forFilter = false` and `forFilter = true` unconditionally | Prevents duplicate identical HTTP calls for `Admin`/`SuperAdmin` and an unused modal request for `Member` callers (who cannot open `TaskFormModal`), while obeying React Rules of Hooks. |
| **`UpdateTaskHandler` check order** | Check `RowVersion.SequenceEqual` (`409`) **before** `IsValidAssigneeAsync` (`422`) | Current `422`-before-`409` | If a `TeamLead` edits an `Admin`-assigned task after someone else reassigned it, stale `rowVersion` returns `409` instead of `422`. |

### 5.3 Exact Backend Changes
- **`src/TMS.Api/Common/Data/AppDbContext.cs`:** In `ConfigureUser`, add:
  ```csharp
  entity.HasIndex(x => x.Role)
      .IsUnique()
      .HasFilter("[Role] = 'SuperAdmin'")
      .HasDatabaseName("UX_Users_SingleSuperAdmin");
  ```
- **Migration `AddSingleSuperAdminIndex` (`src/TMS.Api/Common/Data/Migrations/`):** Index-only migration (do **not** auto-delete duplicate `SuperAdmin` rows because `Tasks.*` FKs use `DeleteBehavior.Restrict`). Pre-step: run `SELECT COUNT(*) FROM Users WHERE Role = 'SuperAdmin'` on dev/prod DBs (across all active and inactive rows); if `> 1`, stop and reassign tasks / manually reconcile before migrating. Drop/recreate `TMS_Test` before running `dotnet test` (e.g., `dotnet ef database drop --force` with `TMS_Test` connection string or run `SchemaAndFilterTests` alone first, since `SchemaAndFilterTests.InitializeAsync` calls `EnsureDeletedAsync()` before `MigrateAsync()`).
- **`src/TMS.Api/Common/Auth/ValidAssigneePool.cs`:**
  - `IsValidAssigneeAsync(AppDbContext db, Guid teamId, Guid teamAdminId, SystemRole callerRole, Guid assigneeId, CancellationToken ct)`: removes the `SuperAdmin` branch; returns `true` for the team's active owning `Admin` (`u.Id == teamAdminId && u.Role == SystemRole.Admin && u.IsActive`) only when `callerRole == SystemRole.Admin || callerRole == SystemRole.SuperAdmin`; always allows active `Standard` team member with `AdminId == teamAdminId`.
  - `GetAssignableUsersAsync(AppDbContext db, Guid teamId, Guid teamAdminId, bool includeAdmin, CancellationToken ct)`: skips the owning-`Admin` query when `includeAdmin` is `false`; never queries `SuperAdmin`; when `includeAdmin` is `true`, uses `FirstOrDefaultAsync(u => u.Id == teamAdminId && u.Role == SystemRole.Admin && u.IsActive, ct)`. `RoleLabel` set is `"TeamLead" | "Member" | "Admin"`; private helper `RoleSortOrder` uses 2 `if` blocks + fallback `return 3;` (`TeamLead → 1`, `Member → 2`, `Admin → 3`, then alphabetical by `Email`).
- **`src/TMS.Api/Features/Teams/TeamsController.cs`:** Add `[FromQuery] bool forFilter = false` to `GetTeamAssignees`.
- **`src/TMS.Api/Features/Teams/GetTeamAssigneesHandler.cs`:** Add `using TMS.Api.Common.Data.Entities;`, update signature to `HandleAsync(Guid teamId, bool forFilter, CancellationToken ct)`. Defensive non-null guard `if (!_currentUser.Role.HasValue)` returning `Result.Fail<List<AssigneeOptionDto>>(403, "Missing role claim.")` (`TeamAccessHelper` already enforces missing role claims). Declare `SystemRole role = _currentUser.Role.Value;` and compute `bool includeAdmin = forFilter || role == SystemRole.Admin || role == SystemRole.SuperAdmin;`.
- **`src/TMS.Api/Features/Tasks/CreateTaskHandler.cs`:** Move `!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue` guard directly after `!accessResult.Value.IsLeadOrHigher` (before `IsValidAssigneeAsync`); pass `_currentUser.Role.Value`.
- **`src/TMS.Api/Features/Tasks/UpdateTaskHandler.cs`:** Add defensive `!_currentUser.Role.HasValue` guard directly after `!accessResult.Value.IsLeadOrHigher` (before task lookup); move `RowVersion.SequenceEqual` (`409`) **before** `IsValidAssigneeAsync` (`422`) and update the stale comment at line `125` (`// Explicit check after 422 validation...`); pass `_currentUser.Role.Value`.

### 5.4 Exact Frontend Changes
- **`src/TMS.Web/src/features/tasks/useTeamTasks.ts`:**
  - Change signature to `useTeamAssignees(teamId?: string, forFilter = false, enabled = true)`:
    - Query key: `["team-assignees", teamId ?? "", forFilter ? "filter" : "assign"]` (TanStack Query v5 prefix invalidation on `["team-assignees", teamId]` covers both).
    - URL: appends `?forFilter=true` only when `forFilter` is `true`.
    - `enabled: Boolean(teamId) && enabled`.
- **`src/TMS.Web/src/features/tasks/TaskTablePage.tsx`:** *(Accepts pre-existing 301-line ceiling to keep amendment diff minimal. Inside child component `TeamTasksView` — hoist `activeTeam` / `canManageTasks` above `assignQuery`.)*
  - Call both hooks **unconditionally** on every render to obey React Rules of Hooks:
    ```ts
    const hasUser = Boolean(currentUser);
    const isAdminOrSuperAdmin =
      currentUser?.role === "Admin" || currentUser?.role === "SuperAdmin";
    const assignQuery = useTeamAssignees(
      teamId,
      false,
      hasUser && (isAdminOrSuperAdmin || (canManageTasks && modalOpen)),
    );
    const filterOnlyQuery = useTeamAssignees(teamId, true, hasUser && !isAdminOrSuperAdmin);
    const filterAssigneesQuery = isAdminOrSuperAdmin ? assignQuery : filterOnlyQuery;
    const modalAssigneesQuery = assignQuery;
    ```
  - `TaskFiltersBar` uses `filterAssigneesQuery` (`isPending` / `isError` / `isSuccess` / `refetch`); `TaskFormModal` uses `modalAssigneesQuery`.

### 5.5 Required Test & Doc Updates
- **`tests/TMS.Api.Tests/SchemaAndFilterTests.cs`:**
  - Rename `Schema_Indexes_AllEightDocumentedIndexesExist` (`:133`) to `Schema_Indexes_AllNineDocumentedIndexesExist`; assert `UX_Users_SingleSuperAdmin` has `is_unique = true` and `has_filter = true`.
  - Add `User_SecondSuperAdmin_ThrowsDbUpdateException`.
- **`tests/TMS.Api.Tests/GovernanceIntegrationTests.cs`:**
  - Add `using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;` (avoids `CS0104` with `Microsoft.AspNetCore.Identity`).
  - In `SeedUserAsync`, when `role == SystemRole.SuperAdmin`, reuse any existing `SuperAdmin` row (updating `PasswordHash`, `IsActive`, `MustChangePassword`, `SecurityStamp`, leaving `Email` unchanged — callers authenticate with returned `User.Email`) and call `scope.ServiceProvider.GetRequiredService<SecurityStampValidator>().Evict(existing.Id)` (instance method on `Common/Auth/SecurityStampValidator.cs`, clearing `IMemoryCache`).
  - In `Users_ResetPassword_EnforcesBoundariesAndEvictsOldCookie` (`:406-407, :488, :495-497`), remove `otherSuperAdmin`, update line `488` comment, and remove its `403` assertion (line `498` is `inactiveAdmin` `422` — keep it). Keep the defense-in-depth `target.Role == SystemRole.SuperAdmin` check in `AdminResetPasswordHandler.cs`.
- **`tests/TMS.Api.Tests/AuthIntegrationTests.cs`:**
  - In `SeedUserAsync` (`:254-295`), add the same `SuperAdmin` reuse helper (applying `isActive` and `mustChangePassword` params + `Evict`).
  - In `SuperAdminSeeder_WeakPassword_ThrowsWithoutLeakingPassword` (`:1574-1601`), remove `PasswordResetOtps` `ExecuteDeleteAsync()` (`:1580-1582`) and replace `Users` delete (`:1583-1585`) with `ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, SystemRole.Admin))` inside the rolled-back transaction (`SuperAdminSeeder` short-circuits if a `SuperAdmin` row exists; updating `Role` avoids SQL FK error `547` from tasks referencing `SuperAdmin`).
- **`tests/TMS.Api.Tests/TasksIntegrationTests.cs`:**
  - Add `SecurityStampValidator` alias and same `SeedUserAsync` reuse + `Evict` (`:622-650`).
  - Update `AssigneesAndIsolation_EnforcePrecedenceOrderingAndMembersLock` (`:149-162`) so `SuperAdmin` is absent, `TeamLead` default excludes `Admin`, and `?forFilter=true` includes `Admin` (still no `SuperAdmin`).
  - Add `AssigneeHierarchy_EnforcesRoleScopeFilterAndUnchangedEdit` covering: `adminA`, `superAdmin`, `leadA`, and `memberA` for both default and `?forFilter=true`; `SuperAdmin` rejected (`422`) on `POST`/`PUT` for all callers; `TeamLead` assigning/reassigning to `Admin` (`422`); `TeamLead` editing title of existing `Admin`-assigned task (`200`); `TeamLead` reassigning away to `Member`/`null` (`200`); stale `rowVersion` on `Admin`-assigned task (`409`, not `422`); `Admin`/`SuperAdmin` assigning to owning `Admin` (`201`/`200`).
- **`src/TMS.Web/src/__tests__/features/tasks/useTeamTasks.test.ts` & `TaskTablePage.test.tsx`:**
  - Inspect `new URL(request.url).searchParams.get("forFilter")` in MSW handlers and include literal `forFilter` in the `it(...)` test titles (required by `G11` `--reporter=verbose`): verify `TeamLead` sends `?forFilter=true` for `TaskFiltersBar` and omits it for `TaskFormModal`; `Admin`/`SuperAdmin` send 1 call omitting it; `Member` sends 1 call with `?forFilter=true`. `TaskFormModal.test.tsx` runs in `G11` for regression verification.
- **Baseline docs sync — all 9 docs (`AGENTS.md` is a wrapper needing no edit):**
  - `Documents/project_rules.md` (`:72`): remove `SuperAdmin` from valid assignee pool; document `UX_Users_SingleSuperAdmin` single `SuperAdmin` and role-scoped pool.
  - `project_context.md` (`:19`, `:29`): remove `+ active **Super Admin**` and `>1 active Super Admin` rules (leave `:28` Admin rule intact).
  - `Documents/data_models_and_er_diagrams.md` (`:185`, `:204`, `:261`, §4): add `UX_Users_SingleSuperAdmin`, remove `>1 active SuperAdmin`, `SuperAdmin`-assigned, and `User/SuperAdmin deactivation` wording.
  - `Documents/feature_specifications.md` (`:176`, `:243`, `:340`, `:353`, `:359`, `:363`, `:365`): update valid assignee pool, `?forFilter=true`, and single `SuperAdmin`.
  - `Documents/architecture_decisions_and_folder_structure.md` (`:158`, `:180`, `:185`): update `GET /api/teams/{teamId}/assignees?forFilter=true`, single `SuperAdmin`, and `TeamLead → Member → Admin`.
  - `Documents/development_plan.md` (`:63`, `:97`, `:106`, `:119`): update role-scoped pool and single `SuperAdmin` seeder/deactivation wording.
  - `Documents/prd_and_brd.md` (`:37`, `:43`, `:51`): update role-scoped pool and single `SuperAdmin` wording (leave `:42` Admin rule intact).
  - `Documents/ui_wireframes.md` (`:83`, `:101`, `:164`): note `My Tasks` hidden for `SuperAdmin`, role-scoped `Assignee` dropdown, and single `SuperAdmin`.
  - `Documents/user_flows_and_user_stories.md` (`:37`, `:39`, `:110`, `:121`): remove `Last SuperAdmin` / `incl. all Teams for SuperAdmin` / `>1 active` wording; note role-scoped pool.

### 5.6 Known Tradeoffs / Deferred Polish
- `TaskFormModal.tsx` retains its `(Not in team)` fallback label when a `TeamLead` opens an `Admin`-assigned task (deferred to keep the diff minimal and preserve `TaskFormModal.test.tsx`).
- `src/TMS.Api/Common/Data/SuperAdminSeeder.cs` assumes single-instance startup against an empty database. Catching SQL error `2601` on concurrent startup is out of scope for this amendment.

## 6. Gate-to-Task Traceability

| Gate | OpenSpec Tasks (`openspec/changes/phase-3/tasks.md`) |
|---|---|
| **G1** | Tasks 1.1–1.5, 2.1–2.4, 3.1–3.2, 7.1–7.4, 7.6 |
| **G2** | Tasks 1.1–1.5, 2.1–2.4, 3.1–3.2, 7.1–7.6 |
| **G3** | Tasks 4.1–4.7, 5.1–5.3, 7.5, 7.7 |
| **G4** | Tasks 4.1–4.7, 5.1–5.3, 7.5, 7.7 |
| **G5** | Tasks 4.1–4.7, 7.5 (Brand Kit + Vite build) |
| **G6** | Task 6.1 (manual live walkthrough re-run post-§7) |
| **G7** | Tasks 1.1–1.5, 2.1–2.4, 4.1–4.7 (strict exclusions, dependency checks, no forbidden APIs) |
| **G8** | Tasks 6.2, 7.8 (sync all 9 baseline docs: `data_models_and_er_diagrams.md`, `feature_specifications.md`, `architecture_decisions_and_folder_structure.md`, `project_rules.md`, `development_plan.md`, `prd_and_brd.md`, `ui_wireframes.md`, `user_flows_and_user_stories.md`, `project_context.md`) |
| **G9** | Tasks 7.1, 7.6 (`UX_Users_SingleSuperAdmin` migration `AddSingleSuperAdminIndex`, `SchemaAndFilterTests`, shared `TMS_Test` compatibility) |
| **G10** | Tasks 7.2, 7.3, 7.4, 7.6 (`ValidAssigneePool`, `GetTeamAssigneesHandler`, `CreateTaskHandler`, `UpdateTaskHandler`, `TasksIntegrationTests`) |
| **G11** | Tasks 7.5, 7.7 (`useTeamAssignees`, `TaskTablePage`, `useTeamTasks.test.ts`, `TaskTablePage.test.tsx`, `TaskFormModal.test.tsx`) |

# tasks Specification (Phase 3 Delta)

## ADDED Requirements

### Requirement: Task Last Status Change Attribution
The `Tasks` table SHALL persist nullable `LastStatusChangedById` (FK `Users`, `DeleteBehavior.Restrict`, filtered index `IX_Tasks_LastStatusChangedById`), `LastStatusChangedAt` (`DateTimeOffset?`), and `LastStatusChangedFrom` (`WorkStatus?`, `nvarchar(32)`).
- `PATCH /api/teams/{teamId}/tasks/{taskId}/status` SHALL record the previous status, caller ID, and UTC timestamp when status actually changes.
- Identical status updates (`newStatus == currentStatus`) with a valid current `RowVersion` SHALL return `200 TaskDto` without modifying `LastStatusChanged*`, `UpdatedAt`, or `RowVersion`.
- User email projections on `TaskDto` SHALL join `Users` regardless of `IsActive` so historical inactive assignees and status changers remain readable.

#### Scenario: Status transition records who, from-status, and when
- **WHEN** the assigned user changes a task from `ToDo` to `InProgress` with current `rowVersion`
- **THEN** the API returns `200 TaskDto` with `lastStatusChangedById`, `lastStatusChangedByEmail`, `lastStatusChangedFrom = "ToDo"`, and `lastStatusChangedAt` set

#### Scenario: Identical status update preserves attribution
- **WHEN** the assigned user sends `PATCH /api/teams/{teamId}/tasks/{taskId}/status` with the same status as current and current `rowVersion`
- **THEN** the API returns `200 TaskDto` without changing `lastStatusChanged*`, `updatedAt`, or `rowVersion`

### Requirement: Baseline Claim Policies, Resource Isolation (`404` vs `403`) & Lock Ordering
- `TeamParticipant`, `TeamLeadOrHigher`, and `TaskAssigneeOnly` baseline policies SHALL require an authenticated user (`401` if unauthenticated) with valid `NameIdentifier` and `Role` claims, and SHALL require `admin_id` claim **only when `Role == SystemRole.Standard`** (never for `Admin`, whose `AdminId` is `null` and computed as `UserId` by `CurrentUser.AdminId`). Invalid or missing required claims SHALL return `403`.
- Endpoints SHALL enforce precedence in order: (1) missing or cross-Admin `teamId` SHALL return `404 application/problem+json`; (2) for an in-scope team, non-member `Standard` callers and `Member` write attempts SHALL return `403 application/problem+json` before task lookup; (3) for authorized team participants, missing, soft-deleted, or wrong-team `taskId` SHALL return `404 application/problem+json`; (4) on `PATCH /api/teams/{teamId}/tasks/{taskId}/status`, unassigned tasks and non-assignees (including `TeamLead`, `Admin`, and `SuperAdmin`) SHALL return `403 application/problem+json`.
- Task write handlers (`POST`, `PUT`, `PATCH /status`) SHALL execute inside `READ COMMITTED` transactions acquiring `Teams WITH (UPDLOCK, HOLDLOCK)` first (per-team mutex matching Phase 2's `Teams → TeamMemberships → Tasks` lock order).

#### Scenario: Cross-Admin team or task returns 404
- **WHEN** `Admin` A requests tasks, assignees, or updates for `Admin` B's team or task
- **THEN** the API returns `404 application/problem+json`

#### Scenario: Admin user passes baseline policy without admin_id claim
- **WHEN** an authenticated `Admin` (with no `admin_id` claim) calls `GET /api/teams/{teamId}/tasks` for an owned team
- **THEN** the baseline policy allows the request and the API returns `200 PagedTasksDto`

#### Scenario: Non-member Standard caller and Member write receive 403
- **WHEN** a non-member `Standard` user calls `GET /api/teams/{teamId}/tasks` on an in-scope team, or a `Member` calls `POST /api/teams/{teamId}/tasks`
- **THEN** the API returns `403 application/problem+json`

#### Scenario: Unassigned task or non-assignee blocked from PATCH /status
- **WHEN** a `TeamLead`, `Admin`, or `SuperAdmin` calls `PATCH /api/teams/{teamId}/tasks/{taskId}/status` on a task assigned to another user or left unassigned
- **THEN** the API returns `403 application/problem+json`

### Requirement: Valid Assignee Pool Endpoint
`GET /api/teams/{teamId}/assignees` (`TeamParticipant`) SHALL return active `TeamMemberships` for `{teamId}` (`Role == Standard && AdminId == team.AdminId && IsActive`), the owning active `Admin`, and active `SuperAdmin` users as `[{ userId, email, roleLabel }]` ordered `TeamLead → Member → Admin → SuperAdmin`, then by `Email`.
- `GET /api/teams/{teamId}/members` SHALL remain locked to `AdminOrSuperAdmin`.

#### Scenario: TeamLead fetches assignee pool while /members remains forbidden
- **WHEN** a `TeamLead` calls `GET /api/teams/{teamId}/assignees`
- **THEN** the API returns `200` with eligible active assignees, while `GET /api/teams/{teamId}/members` still returns `403`

### Requirement: Task CRUD, Reassignment, Semantic Sorting & `RowVersion` Concurrency
- `GET /api/teams/{teamId}/tasks` (`TeamParticipant`): supports `status`, `priority`, `assigneeId`, `search` (`Title` contains, trimmed), `sortBy` (default `dueDate`; case-insensitive allowlist `dueDate`, `priority`, `status`, `title`, `createdAt`, `updatedAt`), `sortDir` (default `asc`; `asc`/`desc`), `page` (default `1`, min `1`), `pageSize` (default `20`, clamped `1..100`). Invalid `sortBy`/`sortDir` values SHALL fall back to defaults (`dueDate`/`asc`). `NULL` `DueDate` SHALL sort last. Returns `PagedTasksDto` with whole-team non-deleted `statusCounts: { toDo, inProgress, done }`, semantic sorting (`High > Medium > Low`, `ToDo < InProgress < Done`) with `.ThenBy(t => t.Id)`, Base64 `rowVersion`, and `lastStatusChanged*` fields. Any `?adminId` query parameter SHALL be ignored on `/api/teams/{teamId}/*`.
- `POST /api/teams/{teamId}/tasks` (`TeamLeadOrHigher`): trims `Title` (whitespace-only → `400`) and `Description` (`""` → `null`), forces `Status = ToDo`, validates optional `AssigneeId` via `ValidAssigneePool` (`422`), and returns `201 TaskDto`.
- `PUT /api/teams/{teamId}/tasks/{taskId}` (`TeamLeadOrHigher`): updates `Title`, `Description`, `Priority`, `AssigneeId` (nullable), and `DueDate` (nullable); validates changed `AssigneeId` via `ValidAssigneePool` (`422`) and skips check when unchanged (keeps `Done` tasks with historical assignees editable); validates `byte[]? RowVersion` (`400` malformed Base64 or `Length != 8`, `409` stale); ignores extra `status` JSON property; returns `200 TaskDto`.

#### Scenario: GET /tasks returns whole-team statusCounts and semantic sort
- **WHEN** a team participant filters `GET /api/teams/{teamId}/tasks` by `status=Done&sortBy=priority&sortDir=desc&page=2&pageSize=1`
- **THEN** `statusCounts` reflects all non-deleted tasks in the team (unaffected by `status` filter or pagination), and items are ordered `High > Medium > Low` then `Id`

#### Scenario: POST /tasks forces ToDo and rejects invalid assignee with 422
- **WHEN** a `TeamLead` sends `POST /api/teams/{teamId}/tasks` with an eligible assignee it returns `201 TaskDto` with `status == "ToDo"`; with an inactive, other-team, or cross-Admin assignee it returns `422 application/problem+json`

#### Scenario: Stale RowVersion returns 409 on PUT and PATCH /status
- **WHEN** a caller sends a stale `rowVersion` on `PUT` or `PATCH /status` (even with identical `status`)
- **THEN** the API returns `409 application/problem+json`

#### Scenario: Extra status field on PUT is ignored
- **WHEN** a `TeamLead` sends `{ ..., "status": "Done" }` to `PUT /api/teams/{teamId}/tasks/{taskId}` on a `ToDo` task
- **THEN** the API returns `200 TaskDto` with `status == "ToDo"`

### Requirement: Left-Sidebar Shell & Unified Task Hub UI
- `DashboardLayout` and required `SidebarNav.tsx` SHALL render the left sidebar (`TEAMS` list linking to `/teams/:teamId/tasks`, `MANAGE` → `Teams & Users` for `Admin`/`SuperAdmin`, `SYSTEM` → `Admins` for `SuperAdmin`) and top-bar `Admin` filter (`SuperAdmin` only, persisted in URL `?adminId=...`, redirecting off `/teams/:teamId/tasks` to `/teams` when changed). No `Live Sync` badge and no `Trash` nav item SHALL appear in Phase 3.
- `TeamManagementPage` SHALL read `?adminId=...` via `useSearchParams()` (no local `adminFilter` state/dropdown); `TeamsPanel` SHALL render a `"View tasks"` link preserving `?adminId=...`; `useReassignTeam` SHALL invalidate `["team-tasks", teamId]` and `["team-assignees", teamId]`.
- `AuthGuard` SHALL allow `/teams/:teamId/tasks` for all authenticated roles; `/team-lead` and `/member` SHALL mount `TaskTablePage` (showing loading/error states before `"You have not been assigned to any team yet."`, or redirecting to the first team in API order). `StandardWorkspace.tsx` and `StandardWorkspace.test.tsx` SHALL be deleted.
- `TaskTablePage` and required `TaskFiltersBar.tsx` SHALL use TanStack Table v9 (`useTable` + static `const features = tableFeatures({})` + `table.FlexRender`), `placeholderData` scoped strictly to the same `teamId`, whole-team `statusCounts` chips (`"To Do"`, `"In Progress"`, `"Done"`), filters (`"all"` sentinel → `undefined`), `"My Tasks"` toggle, pagination, inline `404`/`403` and empty states (`0 teams`, `0 filtered rows` + `"Clear filters"`), and attribution formatted as `"<email> changed <from> → <status> at <time>"`.
- `TaskFormModal` SHALL omit any `Status` dropdown, use `"unassigned"` sentinel → `null`, default `Priority` to `"Medium"`, send `DueDate` from `<input type="date">` as ISO UTC midnight (`YYYY-MM-DDT00:00:00Z`) or `null`, validate `Title`/`Description`, surface `400`/`409`/`422` `ApiError` messages, and refetch on `409`.
- `StatusDropdown` SHALL be disabled when `task.assigneeId !== currentUser.id || mutation.isPending`, use plain mutation + refetch (no `onMutate`), and invoke `onError(message)` for `TaskTablePage` to render `403`/`409` messages in an inline alert banner.

#### Scenario: Member cannot create/edit tasks or change others' status
- **WHEN** a `Member` opens their team's `TaskTablePage`
- **THEN** `+ New Task` and `Edit` controls are hidden, and `StatusDropdown` is disabled on tasks not assigned to the `Member`

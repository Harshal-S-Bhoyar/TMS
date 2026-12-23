# tasks Specification

## Purpose

TBD — Update Purpose after archive.

## Requirements

### Requirement: Task Last Status Change Attribution
The `Tasks` table SHALL persist nullable `LastStatusChangedById` (FK `Users`, `DeleteBehavior.Restrict`, filtered index `IX_Tasks_LastStatusChangedById`), `LastStatusChangedAt` (`DateTimeOffset?`), and `LastStatusChangedFrom` (`WorkStatus?`, `nvarchar(32)`).
- `PATCH /api/teams/{teamId}/tasks/{taskId}/status` SHALL record the previous status, caller ID, and UTC timestamp when status actually changes.
- Identical status updates (`newStatus == currentStatus`) with a valid current `rowVersion` SHALL return `200 TaskDto` without modifying `LastStatusChanged*`, `UpdatedAt`, or `RowVersion`.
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

### Requirement: Single SuperAdmin Database Constraint
The `Users` table SHALL enforce at most one row with `Role = 'SuperAdmin'` via filtered unique index `UX_Users_SingleSuperAdmin` (`WHERE [Role] = 'SuperAdmin'`).

#### Scenario: Second SuperAdmin insert fails at database level
- **WHEN** EF Core calls `SaveChangesAsync` to insert a second `User` with `Role = SystemRole.SuperAdmin`
- **THEN** SQL Server rejects the insert via unique index `UX_Users_SingleSuperAdmin` and EF Core throws `DbUpdateException`

### Requirement: Valid Assignee Pool Endpoint (Role-Scoped & `?forFilter=true`)
`GET /api/teams/{teamId}/assignees` (`TeamParticipant`) SHALL **never** include `SuperAdmin` users, and SHALL return `[{ userId, email, roleLabel }]` ordered `TeamLead → Member → Admin`, then by `Email`.
- Default (`forFilter` omitted or `false`): `Standard` callers (`TeamLead` and `Member`) receive active `TeamLead` and `Member` users only (no `Admin`, no `SuperAdmin`); `Admin` and `SuperAdmin` callers receive active `TeamLead`, `Member`, and the team's active owning `Admin` users (no `SuperAdmin`).
- `POST`/`PUT` assignee validation: `TeamLead` callers may assign only active `TeamLead` and `Member` users (`Member` receives `403`); `Admin` and `SuperAdmin` callers may assign active `TeamLead`, `Member`, and owning `Admin` users. No caller may assign `SuperAdmin` (`422`).
- With `?forFilter=true` (used by `TaskFiltersBar`): all team participants receive active `TeamLead`, `Member`, and the team's active owning `Admin` users (still no `SuperAdmin`).
- `GET /api/teams/{teamId}/members` SHALL remain locked to `AdminOrSuperAdmin`.

#### Scenario: TeamLead fetches assignable list vs filter list while /members remains forbidden
- **WHEN** a `TeamLead` calls `GET /api/teams/{teamId}/assignees`
- **THEN** the API returns `200` with `TeamLead` and `Member` users only (no `Admin`, no `SuperAdmin`), `GET /api/teams/{teamId}/assignees?forFilter=true` includes the owning `Admin` (still no `SuperAdmin`), and `GET /api/teams/{teamId}/members` returns `403`

#### Scenario: Assigning SuperAdmin or TeamLead assigning Admin returns 422
- **WHEN** any caller attempts `POST`/`PUT` assigning a task to `SuperAdmin`, or a `TeamLead` attempts to assign/reassign a task to `Admin`
- **THEN** the API returns `422 application/problem+json`

### Requirement: Task CRUD, Reassignment, Semantic Sorting & `RowVersion` Concurrency
- `GET /api/teams/{teamId}/tasks` (`TeamParticipant`): supports `status`, `priority`, `assigneeId`, `search` (`Title` contains, trimmed), `sortBy` (default `dueDate`; case-insensitive allowlist `dueDate`, `priority`, `status`, `title`, `createdAt`, `updatedAt`), `sortDir` (default `asc`; `asc`/`desc`), `page` (default `1`, min `1`), `pageSize` (default `20`, clamped `1..100`). Invalid `sortBy`/`sortDir` values SHALL fall back to defaults (`dueDate`/`asc`). `NULL` `DueDate` SHALL sort last. Returns `PagedTasksDto` with whole-team non-deleted `statusCounts: { toDo, inProgress, done }`, semantic sorting (`High > Medium > Low`, `ToDo < InProgress < Done`) with `.ThenBy(t => t.Id)`, Base64 `rowVersion`, and `lastStatusChanged*` fields. Any `?adminId` query parameter SHALL be ignored on `/api/teams/{teamId}/*`.
- `POST /api/teams/{teamId}/tasks` (`TeamLeadOrHigher`): trims `Title` (whitespace-only → `400`) and `Description` (`""` → `null`), forces `Status = ToDo`, validates optional `AssigneeId` via `ValidAssigneePool` (`422`), and returns `201 TaskDto`.
- `PUT /api/teams/{teamId}/tasks/{taskId}` (`TeamLeadOrHigher`): updates `Title`, `Description`, `Priority`, `AssigneeId` (nullable), and `DueDate` (nullable); validates `byte[]? RowVersion` (`400` malformed Base64 or `Length != 8`) and checks `RowVersion.SequenceEqual` (`409`) **before** `IsValidAssigneeAsync` (`422`); validates changed `AssigneeId` via `ValidAssigneePool` (`422`) and skips check when `AssigneeId` is unchanged (keeps `Done` tasks with historical assignees and existing `Admin`-assigned tasks edited by `TeamLead` editable); ignores extra `status` JSON property; returns `200 TaskDto`.

#### Scenario: TeamLead edits unchanged Admin-assigned task and gets 409 on stale rowVersion
- **WHEN** a `TeamLead` sends `PUT /api/teams/{teamId}/tasks/{taskId}` updating title on an `Admin`-assigned task with unchanged `assigneeId` and current `rowVersion` it returns `200 TaskDto`; when sent with a stale `rowVersion` (even if also changing `assigneeId` to `Admin`) it returns `409 application/problem+json` (not `422`)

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
- `DashboardLayout` and `SidebarNav.tsx` SHALL render the left sidebar (`TEAMS` list linking to `/teams/:teamId/tasks`, `MANAGE` → `Teams & Users` for `Admin`/`SuperAdmin`, `SYSTEM` → `Admins` for `SuperAdmin`) and top-bar `Admin` filter (`SuperAdmin` only, persisted in URL `?adminId=...`, redirecting off `/teams/:teamId/tasks` to `/teams` when changed). No `Live Sync` badge and no `Trash` nav item SHALL appear in Phase 3.
- `TeamManagementPage` SHALL read `?adminId=...` via `useSearchParams()` (no local `adminFilter` state/dropdown); `TeamsPanel` SHALL render a `"View tasks"` link preserving `?adminId=...`; `useReassignTeam` SHALL invalidate `["team-tasks", teamId]` and `["team-assignees", teamId]`.
- `AuthGuard` SHALL allow `/teams/:teamId/tasks` for all authenticated roles; `/team-lead` and `/member` SHALL mount `TaskTablePage` (showing loading/error states before `"You have not been assigned to any team yet."`, or redirecting to the first team in API order). `StandardWorkspace.tsx` and `StandardWorkspace.test.tsx` SHALL be deleted.
- `TaskTablePage` and `TaskFiltersBar.tsx` SHALL use TanStack Table v9 (`useTable` + static `const features = tableFeatures({})` + `table.FlexRender`), `placeholderData` scoped strictly to the same `teamId`, whole-team `statusCounts` chips (`"To Do"`, `"In Progress"`, `"Done"`), filters (`"all"` sentinel → `undefined`), `"My Tasks"` toggle, pagination, inline `404`/`403` and empty states (`0 teams`, `0 filtered rows` + `"Clear filters"`), and attribution formatted as `"<email> changed <from> → <status> at <time>"`.
- `useTeamAssignees(teamId?, forFilter = false, enabled = true)` SHALL use query key `["team-assignees", teamId ?? "", forFilter ? "filter" : "assign"]` and append `?forFilter=true` only when `forFilter` is `true`. `TaskTablePage` SHALL call both `useTeamAssignees` hooks unconditionally (gated by `enabled`): `Admin`/`SuperAdmin` make 1 request omitting `?forFilter=true` (reused for `TaskFiltersBar` and `TaskFormModal`); `Member` makes 1 request with `?forFilter=true`; `TeamLead` uses `?forFilter=true` for `TaskFiltersBar` and lazily enables `forFilter = false` when opening `TaskFormModal`. `TaskFormModal` retains its existing `(Not in team)` fallback label when displaying an assignee absent from the loaded assignable list (such as an `Admin`-assigned task opened by a `TeamLead`).
- `TaskFormModal` SHALL omit any `Status` dropdown, use `"unassigned"` sentinel → `null`, default `Priority` to `"Medium"`, send `DueDate` from `<input type="date">` as ISO UTC midnight (`YYYY-MM-DDT00:00:00Z`) or `null`, validate `Title`/`Description`, surface `400`/`409`/`422` `ApiError` messages, and refetch on `409`.
- `StatusDropdown` SHALL be disabled when `task.assigneeId !== currentUser.id || mutation.isPending`, use plain mutation + refetch (no `onMutate`), and invoke `onError(message)` for `TaskTablePage` to render `403`/`409` messages in an inline alert banner.

#### Scenario: Role-gated assignee requests in TaskTablePage
- **WHEN** `TeamLead` opens `/teams/:teamId/tasks` and then clicks `+ New Task`
- **THEN** `TaskFiltersBar` requests `/api/teams/{teamId}/assignees?forFilter=true` on load and `TaskFormModal` lazily requests `/api/teams/{teamId}/assignees` (no `forFilter`) only when opened; `Admin`/`SuperAdmin` issue 1 request without `forFilter` and `Member` issues 1 request with `?forFilter=true`

#### Scenario: Member cannot create/edit tasks or change others' status
- **WHEN** a `Member` opens their team's `TaskTablePage`
- **THEN** `+ New Task` and `Edit` controls are hidden, and `StatusDropdown` is disabled on tasks not assigned to the `Member`

### Requirement: Real-Time SignalR Task Hub (`/hubs/tasks`) & Revocation
- `Program.cs` SHALL configure `AddSignalR().AddJsonProtocol(...)` with `new JsonStringEnumConverter(null, allowIntegerValues: false)`, register singleton `ConnectionTracker`, enforce CSRF on `POST` (incl. `/negotiate`) and `403 PASSWORD_CHANGE_REQUIRED` via `/hubs/tasks` middleware, reject `Guid.Empty` in `ConfigureBaselineClaimPolicy`, and map `TaskHub` at `/hubs/tasks`.
- `ConnectionTracker` SHALL track active connections in a single lock-protected dictionary storing `(UserId, Role, Abort, TeamIds)` and provide per-team `SemaphoreSlim` locks (`GetTeamLock`), `GetUserTeamConnectionIds`, `GetNonSuperAdminTeamConnectionIds`, and `AbortAndUntrackConnection`. `AbortUserConnections` SHALL remove matching entries under lock, copy `Abort` delegates, release lock, and invoke each outside the lock in per-connection `try/catch` with `LogError`.
- `TaskHub` (`[Authorize]`) SHALL validate non-empty `NameIdentifier`, exact-case `SystemRole`, non-empty `SecurityStamp`, and non-empty `admin_id` (required only for `SystemRole.Standard`) from `Context.User`, abort if inactive, stamp-mismatched, or `MustChangePassword == true`, perform a post-`Track` `SecurityStampValidator.GetOrLoadAsync` re-check inside `try/catch` (untracking on failure), query authorized `teamIds` with the default `"Admin"` filter active, serialize non-`SuperAdmin` group joins under `GetTeamLock(teamId)` with DB re-verification, and expose zero client-invocable methods.
- All broadcasts/group mutations SHALL run post-commit using `CancellationToken.None`, emitting **only** the locked 3 events: `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, and `TaskDeleted({ taskId, teamId })`.
  - `CreateTaskHandler` → `TaskCreated(dto)` to `team-{teamId}`.
  - `UpdateTaskHandler` → `TaskUpdated(dto)` to `team-{teamId}`.
  - `UpdateTaskStatusHandler` → `TaskUpdated(dto)` only when `Status` actually changed (skip no-op `200`).
  - `RemoveTeamMemberHandler` → capture active open task IDs before `ExecuteUpdateAsync`, re-project fresh `TaskDto`s after update (when `affectedIds.Count > 0`), post-commit acquire `GetTeamLock`, re-check membership under `m.Team.AdminId == team.AdminId`, evict per-connection (aborting socket on removal failure), then broadcast `TaskUpdated(dto)`.
  - `CreateTeamHandler` → post-commit acquire `GetTeamLock`, re-verify team ownership in DB, add owning `Admin` and active `SuperAdmin` connections to `team-{teamId}` (removing from tracker on add failure).
  - `UpsertTeamMemberHandler` → when adding a new member, post-commit acquire `GetTeamLock`, re-verify active membership under `m.Team.AdminId == team.AdminId`, add `userId` active connections to `team-{teamId}` (removing from tracker on add failure).
  - `ReassignOrphanedTeamHandler` → capture active open task IDs (`"SoftDelete"` and `"Admin"` filters active) before `ExecuteUpdateAsync`, re-project fresh `TaskDto`s after update, post-commit acquire `GetTeamLock`, verify ownership, evict all non-`SuperAdmin` connections per-connection (aborting on failure), add new owning `Admin` connections, release lock, then broadcast `TaskUpdated(dto)`. Soft-deleted tasks SHALL NOT be broadcast.
  - `AuthController.Logout()` → sign out cookie and call `ConnectionTracker.AbortUserConnections(userId)` server-side.
  - `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler` → strictly `CommitAsync` → `_stampValidator.Evict(userId)` → `_tracker.AbortUserConnections(userId)`.

#### Scenario: MustChangePassword and cross-Admin isolation enforced on /hubs/tasks
- **WHEN** a user with `MustChangePassword == true` calls `/hubs/tasks/negotiate` or connects to `/hubs/tasks`, or `Admin` B listens while `Admin` A creates/updates a task
- **THEN** negotiate returns `403 PASSWORD_CHANGE_REQUIRED`, the socket is aborted on connect, and `Admin` B receives zero events for `Admin` A's team

#### Scenario: Team reassignment evicts old team connections without leaking soft-deleted tasks
- **WHEN** a `SuperAdmin` reassigns a team that has both an active open task and a soft-deleted open task
- **THEN** the old `Admin` and old members are evicted from `team-{teamId}`, the new `Admin` joins `team-{teamId}`, `TaskUpdated` is broadcast with a fresh `rowVersion` for the active task only, and no soft-deleted task is broadcast

#### Scenario: Password reset, change, or logout aborts active SignalR sessions
- **WHEN** `AdminResetPasswordHandler`, `ResetPasswordHandler`, `ChangePasswordHandler`, or `AuthController.Logout()` completes
- **THEN** active WebSocket connections for that user are aborted server-side (and password handlers run `_stampValidator.Evict(userId)` before aborting)

### Requirement: SignalR Client Sync, Badge & StrictMode Safety
- `apiClient.ts` SHALL export `getApiBaseUrl()` and `getCsrfToken()`.
- `src/lib/signalr.ts` SHALL connect via `withCredentials: true`, forward `X-CSRF-TOKEN` header when provided, use `.withAutomaticReconnect()`, patch `TaskUpdated` rows in-place via shared `taskCache.ts` (`compareRowVersions` returning `number | null`, reconciling + logging on `invalidRowVersion`), silently invalidate `["team-tasks", teamId]` when a row is not on the current page or filter/sort-sensitive fields changed, silently invalidate on `TaskCreated`, handle `TaskDeleted` (remove row + adjust `statusCounts` + silent invalidate), and silently invalidate `["teams"]`, `["team-tasks"]`, `["team-assignees"]`, and `CURRENT_USER_QUERY_KEY` on reconnect.
- `DashboardLayout` SHALL connect only when `user && !user.mustChangePassword` with `useEffect` deps `[shouldConnect, user?.id, queryClient]`, use a per-effect `lifecycle = { active: true }` object for React 19 `<StrictMode>` / user-switch safety, fetch CSRF before connecting with bounded retry backoff, stop the connection **after** logout succeeds (or returns `401`) and **before** `clearAndGoToLogin()`, cancel all queries on logout, invalidate `CURRENT_USER_QUERY_KEY` on unexpected `onclose`, and render `● Live Sync`, `○ Reconnecting`, or `○ Offline` badge in the top bar.

#### Scenario: Remote TaskUpdated patches row in-place without clearing filters
- **WHEN** User B has active search/priority filters and User A updates a visible task
- **THEN** User B's matching row and `statusCounts` update in-place with active filters preserved and zero full-table spinner

#### Scenario: Out-of-order stale TaskUpdated is ignored
- **WHEN** a `TaskUpdated` event arrives with an older Base64 `rowVersion` than the cached row
- **THEN** the cached row is preserved unchanged

### Requirement: Optimistic Status Updates with Targeted Single-Row Rollback
- `useUpdateTaskStatus` (`StatusDropdown`) SHALL guard `if (!teamId)` and optimistically update the target row's `status` and `statusCounts` delta in `onMutate` (keeping the real `rowVersion`), storing per-query `{ queryKey, previousStatus, rowVersion }` snapshots.
- On `onError`, it SHALL revert **only** the failing `taskId` when both `row.status === context.targetStatus` and `row.rowVersion === snapshot.rowVersion` (preserving newer SignalR updates), and invalidate `["team-tasks", teamId]` without duplicating invalidations already handled by `invalidateOnMutationError` for `403`/`404`/`409`.
- On `onSuccess`, it SHALL patch the authoritative server `TaskDto` (via `onlyIfNewer: true`), notify optional `StatusDropdown` `onSuccess?: (task: TaskDto) => void`, and silently invalidate if any cached query uses `status` filter or `status`/`updatedAt` sort.
- Failed updates SHALL display error text via `StatusDropdown`'s `onError` callback using the existing inline `role="alert"` banner on the page (or dialog-local `role="alert"` inside `TaskDetailModal`; no toast npm package).

#### Scenario: Concurrent mutation rollback does not clobber another row
- **WHEN** row A's optimistic status update fails with `409` while row B has a concurrent update in cache
- **THEN** only row A reverts, row B keeps its updated status, and the inline `role="alert"` banner displays the error

### Requirement: Task Details Modal (`TaskDetailModal.tsx`)
- `Dialog` content (`src/components/ui/dialog.tsx`) SHALL include `max-h-[calc(100dvh-2rem)] overflow-y-auto` and `RadixDialog.Title` SHALL include `min-w-0 break-words`.
- `TaskTablePage` SHALL unify modal state (`modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot: TaskDto | null`), gate `assignQuery` on `canManageTasks && modalMode === "form"`, sync `selectedTaskSnapshot` with live `selectedTaskFromRows` via `compareRowVersions`, and guard `onStatusSuccess` with `compareRowVersions`.
- Clicking a task row (guarded with `e.currentTarget.contains(e.target)`) or activating the native Title `<button>` (Enter/Space, with `e.stopPropagation()` on click) SHALL open `TaskDetailModal` once. `StatusDropdown` wrapper (`onClick` + `onKeyDown`) and `Edit` button SHALL call `stopPropagation()`.
- `TaskDetailModal` SHALL display user-facing `TaskDto` fields: `title`, scrollable `whitespace-pre-wrap break-words` `description` (or `"No description provided."`), `status` (editable `StatusDropdown` with dialog-local `onError` `role="alert"` error banner for assignee, disabled when `taskMissingFromList`; read-only `Badge` otherwise), `priority`, `assigneeEmail ?? "Unassigned"`, `dueDate`, `createdByEmail`, `createdAt`, `updatedAt`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, and `lastStatusChangedAt`. Internal IDs/tokens are excluded.
- `TaskDetailModal` SHALL scope error callbacks to the active dialog opening (`openingIdRef`) and reset error state when `open`, `task?.id`, or `isAssignee` changes.
- Live SignalR updates SHALL refresh the open popup automatically; when `modalMode === "detail" && taskMissingFromList` (including when `tasksQuery.isError`), `TaskDetailModal` SHALL keep the last snapshot, show a warning banner, and disable `StatusDropdown` and `Edit Task`.
- `Edit Task` SHALL render only when `canManageTasks` (`disabled={taskMissingFromList}`), atomically closing `TaskDetailModal` and opening `TaskFormModal`.

#### Scenario: Assignee views full details and updates status inside modal
- **WHEN** an assignee clicks a task row or presses Enter on its Title button
- **THEN** `TaskDetailModal` opens showing full description, deadline, creator/createdAt, updatedAt, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, `lastStatusChangedAt`, and an editable `StatusDropdown` (read-only badge for non-assignees), while clicking `StatusDropdown` or `Edit` in the table row does not open the modal

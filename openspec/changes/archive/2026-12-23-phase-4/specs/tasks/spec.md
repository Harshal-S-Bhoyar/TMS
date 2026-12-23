# tasks Specification (Phase 4 Delta)

## ADDED Requirements

### Requirement: Real-Time SignalR Task Hub (`/hubs/tasks`) & Revocation
- `Program.cs` SHALL configure `AddSignalR().AddJsonProtocol(...)` with `new JsonStringEnumConverter(null, allowIntegerValues: false)`, register singleton `ConnectionTracker`, and map `TaskHub` at `/hubs/tasks`.
- `ConnectionTracker` SHALL track active connections in a single lock-protected dictionary storing `(UserId, Role, Abort, TeamIds)`. `AbortUserConnections` SHALL remove matching entries under lock, copy `Abort` delegates, release lock, and invoke each outside the lock in per-connection `try/catch`.
- `TaskHub` (`[Authorize]`) SHALL validate non-empty `NameIdentifier`, exact-case `SystemRole`, non-empty `SecurityStamp`, and non-empty `admin_id` (required only for `SystemRole.Standard`) from `Context.User`, abort if inactive, stamp-mismatched, or `MustChangePassword == true`, perform a post-`Track` `SecurityStampValidator.GetOrLoadAsync` re-check, query authorized `teamIds` with the default `"Admin"` filter active (`AppDbContext.cs:105-109` passes `SuperAdmin`), auto-join authorized `team-{teamId}` groups with post-await membership re-verification, and re-query authorized `teamIds` from DB afterward to remove any concurrently revoked teams from tracker and groups. `TaskHub` SHALL expose zero client-invocable methods.
- All broadcasts/group mutations SHALL run post-commit using `CancellationToken.None` inside `try/catch` warning logging, emitting **only** the locked 3 events: `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, and `TaskDeleted({ taskId, teamId })`.
  - `CreateTaskHandler` → `TaskCreated(dto)` to `team-{teamId}`.
  - `UpdateTaskHandler` → `TaskUpdated(dto)` to `team-{teamId}`.
  - `UpdateTaskStatusHandler` → `TaskUpdated(dto)` only when `Status` actually changed (skip no-op `200`).
  - `RemoveTeamMemberHandler` → capture active open task IDs before `ExecuteUpdateAsync`, re-project fresh `TaskDto`s after update (when `affectedIds.Count > 0`), post-commit evict removed user's connections from `team-{teamId}`, then broadcast `TaskUpdated(dto)`.
  - `CreateTeamHandler` → add owning `Admin` and active `SuperAdmin` connections to `team-{teamId}`, then re-verify team ownership in DB and evict non-`SuperAdmin`s if concurrently reassigned.
  - `UpsertTeamMemberHandler` → add `userId` active connections to `team-{teamId}` when adding a new member, then re-verify active membership in DB and evict if concurrently removed.
  - `ReassignOrphanedTeamHandler` → capture active open task IDs (`"SoftDelete"` and `"Admin"` filters active; `SuperAdmin` satisfies `"Admin"`) before `ExecuteUpdateAsync`, re-project fresh `TaskDto`s after update (when `affectedIds.Count > 0`), post-commit evict all non-`SuperAdmin` connections from `team-{teamId}`, add new owning `Admin` connections, then broadcast `TaskUpdated(dto)`. Soft-deleted tasks SHALL NOT be broadcast.
  - `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler` → strictly `CommitAsync` → `_stampValidator.Evict(userId)` → `_tracker.AbortUserConnections(userId)`.

#### Scenario: MustChangePassword and cross-Admin isolation enforced on /hubs/tasks
- **WHEN** a user with `MustChangePassword == true` connects to `/hubs/tasks`, or `Admin` B listens while `Admin` A creates/updates a task
- **THEN** the `MustChangePassword` socket is aborted on connect, and `Admin` B receives zero events for `Admin` A's team

#### Scenario: Team reassignment evicts old team connections without leaking soft-deleted tasks
- **WHEN** a `SuperAdmin` reassigns a team that has both an active open task and a soft-deleted open task
- **THEN** the old `Admin` and old members are evicted from `team-{teamId}`, the new `Admin` joins `team-{teamId}`, `TaskUpdated` is broadcast with a fresh `rowVersion` for the active task only, and no soft-deleted task is broadcast

#### Scenario: Password reset or change aborts active SignalR sessions after cache eviction
- **WHEN** `AdminResetPasswordHandler`, `ResetPasswordHandler`, or `ChangePasswordHandler` commits
- **THEN** `_stampValidator.Evict(userId)` runs before `_tracker.AbortUserConnections(userId)` and the user's open WebSocket is closed

### Requirement: SignalR Client Sync, Badge & StrictMode Safety
- `apiClient.ts` SHALL export `getApiBaseUrl()`.
- `src/lib/signalr.ts` SHALL connect via `withCredentials: true` and `.withAutomaticReconnect()`, patch `TaskUpdated` rows in-place via shared `taskCache.ts` (`compareRowVersions` unsigned byte-by-byte Base64 check with safe `atob` / length `=== 8` guard), silently invalidate `["team-tasks", teamId]` when a row is not on the current page or filter/sort-sensitive fields changed, silently invalidate on `TaskCreated`, handle `TaskDeleted` (remove row + adjust `statusCounts` + silent invalidate), and silently invalidate `["teams"]`, `["team-tasks"]`, and `["team-assignees"]` on reconnect.
- `DashboardLayout` SHALL connect only when `user && !user.mustChangePassword` with `useEffect` deps `[shouldConnect, user?.id, queryClient]`, use a synchronous `disposedRef` flag for React 19 `<StrictMode>` safety, stop the connection **after** logout succeeds (or returns `401`) and **before** `clearAndGoToLogin()` (setting `disposedRef.current = true` before `stop()`), invalidate `CURRENT_USER_QUERY_KEY` (`src/TMS.Web/src/features/auth/useCurrentUser.ts`) on unexpected `onclose`, and render `● Live Sync`, `○ Reconnecting`, or `○ Offline` badge in the top bar.

#### Scenario: Remote TaskUpdated patches row in-place without clearing filters
- **WHEN** User B has active search/priority filters and User A updates a visible task
- **THEN** User B's matching row and `statusCounts` update in-place with active filters preserved and zero full-table spinner

#### Scenario: Out-of-order stale TaskUpdated is ignored
- **WHEN** a `TaskUpdated` event arrives with an older Base64 `rowVersion` than the cached row
- **THEN** the cached row is preserved unchanged

### Requirement: Optimistic Status Updates with Targeted Single-Row Rollback
- `useUpdateTaskStatus` (`StatusDropdown`) SHALL guard `if (!teamId)` and optimistically update the target row's `status` and `statusCounts` delta in `onMutate` (keeping the real `rowVersion`).
- On `onError`, when `context?.previousStatus !== undefined`, it SHALL revert **only** the failing `taskId` (if still at `context.targetStatus`) and its status delta (never restoring a full-page snapshot that overwrites concurrent edits on other rows or SignalR updates), and invalidate `["team-tasks", teamId]`.
- On `onSuccess`, it SHALL patch the authoritative server `TaskDto` (via `onlyIfNewer: true`), notify optional `StatusDropdown` `onSuccess?: (task: TaskDto) => void`, and silently invalidate if any cached query uses `status` filter or `status`/`updatedAt` sort.
- Failed updates SHALL display error text via `StatusDropdown`'s `onError` callback using the existing inline `role="alert"` banner on the page (or dialog-local `role="alert"` inside `TaskDetailModal`; no toast npm package).

#### Scenario: Concurrent mutation rollback does not clobber another row
- **WHEN** row A's optimistic status update fails with `409` while row B has a concurrent update in cache
- **THEN** only row A reverts, row B keeps its updated status, and the inline `role="alert"` banner displays the error

### Requirement: Task Details Modal (`TaskDetailModal.tsx`)
- `Dialog` content (`src/components/ui/dialog.tsx`) SHALL include `max-h-[calc(100dvh-2rem)] overflow-y-auto`.
- `TaskTablePage` SHALL unify modal state (`modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot: TaskDto | null`), gate `assignQuery` on `canManageTasks && modalMode === "form"`, and guard `onStatusSuccess` with `prev && prev.id === updated.id ? updated : prev`.
- Clicking a task row (guarded with `e.currentTarget.contains(e.target)`) or activating the native Title `<button>` (Enter/Space, with `e.stopPropagation()` on click) SHALL open `TaskDetailModal` once. `StatusDropdown` wrapper (`onClick` + `onKeyDown`) and `Edit` button SHALL call `stopPropagation()` so Radix `Select.Portal` or row-action clicks never open the modal.
- `TaskDetailModal` SHALL display user-facing `TaskDto` fields (`src/TMS.Web/src/types/api.ts:147-166`): `title`, scrollable `whitespace-pre-wrap break-words` `description` (or `"No description provided."`), `status` (editable `StatusDropdown` with dialog-local `onError` `role="alert"` error banner for assignee, disabled when `taskMissingFromList`; read-only `Badge` otherwise), `priority`, `assigneeEmail ?? "Unassigned"`, `dueDate`, `createdByEmail`, `createdAt`, `updatedAt`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, and `lastStatusChangedAt`. Internal IDs/tokens (`id`, `teamId`, `assigneeId`, `createdById`, `lastStatusChangedById`, `rowVersion`) are excluded.
- `TaskDetailModal` SHALL reset dialog-local error state when `open` or `task?.id` changes.
- Live SignalR updates SHALL refresh the open popup automatically; when `modalMode === "detail" && selectedTaskSnapshot !== null && selectedTaskFromRows === null`, `TaskDetailModal` SHALL keep the last snapshot, show a warning banner, and disable `StatusDropdown` and `Edit Task`. Changing status inside the modal updates `selectedTaskSnapshot` via `onStatusSuccess` (forwarded to `StatusDropdown.onSuccess`).
- `Edit Task` SHALL render only when `canManageTasks` (`disabled={taskMissingFromList}`), atomically closing `TaskDetailModal` and opening `TaskFormModal`.

#### Scenario: Assignee views full details and updates status inside modal
- **WHEN** an assignee clicks a task row or presses Enter on its Title button
- **THEN** `TaskDetailModal` opens showing full description, deadline, creator/createdAt, updatedAt, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, `lastStatusChangedAt`, and an editable `StatusDropdown` (read-only badge for non-assignees), while clicking `StatusDropdown` or `Edit` in the table row does not open the modal

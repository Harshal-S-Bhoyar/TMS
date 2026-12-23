# TMS Phase 4 Design Spec — Optimistic UI, SignalR Live Sync & Task Details Modal

## 1. Scope & Hard Constraints

- **Phase boundary:** Phase 4 only. Excludes Phase 5 (`DeleteTaskHandler`, Trash, Restore, `DeactivateUserHandler`, `DeactivateAdminHandler`, soft-delete modal, `TrashPage.tsx`).
- **Locked SignalR events (exactly 3 — no new event types):**
  - `TaskCreated(TaskDto)`
  - `TaskUpdated(TaskDto)`
  - `TaskDeleted({ taskId, teamId })` *(client listener wired now; server emits in Phase 5)*
- **Zero new dependencies:** Keep `src/TMS.Api/TMS.Api.csproj` at exactly `2` `PackageReference` entries. Reuse already-installed `@microsoft/signalr@10.0.11` in `src/TMS.Web/package.json`. No toast npm library (`sonner`, `react-hot-toast`). No `Microsoft.AspNetCore.SignalR.Client` in `TMS.Api.Tests` (use `factory.Server.CreateWebSocketClient()` with a small private JSON frame helper).
- **Beginner-friendly style:** Explicit constructors, `_camelCase` fields, `{}` braces on all branches, explicit types when RHS is not obvious, no `ITaskNotifier` / event-bus abstractions, no `localStorage`/`sessionStorage`/`console.log`.
- **Naming convention:** Use `RowVersion` for C# entity / SQL Server column references, and `rowVersion` for JSON SignalR/HTTP wire payloads and frontend cache fields.

---

## 2. Design Alternatives & Key Seams

### 2.1 `ConnectionTracker` storage shape
- **Option A (rejected):** Three synchronized dictionaries (`_connections`, `_userConnections`, `_teamConnections`). Complex bookkeeping and desync risk for a single-node app targeting `<500` concurrent users (`Documents/architecture_decisions_and_folder_structure.md`, ADR-0003).
- **Option B (chosen):** Single `Dictionary<string, TrackedConnection>` guarded by one `lock (_sync)`:
  ```csharp
  private sealed record TrackedConnection(
      Guid UserId,
      SystemRole Role,
      Action Abort,
      HashSet<Guid> TeamIds);
  ```
  Microsecond scans for `<500` connections; zero reverse-index drift; `Untrack(connectionId)` is a single dictionary removal.
  - **Methods (minimal deep surface):**
    - `Track(string connectionId, Guid userId, SystemRole role, Action abort)`
    - `Untrack(string connectionId)` *(idempotent)*
    - `TryAddConnectionToTeam(string connectionId, Guid teamId)`
    - `RemoveConnectionFromTeam(string connectionId, Guid teamId)` *(used when post-await DB re-query finds a revoked team)*
    - `HasConnectionInTeam(string connectionId, Guid teamId)`
    - `AddUserToTeam(Guid userId, Guid teamId)` → returns `IReadOnlyList<string>` of connection IDs for `Groups.AddToGroupAsync`
    - `AddScopeConnectionsToTeam(Guid adminId, Guid teamId)` → adds `teamId` and returns connection IDs for the owning `Admin` and all `SuperAdmin`s
    - `RemoveUserFromTeam(Guid userId, Guid teamId)` → removes `teamId` and returns evicted connection IDs
    - `EvictTeamExceptSuperAdmins(Guid teamId)` → removes `teamId` from all non-`SuperAdmin` connections and returns evicted connection IDs
    - `AbortUserConnections(Guid userId)` → removes matching user entries from the dictionary under `lock`, copies their `Action` delegates, releases `lock`, and invokes each `Abort()` inside its own `try/catch`. Removing under lock prevents concurrent `AddUserToTeam` calls from matching revoked connections, and `OnDisconnectedAsync`'s `Untrack` remains an idempotent no-op if called afterward.
  - **No `IHubContext<TaskHub>` dependency inside `ConnectionTracker`:** avoids circular DI and keeps the tracker unit-testable.

### 2.2 SignalR cache update strategy (`src/TMS.Web/src/lib/signalr.ts`)
- **Option A (rejected):** Pure invalidation on every event — extra round-trip before User B sees status updates.
- **Option B (rejected):** Pure client-side re-filtering/re-sorting — duplicates SQL semantics (`dueDate` nulls-last, semantic priority/status).
- **Option C (chosen — hybrid):**
  - `TaskUpdated(task)`: patch matching rows in-place across cached `["team-tasks", task.teamId]` queries via shared `patchTaskInPagedData(...)` (guarded by unsigned byte-by-byte Base64 `rowVersion` comparison so stale/out-of-order payloads never overwrite newer rows) and adjust `statusCounts` delta only when `oldRow` was found and `oldRow.status !== incoming.status`. Trigger silent background `invalidateQueries({ queryKey: ["team-tasks", task.teamId] })` when: (a) row was not present in any cached page, or (b) any filter/sort-sensitive field changed (`status`, `priority`, `assigneeId`, `dueDate`, `title`).
  - `TaskCreated(task)`: silent `invalidateQueries({ queryKey: ["team-tasks", task.teamId] })` (existing `placeholderData` in `src/TMS.Web/src/features/tasks/useTeamTasks.ts` keeps previous rows visible with filters/sort preserved and no spinner).
  - `TaskDeleted({ taskId, teamId })`: remove matching row, decrement `totalCount` and `statusCounts` if found, and trigger silent `invalidateQueries({ queryKey: ["team-tasks", teamId] })`.
  - `onreconnected`: silent `invalidateQueries` for `["teams"]`, `["team-tasks"]`, and `["team-assignees"]`.

### 2.3 Rollback error feedback
- **Chosen:** Reuse existing inline `role="alert"` banner in `TaskTablePage.tsx`. `StatusDropdown` already accepts `onError: (message: string) => void` (`src/TMS.Web/src/features/tasks/StatusDropdown.tsx`). Table rows pass `onError={setStatusError}` (page banner); `TaskDetailModal` passes `onError={setModalError}` (dialog-local `role="alert"` inside `Dialog`), preventing errors from hiding behind the overlay and avoiding duplicate banners. No toast library.

### 2.4 Modal state in `TaskTablePage.tsx`
- `TaskTablePage.tsx` is already 312 lines. Unify modal state:
  - `modalMode: "closed" | "detail" | "form"`
  - `selectedTaskSnapshot: TaskDto | null`
  - Guarantees `TaskDetailModal` and `TaskFormModal` never stack two Radix `Dialog`s/overlays/focus traps.
  - Clicking `Edit Task` inside `TaskDetailModal` atomically switches `modalMode` from `"detail"` to `"form"` with the same `selectedTaskSnapshot`.

---

## 3. Backend Design (`src/TMS.Api/`)

### 3.1 `Program.cs`
- Change `AddSignalR().AddJsonProtocol(...)` line 44 from `new JsonStringEnumConverter()` to `new JsonStringEnumConverter(null, allowIntegerValues: false)`.
- Register `builder.Services.AddSingleton<ConnectionTracker>();`.
- Map `app.MapHub<TaskHub>("/hubs/tasks");` after `app.UseAntiforgery();` / `app.MapControllers();`.
- **Cookie/SameSite constraint:** `Cookie.SameSite = SameSiteMode.Lax` supports same-site ports (`https://localhost:5173` ↔ `https://localhost:7001`), but browsers withhold cookies on cross-site deployments (different eTLD+1).

### 3.2 `TaskHub.cs` (`src/TMS.Api/Common/Realtime/TaskHub.cs`)
- Decorated with `[Authorize]` (cookie auth + `SecurityStampValidator.OnValidatePrincipal` validate cookie on negotiate and upgrade).
- Zero client-invocable hub methods (`JoinTeam`/`LeaveTeam` forbidden).
- `OnConnectedAsync` (strict TOCTOU-safe order):
  1. Validate `Context.User` claims directly matching `ConfigureBaselineClaimPolicy` (`src/TMS.Api/Program.cs:295-315`) plus `!= Guid.Empty` checks (matching `SecurityStampValidator.ValidatePrincipalAsync` at `src/TMS.Api/Common/Auth/SecurityStampValidator.cs:95-103`): non-empty `NameIdentifier` GUID, exact-case `Enum.IsDefined` `SystemRole`, non-empty `SecurityStamp` GUID, and non-empty `admin_id` GUID only when `role == SystemRole.Standard`. If invalid → `Context.Abort(); return;`.
  2. Call `_stampValidator.GetOrLoadAsync(_db, userId, Context.ConnectionAborted)`. If `state == null || !state.IsActive || state.MustChangePassword || state.SecurityStamp != claimStamp` → `Context.Abort(); return;`.
  3. Call `_tracker.Track(Context.ConnectionId, userId, role, Context.Abort)`.
  4. **Re-check** `_stampValidator.GetOrLoadAsync(...)` immediately after `Track` (closes the race where password reset/revocation ran between steps 2 and 3). If invalid → `_tracker.Untrack(Context.ConnectionId); Context.Abort(); return;`.
  5. Query authorized `teamIds` with the default `"Admin"` query filter active (`src/TMS.Api/Common/Data/AppDbContext.cs:105-109` allows `SuperAdmin` when `ICurrentUser` resolves from `IHttpContextAccessor.HttpContext`):
     - `SuperAdmin`: all `_db.Teams` IDs.
     - `Admin`: `_db.Teams.Where(t => t.AdminId == userId)` IDs.
     - `Standard`: `_db.TeamMemberships.Where(m => m.UserId == userId)` `TeamId`s.
  6. For each `teamId`: call `_tracker.TryAddConnectionToTeam(Context.ConnectionId, teamId)`, then `await Groups.AddToGroupAsync(Context.ConnectionId, TeamGroupName(teamId), Context.ConnectionAborted)`, then re-check `_tracker.HasConnectionInTeam(Context.ConnectionId, teamId)` (if concurrently removed, call `await Groups.RemoveFromGroupAsync(Context.ConnectionId, TeamGroupName(teamId), CancellationToken.None)`).
  7. **DB-to-tracker TOCTOU close:** After joining all initial `teamIds`, re-query authorized `teamIds` once more from DB using the same role query. For any `teamId` joined in step 6 that is no longer in the re-queried set, call `_tracker.RemoveConnectionFromTeam(Context.ConnectionId, teamId)` and `await Groups.RemoveFromGroupAsync(Context.ConnectionId, TeamGroupName(teamId), CancellationToken.None)`. This closes the window where `RemoveTeamMemberHandler` or `ReassignOrphanedTeamHandler` committed between step 5 and step 6 before `teamId` was tracked.
- `OnDisconnectedAsync(Exception? exception)`: call `_tracker.Untrack(Context.ConnectionId)` (idempotent).
- Helper static method: `public static string TeamGroupName(Guid teamId) { return $"team-{teamId:D}"; }`.

### 3.3 Handler Broadcast, Group Sync & Revocation Table
All post-commit SignalR calls run **strictly after** `await transaction.CommitAsync(ct)` (or `SaveChangesAsync`), pass **`CancellationToken.None`**, and are wrapped in `try/catch (Exception ex)` logging a warning so a transient socket error never turns a committed HTTP response into `500`.

| Handler | Post-Commit Action |
|---|---|
| `CreateTaskHandler` | Broadcast `TaskCreated(dto)` to `team-{teamId}`. |
| `UpdateTaskHandler` | Broadcast `TaskUpdated(dto)` to `team-{teamId}`. |
| `UpdateTaskStatusHandler` | Broadcast `TaskUpdated(dto)` to `team-{teamId}` **only when status actually changed** (skip no-op `200`). |
| `RemoveTeamMemberHandler` | Inside tx (before `ExecuteUpdateAsync`): capture `List<Guid> affectedIds` of active open tasks (`TeamId == teamId && AssigneeId == userId && Status != WorkStatus.Done`, with `"SoftDelete"` and `"Admin"` filters active; explicit `DeletedAt == null` is safe defense-in-depth). After `ExecuteUpdateAsync` (still inside tx): if `affectedIds.Count > 0`, re-project fresh `List<TaskDto>` for `affectedIds` (fresh `RowVersion` / JSON `rowVersion` and `UpdatedAt`). After commit: `_tracker.RemoveUserFromTeam(userId, teamId)` → `Groups.RemoveFromGroupAsync` each connId, then broadcast `TaskUpdated(dto)` for each fresh DTO. |
| `CreateTeamHandler` | After `SaveChangesAsync`: acquire per-team lock (`_tracker.GetTeamLock(team.Id)`), re-verify team ownership in DB (`t.Id == team.Id && t.AdminId == targetAdminId`), then `_tracker.AddScopeConnectionsToTeam(targetAdminId, team.Id)` → `Groups.AddToGroupAsync` each connId (removing from tracker on add failure); if reassigned concurrently, skip adding. |
| `UpsertTeamMemberHandler` | Track `bool isNewMember = membership == null;`. After commit: **only if `isNewMember`**, acquire per-team lock, re-verify active `TeamMembership(teamId, userId)` under `m.Team.AdminId == team.AdminId`, then `_tracker.AddUserToTeam(userId, teamId)` → `Groups.AddToGroupAsync` each connId. |
| `ReassignOrphanedTeamHandler` | Inside tx: capture active open tasks (`SoftDelete` + `Admin` filters active) and re-project fresh `List<TaskDto>`. After commit: acquire per-team lock, re-verify ownership, evict non-`SuperAdmin` connections per-connection (`RemoveFromGroupAsync` then `RemoveConnectionFromTeam`; on failure call `AbortAndUntrackConnection`), add new owning Admin connections, release lock, then broadcast `TaskUpdated(dto)` per task. |
| `AdminResetPasswordHandler` | After commit: `_stampValidator.Evict(target.Id)` → `_tracker.AbortUserConnections(target.Id)`. |
| `ResetPasswordHandler` | After commit: `_stampValidator.Evict(user.Id)` → `_tracker.AbortUserConnections(user.Id)`. |
| `ChangePasswordHandler` | After commit: `_stampValidator.Evict(user.Id)` → `_tracker.AbortUserConnections(user.Id)`. |

*(Strict order `CommitAsync` → `_stampValidator.Evict` → `_tracker.AbortUserConnections` ensures reconnecting clients never hit a warm `IMemoryCache` entry.)*

---

## 4. Frontend Design (`src/TMS.Web/src/`)

### 4.1 `src/TMS.Web/src/lib/apiClient.ts`
- Export existing `getApiBaseUrl()` helper so `signalr.ts` reuses it without duplicating env parsing.

### 4.2 `src/TMS.Web/src/features/tasks/taskCache.ts` (~75 lines, shared helper)
Plain, dependency-free pure functions reused by both `signalr.ts` and `useUpdateTaskStatus`:
- `compareRowVersions(a: string, b: string): number | null` — decodes Base64 to 8 bytes and compares unsigned byte-by-byte (big-endian SQL Server `rowversion`), returning `-1` (`a < b`), `0` (`a === b`), `1` (`a > b`), or `null` when either input is empty, invalid Base64, or not 8 bytes (so callers reconcile instead of silently dropping updates).
- `patchTaskInPagedData(data, incomingTask, { onlyIfNewer })` → `{ nextData, found, changedFilterOrSortField, invalidRowVersion }`. Clones arrays/objects immutably; never mutates cached objects.
- `applyStatusDelta(counts, fromStatus, toStatus)` — clamps counts at `>= 0`.
- `removeTaskFromPagedData(data, taskId)` → `{ nextData, found }`.

### 4.3 `src/TMS.Web/src/lib/signalr.ts` (~130 lines)
- Types: `export type SignalRConnectionState = "live" | "reconnecting" | "offline";`
- Factory `createTaskHubConnection({ queryClient, onStateChange, isActive })`:
  - Uses `HubConnectionBuilder().withUrl(`${getApiBaseUrl()}/hubs/tasks`, { withCredentials: true }).withAutomaticReconnect().configureLogging(LogLevel.Warning).build()`.
  - `CURRENT_USER_QUERY_KEY` is the existing TanStack Query key exported from `src/TMS.Web/src/features/auth/useCurrentUser.ts`.
  - Guards every event callback with `if (!isActive() || !queryClient.getQueryData(CURRENT_USER_QUERY_KEY)) return;`.
  - Wires `TaskCreated`, `TaskUpdated`, `TaskDeleted` per Section 2.2.
  - Maps `onreconnecting` → `"reconnecting"`, `onreconnected` → `"live"` + silent invalidation of `["teams"]`, `["team-tasks"]`, and `["team-assignees"]`, `onclose` → `"offline"` + if `isActive()` invalidate `CURRENT_USER_QUERY_KEY` so revoked `401`/`PASSWORD_CHANGE_REQUIRED` triggers normal redirect.
  - *Tradeoff:* On a transient server outage, `onclose` invalidation hits `GET /api/auth/me`; if `/api/auth/me` also returns `500`, `AuthGuard` shows `"Unable to verify session"` until retry.
  - Suppresses abort errors when initial `start()` is stopped during React 19 `<StrictMode>` unmount (`!isActive()`).
  - Never retries `start()` in an effect/render loop after initial failure.

### 4.4 `src/TMS.Web/src/components/DashboardLayout.tsx`
- `DashboardLayout.tsx` is currently 193 lines; extracting a small `useTaskHubSync` helper hook in `src/TMS.Web/src/components/` (or keeping it minimal inline) keeps the component readable within `AGENTS.md` §4.1 sizing guidelines.
- `DashboardLayout` uses a per-effect `lifecycle = { active: true }` object (never a shared ref across effect re-runs), fetches `X-CSRF-TOKEN` before SignalR negotiate, retries transient initial start failures up to 3 times with backoff, and stops via `stopConnectionRef`.
- `onError(error, variables, context)`: iterates per-query `{ queryKey, previousStatus, rowVersion }` snapshots and reverts only rows whose `rowVersion` still matches the pre-mutation `rowVersion` and `status === targetStatus`.
- Derive `const shouldConnect = Boolean(user && !user.mustChangePassword);`.
- `useEffect` dependencies: `[shouldConnect, user?.id, queryClient]` (not `[user]`, so background `/api/auth/me` refetches never tear down the active socket):
  - When `!shouldConnect`, reset state to `"offline"` and return.
  - Set `disposedRef.current = false;` and create a fresh `HubConnection` with `isActive: () => !disposedRef.current`.
  - Start connection; set state to `"live"` on success or `"offline"` on failure (when `!disposedRef.current`).
  - Cleanup sets `disposedRef.current = true;` synchronously and stops connection safely (`void connection.stop()`).
- In `handleSignOut()`: **do not** stop `connectionRef.current` before `await apiRequest("/api/auth/logout")` resolves (if logout returns `500`, the user remains signed in with a live socket). Once logout succeeds (or returns `401`), set `disposedRef.current = true;` synchronously, stop `connectionRef.current`, and then call `clearAndGoToLogin()` so `onclose` does not trigger a spurious `/api/auth/me` refetch and no stale socket event repopulates cache.
- Top-bar status badge (next to user info):
  - `"live"` → `Badge variant="success"`: `● Live Sync`
  - `"reconnecting"` → `Badge variant="warning"`: `○ Reconnecting`
  - `"offline"` → `Badge variant="neutral"`: `○ Offline`

### 4.5 Optimistic `useUpdateTaskStatus` (`src/TMS.Web/src/features/tasks/useTeamTasks.ts`) & `StatusDropdown.tsx`
- Guard `if (!teamId)` in `onMutate`, `onSuccess`, and `onError` (matching existing `useTeamTasks.ts` hooks).
- `onMutate({ taskId, payload })`:
  - Cancel in-flight `["team-tasks", teamId]` queries.
  - Record previous status of `taskId` from cached `["team-tasks", teamId]` queries (for targeted rollback).
  - Patch only `taskId`'s `status` + `statusCounts` delta using `patchTaskInPagedData` (keep real `rowVersion` — never fabricate a placeholder).
  - Return `{ previousStatus, targetStatus: payload.status }`.
- `onError(error, variables, context)`:
  - When `context?.previousStatus !== undefined`, revert only `variables.taskId` from `context.targetStatus` back to `context.previousStatus` (if the cached row is still at `context.targetStatus`) and reverse the `statusCounts` delta — never overwrites concurrent edits on other rows or SignalR updates.
  - Always call `invalidateQueries({ queryKey: ["team-tasks", teamId] })` (including network/`500` errors) plus existing `403`/`404`/`422` invalidations.
- `onSuccess(updatedTask)`:
  - Patch authoritative `updatedTask` (fresh `rowVersion` and `lastStatusChanged*` fields) via `patchTaskInPagedData` with `onlyIfNewer: true`.
  - If any cached query for `teamId` has `status` filter, `sortBy: "status"`, or `sortBy: "updatedAt"`, silently invalidate `["team-tasks", teamId]`.
- `StatusDropdown.tsx`: keep existing required `onError: (message: string) => void` prop, and add optional `onSuccess?: (task: TaskDto) => void` prop. Forward `onSuccess` from `mutation.mutateAsync(...)` result.

### 4.6 `Dialog`, `TaskDetailModal.tsx`, `taskColumns.tsx`, and `TaskTablePage.tsx`
- **`src/TMS.Web/src/components/ui/dialog.tsx`:** Add `max-h-[calc(100dvh-2rem)] overflow-y-auto` to `<RadixDialog.Content>` so long task descriptions never overflow off-screen.
- **`src/TMS.Web/src/features/tasks/taskColumns.tsx`:**
  - Export existing formatters (`formatStatusLabel`, `getPriorityVariant`, `formatDueDate`, `formatStatusAttribution`) and add `formatDateTime`.
  - Add `onOpenDetail: (task: TaskDto) => void` to `BuildTaskColumnsParams`.
  - Title cell renders a native `<button type="button" onClick={(e) => { e.stopPropagation(); onOpenDetail(row.original); }} className="... text-left ...">` so Enter/Space keyboard activation works cleanly and does not fire `onOpenDetail` twice via `<TableRow onClick>`.
  - Wrap `<StatusDropdown>` in `<div onClick={(e) => e.stopPropagation()} onKeyDown={(e) => e.stopPropagation()}>` to block Radix `Select.Portal` synthetic click bubbling.
  - Call `e.stopPropagation()` inside the `Edit` button `onClick`.
- **`src/TMS.Web/src/features/tasks/TaskDetailModal.tsx` (<150 lines):**
  - Reuses `<Dialog>`, `<Badge>`, `<Button>`, `<StatusDropdown>`, and exported formatters from `taskColumns.tsx`.
  - Props include `onStatusSuccess?: (task: TaskDto) => void` (forwarded to `<StatusDropdown onSuccess={onStatusSuccess} onError={setModalError} />`).
  - Resets local `modalError` state whenever `open` or `task?.id` changes.
  - Displayed `TaskDto` fields (`src/TMS.Web/src/types/api.ts:147-166`): `title`, scrollable `max-h-60 overflow-y-auto whitespace-pre-wrap break-words` `description` (or `"No description provided."`), `status` (editable `StatusDropdown` when `task.assigneeId === currentUserId`, disabled when `taskMissingFromList`; read-only `Badge` otherwise), `priority`, `assigneeEmail ?? "Unassigned"`, `dueDate`, `createdByEmail`, `createdAt`, `updatedAt`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, and `lastStatusChangedAt`. Internal IDs/tokens (`id`, `teamId`, `assigneeId`, `createdById`, `lastStatusChangedById`, `rowVersion`) are not rendered.
  - Shows dialog-local `role="alert"` for `StatusDropdown` errors (routing through `onError={setModalError}` avoids duplicating to `TaskTablePage`'s banner) and a warning banner when `taskMissingFromList` is true.
  - Footer: `Edit Task` button only when `canManageTasks` (`disabled={taskMissingFromList}`); always `Close`.
- **`src/TMS.Web/src/features/tasks/TaskTablePage.tsx`:**
  - Unify modal state: `modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot: TaskDto | null`.
  - Gate `assignQuery` on `canManageTasks && modalMode === "form"` (not `modalMode !== "closed"`) to preserve lazy-fetch behavior (`TaskTablePage.test.tsx:576-624`).
  - Derive live task:
    - `selectedTaskFromRows = selectedTaskSnapshot ? (rows.find((r) => r.id === selectedTaskSnapshot.id) ?? null) : null`
    - `selectedTask = selectedTaskFromRows ?? selectedTaskSnapshot`
    - `taskMissingFromList = modalMode === "detail" && selectedTaskSnapshot !== null && selectedTaskFromRows === null`
  - On `<TableRow onClick={(e) => { if (!e.currentTarget.contains(e.target as Node)) return; openDetail(row.original); }} className="cursor-pointer">`.
  - Pass `onStatusSuccess={(updated) => setSelectedTaskSnapshot((prev) => (prev && prev.id === updated.id ? updated : prev))}` into `TaskDetailModal` so in-flight status changes never overwrite a different selected task and filtered updates never flash stale snapshots.

---

## 5. Testing Strategy (Zero New Packages)

### 5.1 Backend (`tests/TMS.Api.Tests/`)
- Update `tests/TMS.Api.Tests/AuthIntegrationTests.cs:625-629` to pass `new ConnectionTracker()` into `new ChangePasswordHandler(...)`.
- Add `tests/TMS.Api.Tests/TaskHubIntegrationTests.cs` using `factory.Server.CreateWebSocketClient()` + a small (~60-line) private JSON frame helper:
  - Sends `{"protocol":"json","version":1}\x1e`, verifies handshake response `{}\x1e`.
  - Buffers partial chunks, splits on `\x1e`, skips ping frames (`{"type":6}`).
  - Bounded `CancellationTokenSource` timeout (~5s); accepts `Close` / `WebSocketException` / `IOException` when verifying `Abort()`.
- Test matrix:
  1. `POST /hubs/tasks/negotiate` over `https://`: unauthenticated returns `401`; authenticated cookie succeeds (verifies `UseAntiforgery()` does not block SignalR negotiate).
  2. Unauthenticated WebSocket connection rejected.
  3. `MustChangePassword == true` connection aborted on connect.
  4. Valid connections auto-join only authorized groups (`SuperAdmin` all, `Admin` own, `Standard` joined only); cross-Admin isolation verified.
  5. `POST /api/teams/{teamId}/tasks` emits `TaskCreated` with string enums (`"ToDo"`, `"Medium"`, not ints); `PUT /api/teams/{teamId}/tasks/{taskId}` and `PATCH /api/teams/{teamId}/tasks/{taskId}/status` emit `TaskUpdated` with string enums and fresh `rowVersion`; no-op `PATCH /api/teams/{teamId}/tasks/{taskId}/status` emits nothing.
  6. `DELETE /api/teams/{teamId}/members/{userId}` evicts removed user from `team-{teamId}` (other teams stay live) and emits `TaskUpdated` with fresh `rowVersion` for unassigned open tasks.
  7. `POST /api/super-admin/teams/{teamId}/reassign` evicts old Admin and old members from `team-{teamId}`, keeps `SuperAdmin`, adds new Admin, emits `TaskUpdated` for active only unassigned open tasks (no soft-deleted tasks broadcast).
  8. `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler` evict stamp and abort active SignalR connections.
  9. `POST /api/teams` and `PUT /api/teams/{teamId}/members/{userId}` (new member) add active connections to `team-{teamId}` post-commit.

### 5.2 Frontend (`src/TMS.Web/src/__tests__/`)
- `lib/signalr.test.ts` (new, mirrors `src/lib/signalr.ts`): tests `patchTaskInPagedData`, `compareRowVersions` (incl. stale payload ignored and malformed/non-8-byte fallback), `TaskUpdated` in-place patch + `statusCounts` delta + silent reconcile when out-of-page/filter/sort changed, `TaskCreated` silent reconcile, `TaskDeleted` removal + delta + reconcile, `onreconnected` invalidation (`["teams"]`, `["team-tasks"]`, `["team-assignees"]`), and `isActive()` guard.
- `features/tasks/TaskDetailModal.test.tsx` (new): tests all displayed `TaskDto` fields, scrollable `whitespace-pre-wrap` description, assignee editable `StatusDropdown` + dialog-local error alert (and error reset on `open`/`task.id` change), non-assignee read-only badge, `Edit Task` role gating + atomic switch, `taskMissingFromList` warning disabling controls, and live update when `task` prop changes.
- Updates to `StatusDropdown.test.tsx`, `useTeamTasks.test.ts`, `TaskTablePage.test.tsx`, and `features/auth/DashboardLayoutLogout.test.tsx`:
  - `DashboardLayoutLogout.test.tsx`: handle/mock `/hubs/tasks/negotiate` under strict `onUnhandledRequest: "error"` (line 13) and update the obsolete `expect(screen.queryByText(/Live Sync/i)).not.toBeInTheDocument()` assertion (line 79) to assert the connection status badge.
  - Optimistic `onMutate` + targeted single-row rollback (without overwriting concurrent edits on other rows), row-click + Enter-on-Title opening `TaskDetailModal` once, `stopPropagation` on Title button / `StatusDropdown` (incl. simulated portal click) / `Edit`, `assignQuery` staying lazy on detail open, SignalR lifecycle + badge states + logout stop order.

# Tasks — Phase 4: Optimistic UI, SignalR Live Sync & Task Details Modal

*(Every `GATES.md` gate `G1`–`G7` is mapped in parentheses.)*

## 1. Backend SignalR Core (`G1`, `G2`, `G6`)

- [ ] 1.1 Update `src/TMS.Api/Program.cs`: change `AddSignalR().AddJsonProtocol(...)` to `new JsonStringEnumConverter(null, allowIntegerValues: false)`, register singleton `ConnectionTracker`, and map `app.MapHub<TaskHub>("/hubs/tasks")`.
- [ ] 1.2 Add `src/TMS.Api/Common/Realtime/ConnectionTracker.cs`: single `Dictionary<string, TrackedConnection>` under one `lock (_sync)` storing `(UserId, Role, Abort, TeamIds)` with `Track`, idempotent `Untrack`, `TryAddConnectionToTeam`, `RemoveConnectionFromTeam`, `HasConnectionInTeam`, `AddUserToTeam`, `AddScopeConnectionsToTeam`, `RemoveUserFromTeam`, `EvictTeamExceptSuperAdmins`, and `AbortUserConnections` (remove matching entries under lock, copy delegates, release lock, invoke outside lock in individual `try/catch`).
- [ ] 1.3 Add `src/TMS.Api/Common/Realtime/TaskHub.cs`: `[Authorize]`, zero client-invocable methods, static `TeamGroupName(Guid teamId)`, strict TOCTOU-safe `OnConnectedAsync` (claim check matching `ConfigureBaselineClaimPolicy` at `Program.cs:295-315` plus `!= Guid.Empty` for `NameIdentifier`, `SecurityStamp`, and `admin_id` for `Standard` → `GetOrLoadAsync` → `_tracker.Track` → re-check `GetOrLoadAsync` → query authorized `teamIds` with default `"Admin"` filter active → record `teamId` before `Groups.AddToGroupAsync` → post-await `HasConnectionInTeam` re-check → final DB re-query removing any concurrently revoked `teamId` from tracker and group), `OnDisconnectedAsync` calling `_tracker.Untrack`.

## 2. Backend Broadcasts, Live Group Sync & Revocation (`G1`, `G2`, `G6`)

*(All post-commit calls pass `CancellationToken.None` inside `try/catch` warning logs; locked 3-event contract only.)*

- [ ] 2.1 Wire `IHubContext<TaskHub>` broadcasts into task write handlers:
  - `CreateTaskHandler.cs`: `TaskCreated(dto)` to `team-{teamId}` after commit.
  - `UpdateTaskHandler.cs`: `TaskUpdated(dto)` to `team-{teamId}` after commit.
  - `UpdateTaskStatusHandler.cs`: `TaskUpdated(dto)` to `team-{teamId}` after commit **only when `Status` actually changed**.
- [ ] 2.2 Wire live group sync into team handlers:
  - `CreateTeamHandler.cs`: call `_tracker.AddScopeConnectionsToTeam(targetAdminId, team.Id)` and `Groups.AddToGroupAsync` after `SaveChangesAsync`, then re-verify team ownership in DB and evict non-`SuperAdmin`s if concurrently reassigned.
  - `UpsertTeamMemberHandler.cs`: track `isNewMember = membership == null`; after commit, only if `isNewMember`, call `_tracker.AddUserToTeam(userId, teamId)` and `Groups.AddToGroupAsync`, then re-verify active membership in DB and evict if concurrently removed.
- [ ] 2.3 Wire eviction + fresh active `TaskUpdated` broadcasts into removal/reassignment handlers:
  - `RemoveTeamMemberHandler.cs`: inside tx capture `affectedIds` (active open tasks, `"SoftDelete"` and `"Admin"` filters active) before `ExecuteUpdateAsync`, and if `affectedIds.Count > 0`, re-project fresh `TaskDto`s after update; post-commit evict removed user from `team-{teamId}` via `_tracker.RemoveUserFromTeam` + `Groups.RemoveFromGroupAsync`, then broadcast `TaskUpdated(dto)`.
  - `ReassignOrphanedTeamHandler.cs`: inside tx capture `affectedIds` of active open tasks (`"SoftDelete"` and `"Admin"` filters active; `SuperAdmin` satisfies `"Admin"`) before `ExecuteUpdateAsync`, and if `affectedIds.Count > 0`, re-project fresh `TaskDto`s after update; post-commit evict all non-`SuperAdmin`s via `_tracker.EvictTeamExceptSuperAdmins` + `Groups.RemoveFromGroupAsync`, add new owning `Admin` via `_tracker.AddUserToTeam` + `Groups.AddToGroupAsync`, then broadcast `TaskUpdated(dto)` (no soft-deleted tasks broadcast, no new event types).
- [ ] 2.4 Wire `_tracker.AbortUserConnections(userId)` strictly **after** `CommitAsync` → `_stampValidator.Evict(userId)` in `AdminResetPasswordHandler.cs`, `ResetPasswordHandler.cs`, and `ChangePasswordHandler.cs`.

## 3. Backend Tests (`G1`, `G2`, `G6`)

- [ ] 3.1 Update `tests/TMS.Api.Tests/AuthIntegrationTests.cs:625-629` to pass `new ConnectionTracker()` into `new ChangePasswordHandler(...)`.
- [ ] 3.2 Add `tests/TMS.Api.Tests/TaskHubIntegrationTests.cs` using `factory.Server.CreateWebSocketClient()` + ~60-line private JSON `\x1e` frame helper (zero new NuGet packages), covering:
  - `POST /hubs/tasks/negotiate` over `https://` (`401` unauthenticated, succeeds authenticated with cookie/antiforgery).
  - Unauthenticated WS rejected; `MustChangePassword == true` WS aborted.
  - Authorized group auto-join + cross-Admin isolation.
  - `TaskCreated` / `TaskUpdated` raw JSON string enums (no integers) + fresh `rowVersion`; no-op `PATCH /api/teams/{teamId}/tasks/{taskId}/status` emits nothing.
  - `RemoveTeamMemberHandler` evicts removed user (other teams stay live) + broadcasts fresh `TaskUpdated`.
  - `ReassignOrphanedTeamHandler` evicts old Admin/members, keeps `SuperAdmin`, adds new Admin, broadcasts active-only `TaskUpdated` (no soft-deleted tasks broadcast).
  - `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler` abort active WS after stamp eviction.
  - `CreateTeamHandler` and new-member `UpsertTeamMemberHandler` add active connections to `team-{teamId}`.

## 4. Frontend Live Sync & Optimistic Status (`G3`, `G4`, `G5`, `G6`)

- [ ] 4.1 Export `getApiBaseUrl()` from `src/TMS.Web/src/lib/apiClient.ts`.
- [ ] 4.2 Add `src/TMS.Web/src/features/tasks/taskCache.ts`: `compareRowVersions` (`-1`/`0`/`1`, safe `atob` + decoded byte length `=== 8` guard returning `0` on invalid input), `applyStatusDelta`, `patchTaskInPagedData`, and `removeTaskFromPagedData` (immutable clones, unsigned byte-by-byte Base64 `rowVersion` check).
- [ ] 4.3 Add `src/TMS.Web/src/lib/signalr.ts`: `createTaskHubConnection` using `withCredentials: true`, `.withAutomaticReconnect()`, `SignalRConnectionState` mapping (`live`/`reconnecting`/`offline`), `isActive()` guard, hybrid `TaskUpdated` patch + conditional silent reconcile, `TaskCreated` silent reconcile, `TaskDeleted` removal + delta + reconcile, `onreconnected` invalidation (`["teams"]`, `["team-tasks"]`, `["team-assignees"]`), unexpected `onclose` invalidation of `CURRENT_USER_QUERY_KEY` (`src/TMS.Web/src/features/auth/useCurrentUser.ts`).
- [ ] 4.4 Update `src/TMS.Web/src/components/DashboardLayout.tsx` (optionally extract small `useTaskHubSync` hook if readability suffers): connect SignalR when `shouldConnect = Boolean(user && !user.mustChangePassword)` with `useEffect` deps `[shouldConnect, user?.id, queryClient]` and synchronous `disposedRef` (React 19 `<StrictMode>` safe); in `handleSignOut()`, stop connection **after** logout succeeds (or returns `401`) and **before** `clearAndGoToLogin()` (setting `disposedRef.current = true` synchronously before `stop()`); render `● Live Sync` / `○ Reconnecting` / `○ Offline` badge in top bar.
- [ ] 4.5 Update `useUpdateTaskStatus` in `src/TMS.Web/src/features/tasks/useTeamTasks.ts` and `src/TMS.Web/src/features/tasks/StatusDropdown.tsx`: guard `if (!teamId)`, optimistic `onMutate` (real `rowVersion` preserved), targeted single-row rollback in `onError` (only when `context?.previousStatus !== undefined` and row is still at `context.targetStatus`) + invalidate `["team-tasks", teamId]`, `onSuccess` authoritative patch (`onlyIfNewer: true`) + conditional silent invalidation, and optional `onSuccess?: (task: TaskDto) => void` on `StatusDropdown` (keeping existing required `onError: (message: string) => void`).

## 5. Frontend Task Details Modal (`G3`, `G4`, `G5`, `G6`)

- [ ] 5.1 Add `max-h-[calc(100dvh-2rem)] overflow-y-auto` to `<RadixDialog.Content>` in `src/TMS.Web/src/components/ui/dialog.tsx`.
- [ ] 5.2 Update `src/TMS.Web/src/features/tasks/taskColumns.tsx`: export `formatStatusLabel`, `getPriorityVariant`, `formatDueDate`, `formatStatusAttribution`, add `formatDateTime`, add `onOpenDetail` param, render native `<button type="button">` for Title cell with `e.stopPropagation()` on click, wrap `<StatusDropdown>` in `<div onClick={stopPropagation} onKeyDown={stopPropagation}>`, and `stopPropagation()` on `Edit` button.
- [ ] 5.3 Add `src/TMS.Web/src/features/tasks/TaskDetailModal.tsx` (<150 lines) reusing `Dialog`, `Badge`, `Button`, `StatusDropdown`, and `taskColumns.tsx` formatters: user-facing `TaskDto` fields (`title`, scrollable `max-h-60 overflow-y-auto whitespace-pre-wrap break-words` `description`, `status`, `priority`, `assigneeEmail ?? "Unassigned"`, `dueDate`, `createdByEmail`, `createdAt`, `updatedAt`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, `lastStatusChangedAt`), editable `StatusDropdown` passing `onSuccess={onStatusSuccess}`, dialog-local `onError={setModalError}` `role="alert"`, and `disabled={taskMissingFromList}` for assignee (read-only badge for others), resetting error state when `open` or `task?.id` changes, warning banner when `taskMissingFromList`, `Edit Task` only when `canManageTasks` (`disabled={taskMissingFromList}`), `Close` always.
- [ ] 5.4 Update `src/TMS.Web/src/features/tasks/TaskTablePage.tsx`: unify `modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot: TaskDto | null`, keep `assignQuery` gated on `canManageTasks && modalMode === "form"`, guard `<TableRow onClick>` with `e.currentTarget.contains(e.target as Node)`, derive `selectedTaskFromRows` / `selectedTask` / `taskMissingFromList = modalMode === "detail" && selectedTaskSnapshot !== null && selectedTaskFromRows === null`, switch atomically from detail to form on `Edit Task`, and pass `onStatusSuccess={(updated) => setSelectedTaskSnapshot((prev) => (prev && prev.id === updated.id ? updated : prev))}`.

## 6. Frontend Tests (`G3`, `G4`, `G5`, `G6`)

- [ ] 6.1 Add `src/TMS.Web/src/__tests__/lib/signalr.test.ts` (mirrors `src/lib/signalr.ts`): `compareRowVersions` (incl. malformed/non-8-byte fallback), stale event ignored, `TaskUpdated` in-place patch + `statusCounts` delta + conditional reconcile, `TaskCreated` reconcile, `TaskDeleted` removal + delta + reconcile, `onreconnected` invalidation (`["teams"]`, `["team-tasks"]`, `["team-assignees"]`), `isActive()` guard.
- [ ] 6.2 Add `src/TMS.Web/src/__tests__/features/tasks/TaskDetailModal.test.tsx`: user-facing `TaskDto` fields, scrollable `whitespace-pre-wrap` description, assignee editable `StatusDropdown` + dialog-local error alert (and reset on `open`/`task.id` change), non-assignee read-only badge, `Edit Task` role gating + callback, `taskMissingFromList` warning disabling controls, live prop update.
- [ ] 6.3 Update `src/TMS.Web/src/__tests__/features/tasks/StatusDropdown.test.tsx`, `src/TMS.Web/src/__tests__/features/tasks/useTeamTasks.test.ts`, `src/TMS.Web/src/__tests__/features/tasks/TaskTablePage.test.tsx`, and `src/TMS.Web/src/__tests__/features/auth/DashboardLayoutLogout.test.tsx` (optimistic update + targeted single-row rollback without overwriting concurrent row, row click + Enter-on-Title opening modal once, `stopPropagation` incl. portal click, lazy `assignQuery` on detail open, handle/mock SignalR negotiate under `onUnhandledRequest: "error"` and update obsolete `Live Sync` negative assertion at `DashboardLayoutLogout.test.tsx:79`, logout stop order + badge states).

## 7. Verification (`G1`–`G7`)

- [ ] 7.1 Run `G1`–`G6` automated gates (`dotnet build`, `dotnet test`, `npx tsc --noEmit`, `npm run test -- --run`, `npm run build`, hygiene check).
- [ ] 7.2 Complete manual live browser walkthrough (`G7`) with two sessions covering `Live Sync`, live update without manual refresh (local dev target: ~500ms) with filters preserved, simulated `409` rollback banner, password-reset/member-removal revocation, `TaskDetailModal` interactions (incl. no accidental open on `StatusDropdown`/`Edit`), live popup update, and `taskMissingFromList` banner.

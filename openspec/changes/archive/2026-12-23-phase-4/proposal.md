# Proposal

## Why

Phase 3 delivered task CRUD, optimistic `RowVersion` concurrency, strict assignee-only status updates with `LastStatusChanged*` attribution, and the Unified Task Hub UI — but updates require manual refresh, status dropdowns wait for the HTTP round-trip, and long task descriptions are clipped inside the table row without displaying creator/updated metadata. Phase 4 adds real-time SignalR sync, safe session/group revocation, optimistic status updates with targeted rollback, and a Task Details modal (`TaskDetailModal.tsx`).

## What Changes

- **Backend real-time core (no new NuGet packages):**
  - Add `src/TMS.Api/Common/Realtime/ConnectionTracker.cs` (single-dictionary lock-protected tracker storing `UserId`, `Role`, `Abort`, and `TeamIds`, removing entries under lock inside `AbortUserConnections`).
  - Add `src/TMS.Api/Common/Realtime/TaskHub.cs` mapped at `/hubs/tasks` (`[Authorize]`, validates non-empty `NameIdentifier`/exact-case `Role`/`SecurityStamp`/`admin_id` for `Standard`, rejects `MustChangePassword == true`, post-`Track` stamp re-check, and post-`AddToGroupAsync` DB re-query to close TOCTOU windows).
  - Align `AddSignalR().AddJsonProtocol(...)` in `Program.cs` to `new JsonStringEnumConverter(null, allowIntegerValues: false)` and map `/hubs/tasks`.
- **Broadcasts, live group sync & revocation (post-commit, `CancellationToken.None`, locked 3-event contract):**
  - Broadcast `TaskCreated` (`CreateTaskHandler`), `TaskUpdated` (`UpdateTaskHandler`, `UpdateTaskStatusHandler` on real change only, `RemoveTeamMemberHandler`, `ReassignOrphanedTeamHandler` active open tasks only with fresh `rowVersion`).
  - Add active connections to `team-{teamId}` in `CreateTeamHandler` (owning `Admin` + `SuperAdmin`s) and `UpsertTeamMemberHandler` (new member only), with post-await ownership/membership re-checks.
  - Evict connections from `team-{teamId}` in `RemoveTeamMemberHandler` (removed user) and `ReassignOrphanedTeamHandler` (all non-`SuperAdmin`s, then add new owning `Admin`).
  - Call `_stampValidator.Evict(userId)` then `_tracker.AbortUserConnections(userId)` in `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler`.
- **Frontend live sync & optimistic UI (no new npm packages):**
  - Export `getApiBaseUrl()` from `src/TMS.Web/src/lib/apiClient.ts`.
  - Add `src/TMS.Web/src/features/tasks/taskCache.ts` (shared `compareRowVersions`, `patchTaskInPagedData`, `removeTaskFromPagedData`, `applyStatusDelta`).
  - Add `src/TMS.Web/src/lib/signalr.ts` (hybrid in-place patch on `TaskUpdated` + silent background reconcile on out-of-page/filter/sort change, silent reconcile on `TaskCreated`/`onreconnected`, `TaskDeleted` wired ready for Phase 5).
  - Wire SignalR lifecycle + `● Live Sync` / `○ Reconnecting` / `○ Offline` badge into `DashboardLayout.tsx` (disconnect cleanly after logout succeeds or on unmount with synchronous `disposedRef.current = true`, keyed on `[shouldConnect, user?.id, queryClient]`).
  - Upgrade `useUpdateTaskStatus` (`StatusDropdown`) with optimistic `onMutate` and targeted single-row rollback (reuses inline `role="alert"` banner; adds optional `onSuccess?: (task: TaskDto) => void`; no toast library).
- **Task Details Modal:**
  - Add `max-h-[calc(100dvh-2rem)] overflow-y-auto` to `Dialog` content in `src/TMS.Web/src/components/ui/dialog.tsx`.
  - Export formatters from `src/TMS.Web/src/features/tasks/taskColumns.tsx`, render native Title button with `stopPropagation()`, guard Radix `Select.Portal` synthetic click bubbling with `stopPropagation()`.
  - Add `src/TMS.Web/src/features/tasks/TaskDetailModal.tsx` showing user-facing `TaskDto` fields (`title`, scrollable `whitespace-pre-wrap` `description`, `status`, `priority`, `assigneeEmail ?? "Unassigned"`, `dueDate`, `createdByEmail`, `createdAt`, `updatedAt`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, `lastStatusChangedAt`), editable `StatusDropdown` for assignee (dialog-local error alert via `onError`), read-only badge for others, `Edit Task` shortcut for `canManageTasks` (disabled when `taskMissingFromList`), and warning banner when `selectedTaskSnapshot !== null && selectedTaskFromRows === null`.
  - Unify modal state in `TaskTablePage.tsx` (`modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot`), keeping `assignQuery` gated on `modalMode === "form"`.
- **Tests:** Add `tests/TMS.Api.Tests/TaskHubIntegrationTests.cs` (raw `CreateWebSocketClient()`, zero new NuGet packages), update `tests/TMS.Api.Tests/AuthIntegrationTests.cs` (`ChangePasswordHandler` constructor), add `src/TMS.Web/src/__tests__/lib/signalr.test.ts` and `src/TMS.Web/src/__tests__/features/tasks/TaskDetailModal.test.tsx`; update `StatusDropdown.test.tsx`, `useTeamTasks.test.ts`, `TaskTablePage.test.tsx`, and `DashboardLayoutLogout.test.tsx`.

## Capabilities

- Cookie-authenticated SignalR `/hubs/tasks` with `MustChangePassword` blocking, strict string enums, and cross-Admin group isolation
- Live group add/evict sync and instant `SecurityStamp`-ordered WebSocket revocation
- Hybrid in-place SignalR cache patching + automatic reconnect reconciliation
- Optimistic `StatusDropdown` updates with targeted single-row rollback and inline error alert
- Accessible `TaskDetailModal` with live SignalR updates and inline status editing for assignees

## Impact

- Backend: `Program.cs`, `ConnectionTracker.cs`, `TaskHub.cs`, 10 handlers (`CreateTaskHandler`, `UpdateTaskHandler`, `UpdateTaskStatusHandler`, `RemoveTeamMemberHandler`, `CreateTeamHandler`, `UpsertTeamMemberHandler`, `ReassignOrphanedTeamHandler`, `AdminResetPasswordHandler`, `ResetPasswordHandler`, `ChangePasswordHandler`), `AuthIntegrationTests.cs`, `TaskHubIntegrationTests.cs`.
- Frontend: `apiClient.ts`, `taskCache.ts`, `signalr.ts`, `DashboardLayout.tsx`, `dialog.tsx`, `useTeamTasks.ts`, `StatusDropdown.tsx`, `taskColumns.tsx`, `TaskDetailModal.tsx`, `TaskTablePage.tsx`, 2 new + 4 updated Vitest suites.
- Dependencies: **zero** new npm or NuGet packages.

## Out of Scope

- Phase 5: `DeleteTaskHandler`, Trash, Restore, `DeactivateUserHandler`, `DeactivateAdminHandler`, soft-delete modal, `TrashPage.tsx`.
- Optimistic mutations on `TaskFormModal` (create/edit remain server-confirmed).
- Any toast npm library (`sonner`, `react-hot-toast`) or `Microsoft.AspNetCore.SignalR.Client` test package.

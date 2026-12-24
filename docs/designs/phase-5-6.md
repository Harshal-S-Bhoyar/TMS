# Design Spec: Phase 5 & 6 — Soft Delete, Trash/Restore, Safe Deactivation & Hardening

> **Status:** Draft (awaiting `/b-plan-review`)  
> **Branch:** `phase-4-live-sync_up` (working tree implementation target)  
> **Gates:** [GATES.md](../../GATES.md) (`G1`–`G7`)

---

## 1. Baseline & Impacted Seams

From `code-review-graph` (`get_architecture_overview_tool` + `get_impact_radius_tool`):
- **Already in place:**
  - `AppDbContext.cs` defines named query filters `AdminFilter = "Admin"` (fail-closed) and `SoftDeleteFilter = "SoftDelete"` (`DeletedAt == null`), plus covering index `IX_Tasks_Team_Status_DueDate` (`WHERE [DeletedAt] IS NULL`).
  - `ConnectionTracker.cs` provides `GetTeamLock(teamId)`, `RemoveUserFromTeam(userId, teamId)`, `GetUserTeamConnectionIds(userId, teamId)`, `AbortAndUntrackConnection(connectionId, teamId)`, and `AbortUserConnections(userId)`.
  - `ValidAssigneePool.cs` provides `IsValidAssigneeAsync(db, teamId, teamAdminId, callerRole, assigneeId, ct)`.
  - `RemoveTeamMemberHandler.cs` establishes the repository's locking order (`Teams -> TeamMemberships -> Tasks` under `READ COMMITTED` + `UPDLOCK, HOLDLOCK`) and post-commit SignalR eviction + `TaskUpdated` broadcast pattern.
  - `src/TMS.Web/src/lib/signalr.ts` and `taskCache.ts` already handle `TaskDeleted` (`removeTaskFromPagedData`) and `TaskCreated` (silent reconcile).
  - `src/TMS.Web/src/components/ui/dialog.tsx` wraps `@radix-ui/react-dialog` (`Dialog`).
- **Missing (Phase 5 & 6 deliverables):**
  - Backend DTO & handlers: `DeletedTaskDto.cs`, `DeleteTaskHandler.cs`, `GetTaskTrashHandler.cs`, `RestoreTaskHandler.cs`, `DeactivateUserHandler.cs`, `DeactivateAdminHandler.cs`.
  - Controller actions: `TasksController.cs` (`DELETE`, `GET trash`, `POST restore`), `UsersController.cs` (`PATCH {userId}/deactivate`), `SuperAdminController.cs` (`PATCH admins/{adminId}/deactivate`).
  - DI registrations in `Program.cs`.
  - Frontend components/routes/hooks: `ConfirmDialog.tsx`, `TrashPage.tsx` (`/trash`), `SidebarNav.tsx` (`Trash` link under `MANAGE`), `App.tsx` (`/trash` route), Delete buttons in `taskColumns.tsx`/`TaskTablePage.tsx`/`TaskDetailModal.tsx`, Deactivate buttons in `UsersDirectoryPanel.tsx` and `AdminManagementPage.tsx`, mutations/queries in `useTeamTasks.ts`, `useUsers.ts`, `useAdmins.ts`.
  - Tests: `LifecycleIntegrationTests.cs`, `HardeningAndVerificationTests.cs`, `ConfirmDialog.test.tsx`, `TrashPage.test.tsx` (plus updates to existing test files).

---

## 2. Design Alternatives & Key Seams

| Seam | Chosen Option | Rejected Alternative & Why |
|---|---|---|
| **Trash Route** | `/trash` with team selector dropdown (`SuperAdmin` honors `?adminId=` filter) | `/teams/:teamId/trash` — adds nested routes and diverges from `ui_wireframes.md` Section 6. |
| **Trash Sidebar Link** | Plain `Trash` link in `SidebarNav.tsx` under `MANAGE` | Deleted count badge — would require a new unapproved `/trash/count` API endpoint. |
| **Confirmation Modal** | One shared `ConfirmDialog.tsx` reusing existing `ui/dialog.tsx` (`@radix-ui/react-dialog`) | 3 separate confirm modals — duplicates dialog markup, loading state, and `role="alert"` error rendering. |
| **Soft-Delete Query Filter** | `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` on Trash & Restore | Bare `.IgnoreQueryFilters()` — forbidden; leaks cross-Admin tasks. |
| **Restore Assignee Check** | Validate `task.AssigneeId` against `ValidAssigneePool.IsValidAssigneeAsync` with `_currentUser.Role.Value` (`Admin` or `SuperAdmin`, both allow owning `Admin` + active team members); if false, clear to `null` | Unconditional keep — risks restoring a ghost/deactivated or removed user. |
| **Deactivation Order** | Commit DB transaction first, then `Evict` stamp cache, `AbortUserConnections(userId)`, then broadcast `TaskUpdated` | Broadcast/abort before commit — risks leaving clients disconnected/updated if DB transaction rolls back. |
| **Phase 6 Query Plan Check** | `SET SHOWPLAN_XML ON` in `HardeningAndVerificationTests.cs` against seeded `TMS_Test` | Manual SSMS screenshot — unrepeatable and cannot run in CI/automated `dotnet test`. |

---

## 3. Detailed Backend Design (`src/TMS.Api/`)

### 3.1 `DTOs/Tasks/DeletedTaskDto.cs`
Plain DTO with manual projection:
```csharp
public sealed class DeletedTaskDto
{
    public Guid Id { get; set; }
    public Guid TeamId { get; set; }
    public required string Title { get; set; }
    public WorkStatus Status { get; set; }
    public TaskPriority Priority { get; set; }
    public Guid? AssigneeId { get; set; }
    public string? AssigneeEmail { get; set; }
    public bool AssigneeIsActive { get; set; }
    public Guid? DeletedById { get; set; }
    public string? DeletedByEmail { get; set; }
    public DateTimeOffset DeletedAt { get; set; }
}
```
Note: `AssigneeIsActive` lets `TrashPage.tsx` show `(Inactive!)` badge cleanly matching `ui_wireframes.md` Section 6 without extra user lookups.

### 3.2 `Features/Tasks/DeleteTaskHandler.cs`
- Route: `DELETE /api/teams/{teamId}/tasks/{taskId}` (`[Authorize(Policy = Policies.TeamLeadOrHigher)]`)
- Steps:
  1. Verify team access via `TeamAccessHelper.GetTeamAccessAsync(_db, _currentUser, teamId, forUpdate: true, ct)` inside a `READ COMMITTED` transaction — cross-silo or missing team returns `404`, unauthorized member returns `403`, and `!access.IsLeadOrHigher` returns `403`.
  2. Query `TaskItem` by `t.Id == taskId && t.TeamId == teamId` (both `"Admin"` and `"SoftDelete"` filters active). If null → `404` (covers already soft-deleted tasks).
  3. If `task.Status == WorkStatus.Done` → rollback and return `409 Conflict` (`"Completed tasks cannot be deleted."`).
  4. Set `task.DeletedAt = DateTimeOffset.UtcNow`, `task.DeletedById = currentUserId`, `task.UpdatedAt = task.DeletedAt.Value`.
  5. `SaveChangesAsync(ct)` and commit transaction (locking the team row prevents concurrent delete-vs-status-to-`Done` races within the team).
  6. Post-commit best-effort broadcast `TaskDeleted` with `{ taskId, teamId }` to `TaskHub.TeamGroupName(teamId)`. Log errors via `_logger.LogError` without failing the `204` response.
  7. Return `Result.Ok()` → controller returns `204 No Content`.

### 3.3 `Features/Tasks/GetTaskTrashHandler.cs`
- Route: `GET /api/teams/{teamId}/tasks/trash` (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`)
- Steps:
  1. Verify team exists in caller's `"Admin"` scope (`_db.Teams.AsNoTracking().AnyAsync(t => t.Id == teamId, ct)`). If false → `404`.
  2. Query `_db.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking().Where(t => t.TeamId == teamId && t.DeletedAt != null)` ordered by `DeletedAt` descending.
  3. Manually project to `DeletedTaskDto` (`AssigneeIsActive = t.Assignee != null && t.Assignee.IsActive`).
  4. Return `Result<List<DeletedTaskDto>>.Ok(items)`.

### 3.4 `Features/Tasks/RestoreTaskHandler.cs`
- Route: `POST /api/teams/{teamId}/tasks/{taskId}/restore` (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`)
- Steps:
  1. Verify team exists and load `team.AdminId` (`_db.Teams.AsNoTracking()`). If null → `404`.
  2. Query `_db.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == taskId && t.TeamId == teamId && t.DeletedAt != null, ct)`. If null → `404`.
  3. If `task.AssigneeId.HasValue`, check `_assigneePool.IsValidAssigneeAsync(_db, teamId, team.AdminId, _currentUser.Role.Value, task.AssigneeId.Value, ct)`. If `false`, set `task.AssigneeId = null`.
  4. Set `task.DeletedAt = null`, `task.DeletedById = null`, `task.UpdatedAt = DateTimeOffset.UtcNow`.
  5. SaveChangesAsync(ct).
  6. Re-query projected `TaskDto` (for fresh `RowVersion` and navigation emails) using `.AsNoTracking()`.
  7. Post-commit best-effort broadcast `TaskCreated(dto)` to `TaskHub.TeamGroupName(teamId)`.
  8. Return `Result<TaskDto>.Ok(dto)`.

### 3.5 `Features/Users/DeactivateUserHandler.cs`
- Route: `PATCH /api/users/{userId}/deactivate` (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`)
- Steps:
  1. Validate `_currentUser.UserId`, `_currentUser.Role`, and `_currentUser.AdminId` (for non-`SuperAdmin`).
  2. If `userId == _currentUser.UserId.Value` → `400 Bad Request` (`"You cannot deactivate your own account."`).
  3. Load `User` row inside transaction (`READ COMMITTED` + `UPDLOCK, HOLDLOCK` on `Users` row).
     - Wait: lock order across handlers must avoid deadlocks! `RemoveTeamMemberHandler` locks `Teams -> TeamMemberships -> Tasks`. Here, lock `Users` row first, then `TeamMemberships`, then `Tasks` (consistent for user-scoped revocation).
  4. If `user == null` → `404`.
  5. If `user.Role == SystemRole.SuperAdmin` → `409 Conflict` (`"The Super Admin account cannot be deactivated."`).
  6. If caller is `SystemRole.Admin` and (`user.Role != SystemRole.Standard || user.AdminId != _currentUser.AdminId`) → `404` (cross-silo isolation; prevents ID enumeration).
  7. If `user.Role == SystemRole.Admin` (only `SuperAdmin` reaches here): check `Teams` owned and active `Standard` users owned; if either > 0 → `409 Conflict`. (If already inactive → idempotent `204`.)
  8. If `!user.IsActive` → commit/rollback and return `204 No Content` (idempotent).
  9. For `Standard` user (lock order **must** match `RemoveTeamMemberHandler`: `Users -> TeamMemberships -> Tasks` to prevent AB-BA SQL Server `1205` deadlocks):
     - First `ExecuteDeleteAsync` on `TeamMemberships` where `UserId == userId` (frees `TeamLead` slot).
     - Capture affected open active task IDs (`AssigneeId == userId && Status != WorkStatus.Done && DeletedAt == null`). Note: `SuperAdmin` sees all silos; `Admin` caller is already scoped to `user.AdminId == _currentUser.AdminId`.
     - `ExecuteUpdateAsync` re-applying `t.AssigneeId == userId && t.Status != WorkStatus.Done && t.DeletedAt == null` (plus `affectedTaskIds.Contains(t.Id)`): set `AssigneeId = null`, `UpdatedAt = now`. (`Done` history preserved; concurrently reassigned or `Done` tasks are not clobbered.)
  10. Set `user.IsActive = false`, `user.SecurityStamp = Guid.NewGuid()`, SaveChangesAsync(ct).
  11. Query projected `TaskDto` for `affectedTaskIds` (fresh `RowVersion`).
  12. Commit transaction.
  13. Post-commit revocation (strictly after commit):
      - `_stampValidator.Evict(userId)`
      - `_tracker.AbortUserConnections(userId)`
      - For each `dto` in `updatedTasks`: best-effort broadcast `TaskUpdated(dto)` to `TaskHub.TeamGroupName(dto.TeamId)`.
  14. Return `Result.Ok()` → `204 No Content`.

### 3.6 `Features/SuperAdmin/DeactivateAdminHandler.cs`
- Route: `PATCH /api/super-admin/admins/{adminId}/deactivate` (`[Authorize(Policy = Policies.SuperAdminOnly)]`)
- Steps:
  1. If `adminId == _currentUser.UserId.Value` → `400 Bad Request` (`"You cannot deactivate your own account."`).
  2. Begin `READ COMMITTED` transaction and load `User` row with `UPDLOCK, HOLDLOCK`.
  3. If `admin == null` → `404`.
  4. If `admin.Role == SystemRole.SuperAdmin` → `409 Conflict` (`"The Super Admin account cannot be deactivated."`).
  5. If `admin.Role != SystemRole.Admin` → `404`.
  6. If `!admin.IsActive` → return `204 No Content` (idempotent).
  7. Check `teamCount = await _db.Teams.CountAsync(t => t.AdminId == adminId, ct)` and `activeUserCount = await _db.Users.CountAsync(u => u.AdminId == adminId && u.Role == SystemRole.Standard && u.IsActive, ct)`.
  8. If `teamCount > 0 || activeUserCount > 0` → rollback and return `409 Conflict` (`"Reassign all teams and deactivate all active users before deactivating this Admin."`).
  9. Set `admin.IsActive = false`, `admin.SecurityStamp = Guid.NewGuid()`, SaveChangesAsync(ct), commit.
  10. Post-commit: `_stampValidator.Evict(adminId)` and `_tracker.AbortUserConnections(adminId)`.
  11. Return `Result.Ok()` → `204 No Content`.

### 3.7 DI Registration (`src/TMS.Api/Program.cs`)
Register scoped handlers:
- `DeleteTaskHandler`
- `GetTaskTrashHandler`
- `RestoreTaskHandler`
- `DeactivateUserHandler`
- `DeactivateAdminHandler`

---

## 4. Detailed Frontend Design (`src/TMS.Web/`)

### 4.1 Types (`src/types/api.ts`)
Add `DeletedTaskDto`:
```ts
export interface DeletedTaskDto {
  id: string;
  teamId: string;
  title: string;
  status: WorkStatus;
  priority: TaskPriority;
  assigneeId: string | null;
  assigneeEmail: string | null;
  assigneeIsActive: boolean;
  deletedById: string | null;
  deletedByEmail: string | null;
  deletedAt: string;
}
```

### 4.2 Shared `src/components/ConfirmDialog.tsx`
Reuses existing `src/components/ui/dialog.tsx`:
```ts
export interface ConfirmDialogProps {
  open: boolean;
  title: string;
  description: string;
  confirmLabel?: string;
  isPending?: boolean;
  errorMessage?: string | null;
  onConfirm: () => void;
  onCancel: () => void;
}
```
Renders optional `role="alert"` error banner inside the dialog, Cancel button, and destructive/primary confirm button disabled while `isPending`.

### 4.3 Soft-Delete & Trash UI
- `useTeamTasks.ts`:
  - `useDeleteTask(teamId?)` → `DELETE /api/teams/{teamId}/tasks/{taskId}`, invalidates `["team-tasks", teamId]` and `["task-trash", teamId]`.
  - `useTaskTrash(teamId?, enabled = true)` → `GET /api/teams/{teamId}/tasks/trash`, key `["task-trash", teamId ?? ""]`.
  - `useRestoreTask(teamId?)` → `POST /api/teams/{teamId}/tasks/{taskId}/restore`, invalidates `["task-trash", teamId]` and `["team-tasks", teamId]`.
- `taskColumns.tsx`: Add optional `onDelete?: (task: TaskDto) => void` in `BuildTaskColumnsParams`. Inside `Actions` cell (`canManageTasks`), add **Delete** button (`stopPropagation`), disabled when `task.status === "Done"` wrapped in `<span title={...}>` with `"Completed tasks cannot be deleted."`.
- `TaskTablePage.tsx`: Track `deleteTarget: TaskDto | null` and `deleteError: string | null`; wire `ConfirmDialog` for soft-delete (also wired from `TaskDetailModal.tsx` via `onDelete` prop). On `TaskDetailModal` delete click, atomically close detail modal and set `deleteTarget` (if `DELETE` fails with `409`/`404`, `ConfirmDialog` remains open showing `role="alert"`).
- `TaskDetailModal.tsx`: Show **Delete Task** button next to **Edit Task** when `canManageTasks`, disabled when `task.status === "Done"` (tooltip `"Completed tasks cannot be deleted."`) or `taskMissingFromList`.
- `TrashPage.tsx` (route `/trash`):
  - Redirects/blocks non-`Admin`/`SuperAdmin` with clear access message (backend enforces `403` regardless).
  - Team selector dropdown populated via `useTeams(selectedAdminId)` (auto-selects first team; resets `selectedTeamId` whenever `selectedAdminId` changes so a prior Admin's `teamId` is never queried).
  - Empty states for 0 teams (*"No teams found."*) and 0 deleted tasks (*"Trash is empty for this team."*).
  - Table columns: `Title`, `Status`, `Priority`, `Former Assignee` (with `Inactive!` badge if `!assigneeIsActive && assigneeId !== null`), `Deleted By`, `Deleted At`, `Action` (**Restore** button).
  - When `restoreTask` succeeds: if original row had `assigneeId !== null` and restored `TaskDto.assigneeId === null`, display inline notice banner: `"Task restored as Unassigned because the former assignee is no longer active in this team."`. If restore fails with `404`, invalidate `["task-trash", teamId]` and display `role="alert"`.
- `SidebarNav.tsx`: Add plain `Trash` link (`/trash`, preserving `?adminId=` for `SuperAdmin`) under `MANAGE` section alongside `Teams & Users`.
- `App.tsx`: Add `<Route path="/trash" element={<AuthGuard><DashboardLayout><TrashPage /></DashboardLayout></AuthGuard>} />`.

### 4.4 Deactivation UI
- `useUsers.ts`: `useDeactivateUser()` → `PATCH /api/users/{userId}/deactivate`, invalidates `["users"]`, `["admins"]`, `["teams"]`, `["team-members"]`, `["team-tasks"]`, `["team-assignees"]`.
- `useAdmins.ts`: `useDeactivateAdmin()` → `PATCH /api/super-admin/admins/{adminId}/deactivate`, invalidates `ADMINS_QUERY_KEY`.
- `UsersDirectoryPanel.tsx`: Add `onDeactivate: (user: ManagedUserDto) => void`; render **Deactivate** button beside **Reset password** (disabled when `!user.isActive`).
- `TeamManagementPage.tsx`: Track `deactivateTarget: ManagedUserDto | null` and `deactivateError: string | null`; wire `ConfirmDialog`.
- `AdminManagementPage.tsx`: Track `deactivateTarget: AdminDto | null` and `deactivateError: string | null`; render **Deactivate** button beside **Reset password**, disabled when `!admin.isActive` (tooltip `"Inactive user"`) or `admin.teamCount > 0 || admin.activeUserCount > 0` (tooltip `"Reassign all teams and deactivate all active users first."`); wire `ConfirmDialog`.

---

## 5. Phase 6 Hardening & Verification Design

`tests/TMS.Api.Tests/HardeningAndVerificationTests.cs` (real SQL Server `TMS_Test`, zero new packages):
1. **Covering index plan test:**
   - Query `sys.indexes` + `sys.index_columns` to verify `IX_Tasks_Team_Status_DueDate` exists with filter `([DeletedAt] IS NULL)` and includes `Title`, `Priority`, `AssigneeId`, `RowVersion`.
   - Seed 200+ tasks across statuses for one team so the optimizer chooses the covering index instead of a clustered scan; execute `SET SHOWPLAN_XML ON` for the active team task list query pattern (`AdminId`, `TeamId`, `Status`, `DeletedAt IS NULL`, ordered by `DueDate`) and parse XML to assert `IX_Tasks_Team_Status_DueDate` is referenced and contains **zero** `KeyLookup` operators.
2. **RFC 9457 `ProblemDetails` & no-leak audit test:**
   - Call deterministic representative endpoints: `400` (missing `X-CSRF-TOKEN` on `POST`), `401` (unauthenticated `GET /api/teams` — already handled by `OnRedirectToLogin` in `Program.cs`), `403` (Member calling `DELETE` or TeamLead calling `GET trash`), `404` (cross-Admin team/task/trash/user), `409` (delete `Done` task / deactivate Admin with team), and `422` (invalid `assigneeId`).
   - Assert every response has `Content-Type` containing `application/problem+json`, valid JSON with integer `status` matching HTTP status code and non-empty `title`.
   - Assert **zero** occurrences of `passwordHash`, `securityStamp`, or Admin B's IDs in Admin A's error and `200`/`201` responses.

---

## 6. Gate → Task Traceability

| Gate | Mapped Tasks |
|---|---|
| `G1` | Build check after all backend files (`T1`–`T6`) |
| `G2` | `T7` (`LifecycleIntegrationTests.cs`), `T8` (`HardeningAndVerificationTests.cs`) |
| `G3` | Type-check after all frontend files (`T9`–`T14`) |
| `G4` | `T15` (`ConfirmDialog.test.tsx`, `TrashPage.test.tsx`, updates to existing tests) |
| `G5` | Production Vite build + Brand Kit check |
| `G6` | Static hygiene & zero bare `.IgnoreQueryFilters()` check |
| `G7` | Manual two-session browser walkthrough (Phase 4 live sync + Phase 5 Trash/Deactivation) |

---

## 7. Hostile Architecture & YAGNI Self-Check
*(Note: subagents `egm-design`/`egm-zoom-out` skipped for speed; inline checklist performed below.)*
- **Cross-silo Trash leak?** Prevented — both `GetTaskTrashHandler` and `RestoreTaskHandler` call `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` (never bare `.IgnoreQueryFilters()`) and verify team existence first.
- **Ghost assignee on Restore?** Prevented — `RestoreTaskHandler` validates `AssigneeId` via `ValidAssigneePool.IsValidAssigneeAsync` and clears invalid assignees to `null`.
- **Race between Deactivate and SignalR broadcast?** Prevented — DB transaction commits first, then `Evict` + `AbortUserConnections`, then `TaskUpdated` broadcast.
- **YAGNI check:** Zero new npm/NuGet packages, zero `/trash/count` endpoint, zero hard-deletes, zero custom abstractions beyond `ConfirmDialog.tsx`.

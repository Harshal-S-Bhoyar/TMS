# TMS Phase 7 Design Spec — Reassign Standard User & Soft-Delete Teams

## 1. Grounding & Terminology

- Follows canonical glossary in `project_context.md`: **Super Admin**, **Admin**, **Standard** user, **Team**, **Team Lead**, **Member**, **Task**, **Status** (`ToDo`, `InProgress`, `Done`).
- Extends existing Phase 0–6 contracts without altering already-applied EF Core migrations, adding zero new NuGet or npm packages, and keeping beginner-friendly C#/React style per `AGENTS.md`.
- **Two features in scope:**
  1. **Reassign `Standard` User** (`POST /api/super-admin/users/{userId}/reassign`, `SuperAdminOnly`).
  2. **Soft-Delete Teams, Team Trash & Restore** (`DELETE /api/teams/{teamId}`, `GET /api/teams/trash`, `POST /api/teams/{teamId}/restore`, `SuperAdminOnly`).
- **Bugfix included:** Move active team existence check before the task query in `GetTaskTrashHandler.cs` so `GET /api/teams/{teamId}/tasks/trash` returns `404` for soft-deleted teams even when they hold trashed tasks.
- **Hardening included:** Put `SuperAdmin` inside `teamLock` + `IsAuthorizedForTeamAsync` re-check in `TaskHub.OnConnectedAsync` so a concurrent `DELETE /api/teams/{teamId}` cannot leave a ghost SignalR group subscription.
- **Explicit non-goals:** No new packages, no hard-deleting teams/users/tasks, no bare `.IgnoreQueryFilters()`, no editing already-applied migrations, no shared base handlers across slices, and the separate live sync bug investigation remains its own track.

---

## 2. Design Alternatives Considered (`egm-brainstorm` & `design-an-interface`)

| Seam | Chosen Design | Rejected Alternative & Why |
| :--- | :--- | :--- |
| Team deletion model | Soft-delete with `DeletedAt`/`DeletedById`, `"SoftDelete"` query filter, filtered `UX_Teams_AdminId_Name` (`WHERE [DeletedAt] IS NULL`) | Hard-delete empty teams only (rejected in preplan Q1 in favor of reversible soft-delete); cascade-delete all tasks (violates `Done` task history protection). |
| `TeamMemberships` on team soft-delete | Require `memberCount == 0` (`409` otherwise) before soft-deleting | Auto-delete memberships on delete (more destructive) or keep memberships (leaks ghost `isTeamLead = true` in `GetUsersHandler`, `LoginHandler`, `GetMeHandler`, `TaskHub`). |
| Team Trash & Restore auth | `SuperAdminOnly` | `AdminOrSuperAdmin` (rejected in preplan Q5 — Admins manage users/tasks, only SuperAdmin deletes/restores teams). |
| Restore under inactive owner Admin | Optional `TargetAdminId` on `POST /api/teams/{teamId}/restore` (1-step modal when owner Admin is inactive) | Two-step separate reassign-deleted-team then restore (more friction; rejected in preplan Q6). |
| `Admin.teamCount` / Admin deactivation | Active teams only (`DeletedAt == null` via `"SoftDelete"` filter) | Counting soft-deleted teams (would prevent Admin deactivation when only soft-deleted teams remain). |
| SignalR eviction on team delete | Add `GetAllTeamConnectionIds(Guid teamId)` on `ConnectionTracker` and remove all connections including `SuperAdmin` (plus fix `TaskHub.OnConnectedAsync`) | Reuse `GetNonSuperAdminTeamConnectionIds` (would keep SuperAdmin subscribed to a soft-deleted team's group). |
| Delete Team UI confirmation | Reuse existing `ConfirmDialog.tsx` | New dedicated modal (unnecessary duplication). |
| Frontend hook placement for reassign user | `useReassignUser` in `features/super-admin/useAdmins.ts` (matches `useReassignTeam` and `SuperAdminController`) | Putting it in `features/teams/useUsers.ts` (splits SuperAdmin endpoint hooks across feature folders). |

---

## 3. Database Schema & Migration (`AddTeamSoftDeleteFields`)

### 3.1 Entity Update (`src/TMS.Api/Common/Data/Entities/Team.cs`)
- Add:
  - `public DateTimeOffset? DeletedAt { get; set; }`
  - `public Guid? DeletedById { get; set; }`
  - `public User? DeletedBy { get; set; }`

### 3.2 Fluent API (`src/TMS.Api/Common/Data/AppDbContext.cs` — `ConfigureTeam`)
- Add FK:
  - `entity.HasOne(x => x.DeletedBy).WithMany().HasForeignKey(x => x.DeletedById).OnDelete(DeleteBehavior.Restrict);`
- Replace `UX_Teams_AdminId_Name`:
  - `entity.HasIndex(x => new { x.AdminId, x.Name }).IsUnique().HasFilter("[DeletedAt] IS NULL").HasDatabaseName("UX_Teams_AdminId_Name");`
- Add Named Query Filter alongside existing `AdminFilter`:
  - `entity.HasQueryFilter(SoftDeleteFilter, x => x.DeletedAt == null);`

### 3.3 Impact on Existing Queries
- `GetTeamsHandler`, `GetAdminsHandler`, `DeactivateAdminHandler`, `TeamAccessHelper`, `TaskHub` automatically hide soft-deleted teams (`DeletedAt == null`).
- `CreateTeamHandler` and `ReassignOrphanedTeamHandler` post-commit `stillOwned` checks automatically exclude soft-deleted teams.
- `DeactivateUserHandler` post-commit `stillOwned` check (which calls `.IgnoreQueryFilters([AppDbContext.AdminFilter])`) keeps `SoftDeleteFilter` active, so it skips broadcasting to soft-deleted teams.
- `GetTaskTrashHandler` MUST verify active team existence (`_db.Teams.AsNoTracking().AnyAsync(t => t.Id == teamId, ct)`) **before** querying `_db.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])`, returning `404` for soft-deleted teams even when they hold trashed tasks.
- Existing `FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")` calls continue composing EF's active `SoftDeleteFilter` (returning `null` / `404` on soft-deleted rows). `RestoreTeamHandler` MUST call `_db.Teams.FromSqlInterpolated(...)` before chaining `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()`.

---

## 4. API Contracts & DTOs

### 4.1 `POST /api/super-admin/users/{userId}/reassign` (`SuperAdminOnly`)

**DTOs (`src/TMS.Api/DTOs/SuperAdmin/`):**
- `ReassignUserRequest`:
  - `[Required] public Guid? TargetAdminId { get; set; }` (matches `ReassignTeamRequest.cs`)
- `ReassignUserResultDto`:
  - `public required Guid UserId { get; init; }`
  - `public required Guid OldAdminId { get; init; }`
  - `public required Guid NewAdminId { get; init; }`
  - `public required int TasksUnassigned { get; init; }`

**Error Codes (`application/problem+json`):**
- `401 Unauthorized`: unauthenticated caller.
- `403 Forbidden`: non-`SuperAdmin` caller.
- `400 Bad Request`: missing/empty `targetAdminId`, or `targetAdminId == oldAdminId`.
- `404 Not Found`: user missing, or `user.Role != SystemRole.Standard` (no Admin/SuperAdmin role leak).
- `409 Conflict`: user is inactive (`!user.IsActive`), or SQL Server deadlock (`1205`) via `GlobalExceptionHandler`.
- `422 Unprocessable Entity`: `targetAdmin` missing, inactive, or `Role != SystemRole.Admin`.

**Transaction & Post-Commit Flow (`Features/SuperAdmin/ReassignUserHandler.cs`):**
1. Validate caller `UserId` (`401`) and `request.TargetAdminId` (`400`).
2. Open `READ COMMITTED` transaction.
3. Lock **both** `userId` and `targetAdminId` rows in `Users WITH (UPDLOCK, HOLDLOCK)` in **deterministic `Guid` order** (`firstId < secondId`) to prevent AB-BA deadlocks between concurrent opposite reassigns/deactivations.
4. Validate source `user`:
   - `null` or `Role != SystemRole.Standard` or `!user.AdminId.HasValue` → rollback, `404`.
   - `!user.IsActive` → rollback, `409`.
   - Capture `Guid oldAdminId = user.AdminId.Value;` before any mutation.
   - `targetAdminId == oldAdminId` → rollback, `400`.
5. Validate `targetAdmin`:
   - `null` or `!targetAdmin.IsActive` or `targetAdmin.Role != SystemRole.Admin` → rollback, `422`.
6. Delete all `TeamMemberships` where `m.UserId == userId` (`ExecuteDeleteAsync`) — frees any `TeamLead` slot.
7. Query `affectedTaskIds` where `t.AssigneeId == userId && t.AdminId == oldAdminId && t.Status != WorkStatus.Done && t.DeletedAt == null`.
8. If `affectedTaskIds.Count > 0`:
   - `int tasksUnassigned = await ...ExecuteUpdateAsync(...)` re-applying **all** predicates:
     `affectedTaskIds.Contains(t.Id) && t.AssigneeId == userId && t.AdminId == oldAdminId && t.Status != WorkStatus.Done && t.DeletedAt == null`
     setting `AssigneeId = null` and `UpdatedAt = now` (`now = DateTimeOffset.UtcNow`, matching SQL Server `datetimeoffset(7)` precision).
   - Re-read `updatedTasks` only for rows where `affectedTaskIds.Contains(t.Id) && t.AssigneeId == null && t.UpdatedAt == now && t.Status != WorkStatus.Done && t.DeletedAt == null` (prevents broadcasting bogus `TaskUpdated` for a task reassigned concurrently between SELECT and UPDATE).
9. Clear `AssigneeId = null` on soft-deleted non-`Done` tasks where `t.AssigneeId == userId && t.AdminId == oldAdminId && t.Status != WorkStatus.Done && t.DeletedAt != null` via `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` (prevents cross-silo email leaks in Task Trash; excluded from `tasksUnassigned` and `TaskUpdated` broadcasts).
10. Update `user.AdminId = targetAdminId`, `user.SecurityStamp = Guid.NewGuid()`, call `SaveChangesAsync`, commit.
10. Post-commit (strictly after `CommitAsync`):
    - `_stampValidator.Evict(userId)`
    - `_tracker.AbortUserConnections(userId)`
    - For each `dto` in `updatedTasks`: acquire `_tracker.GetTeamLock(dto.TeamId)`, verify `stillOwned` (`t.Id == dto.TeamId && t.AdminId == oldAdminId` with `.IgnoreQueryFilters([AppDbContext.AdminFilter])`, leaving `SoftDeleteFilter` active), broadcast `TaskUpdated(dto)` to `team-{dto.TeamId}`, log failures without failing the HTTP response, release lock.
11. Return `200 OK` with `ReassignUserResultDto { UserId, OldAdminId, NewAdminId, TasksUnassigned = tasksUnassigned }`.

*(Lock-order note: `ReassignUserHandler` uses `Users -> TeamMemberships -> Tasks`, matching `DeactivateUserHandler`. `ReassignOrphanedTeamHandler` and `RestoreTeamHandler` use `Teams -> Users -> Tasks`; concurrent cross-order deadlocks are mapped to `409 Conflict` by `GlobalExceptionHandler`.)*

---

### 4.2 `DELETE /api/teams/{teamId}` (`SuperAdminOnly`)

**Handler:** `src/TMS.Api/Features/Teams/DeleteTeamHandler.cs`
- Route: `[HttpDelete("{teamId:guid}")]` with explicit `[Authorize(Policy = Policies.SuperAdminOnly)]` (`TeamsController` has no class-level `[Authorize]`). Registered via `builder.Services.AddScoped<DeleteTeamHandler>()` in `Program.cs`.

**Error Codes:**
- `401` / `403` for unauthenticated / non-`SuperAdmin`.
- `404 Not Found`: team missing or already soft-deleted.
- `409 Conflict`: `TeamMemberships.Count > 0` (`"Remove all team members before deleting this team."`) OR active open tasks exist (`t.TeamId == teamId && t.Status != WorkStatus.Done && t.DeletedAt == null`, `"Close or delete all open tasks before deleting this team."`).

**Transaction & Post-Commit Flow:**
1. Validate caller `UserId` (`401`).
2. Open `READ COMMITTED` transaction.
3. Lock team row via `TeamAccessHelper.LockTeamAsync` (active only; `"SoftDelete"` filter hides already-deleted teams → `404`).
4. Check `TeamMemberships.AnyAsync(m => m.TeamId == teamId, ct)` → rollback, `409`.
5. Check `Tasks.AnyAsync(t => t.TeamId == teamId && t.Status != WorkStatus.Done, ct)` (both `"Admin"` and `"SoftDelete"` filters active) → rollback, `409`.
6. Update `Teams` where `t.Id == teamId && t.DeletedAt == null` via `ExecuteUpdateAsync` setting `DeletedAt = now`, `DeletedById = currentUserId` (if affected != 1, rollback and return `404`).
7. Commit.
8. Post-commit inside `try/catch/finally` under `_tracker.GetTeamLock(teamId)` (always releasing lock in `finally`):
   - Re-check `bool stillDeleted = await _db.Teams.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter, AppDbContext.AdminFilter]).AnyAsync(t => t.Id == teamId && t.DeletedAt != null, CancellationToken.None);`.
   - Only when `stillDeleted == true`, call `_tracker.GetAllTeamConnectionIds(teamId)` (new helper in `ConnectionTracker.cs` including `SuperAdmin`), remove each from `team-{teamId}` via `RemoveFromGroupAsync` + `RemoveConnectionFromTeam`; on error call `_tracker.AbortAndUntrackConnection(connectionId, teamId)` (mirroring `RemoveTeamMemberHandler.cs`).
9. Return `204 No Content`.

---

### 4.3 `GET /api/teams/trash` (`SuperAdminOnly`)

**DTO (`src/TMS.Api/DTOs/Teams/DeletedTeamDto.cs`):**
- `Guid Id`
- `string Name`
- `Guid AdminId`
- `string AdminEmail`
- `bool AdminIsActive`
- `Guid? DeletedById`
- `string? DeletedByEmail`
- `DateTimeOffset DeletedAt`
- `int TaskCount` (total tasks for the team: active `Done` + soft-deleted, computed via `IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` on `_db.Teams` projection or separate grouped query if EF filter propagation needs verification).

**Handler:** `src/TMS.Api/Features/Teams/GetTeamTrashHandler.cs`
- Route: `[HttpGet("trash")]` with explicit `[Authorize(Policy = Policies.SuperAdminOnly)]` (optional `?adminId={guid}`).
- Queries `_db.Teams.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking().Where(t => t.DeletedAt != null)` (optional `&& t.AdminId == adminId.Value`), ordered by `DeletedAt` descending.
- Unknown or non-`Admin` `adminId` returns `200 OK` with `[]`.
- Returns `200 OK` with `List<DeletedTeamDto>`.

---

### 4.4 `POST /api/teams/{teamId}/restore` (`SuperAdminOnly`)

**DTO (`src/TMS.Api/DTOs/Teams/RestoreTeamRequest.cs`):**
- `public Guid? TargetAdminId { get; init; }` (body optional; treat `null` body as empty request).

**Handler:** `src/TMS.Api/Features/Teams/RestoreTeamHandler.cs`
- Route: `[HttpPost("{teamId:guid}/restore")]` with explicit `[Authorize(Policy = Policies.SuperAdminOnly)]` and `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RestoreTeamRequest? request`. Registered via `AddScoped<RestoreTeamHandler>()` in `Program.cs`.

**Error Codes:**
- `401` / `403` for unauthenticated / non-`SuperAdmin`.
- `404 Not Found`: team missing or not soft-deleted (`DeletedAt == null`).
- `400 Bad Request`: owner Admin is active AND caller passed a different `TargetAdminId` (`"Use reassign team to move an active Admin's team."`).
- `409 Conflict`:
  - Owner Admin is inactive AND `TargetAdminId` is omitted/empty (`"Select an active target Admin to restore this team."`).
  - Active team with same `Name` already exists under effective Admin (also catch `Exception ex` when `GlobalExceptionHandler.IsUniqueConstraintViolation(ex)` on the `ExecuteUpdateAsync` call to return a clear `409` message).
  - Concurrent restore conflict (`updatedTeams != 1`).
- `422 Unprocessable Entity`: supplied `TargetAdminId` does not belong to an active `Admin`.

**Transaction & Post-Commit Flow:**
1. Validate caller `UserId` (`401`).
2. Open `READ COMMITTED` transaction.
3. Lock team row with `_db.Teams.FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}").IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).AsNoTracking()`.
4. If `team == null || team.DeletedAt == null` → rollback, `404`.
5. **Always lock `ownerAdmin`** with `SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {team.AdminId}` (if also locking a different `targetAdminId`, lock both in deterministic `Guid` order).
6. Determine `effectiveAdmin`:
   - If `ownerAdmin != null && ownerAdmin.IsActive && ownerAdmin.Role == SystemRole.Admin`:
     - If `request?.TargetAdminId.HasValue == true && request.TargetAdminId.Value != Guid.Empty && request.TargetAdminId.Value != ownerAdmin.Id` → rollback, `400`.
     - `effectiveAdmin = ownerAdmin`; `isMovingAdmin = false`.
   - Else (owner Admin is inactive):
     - If `request?.TargetAdminId == null || request.TargetAdminId.Value == Guid.Empty` → rollback, `409`.
     - Validate locked `targetAdmin`: must exist, `IsActive == true`, `Role == SystemRole.Admin` (else rollback, `422`).
     - `effectiveAdmin = targetAdmin`; `isMovingAdmin = true`.
7. Check active name collision under `effectiveAdmin.Id` (`t.AdminId == effectiveAdmin.Id && t.Name == team.Name && t.Id != teamId`, `SoftDeleteFilter` active) → rollback, `409`.
8. Update `Teams` via `IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(t => t.Id == teamId && t.DeletedAt != null).ExecuteUpdateAsync(...)` setting `DeletedAt = null`, `DeletedById = null`, and `AdminId = effectiveAdmin.Id` inside `try/catch (Exception ex) when (GlobalExceptionHandler.IsUniqueConstraintViolation(ex))` returning `409` (and if affected != 1 → rollback, `409`).
9. If `isMovingAdmin`:
   - Update ALL tasks (active + soft-deleted) via `IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(t => t.TeamId == teamId)` setting `AdminId = effectiveAdmin.Id`, `UpdatedAt = now`.
   - Clear `AssigneeId = null` on ALL non-`Done` tasks (active + soft-deleted) via `IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(t => t.TeamId == teamId && t.Status != WorkStatus.Done && t.AssigneeId != null)` setting `AssigneeId = null`, `UpdatedAt = now`. (Prevents cross-silo email leaks in Task Trash; preserves `Done` history.)
10. Commit.
11. Post-commit inside `try/catch/finally` under `_tracker.GetTeamLock(teamId)`:
    - Re-verify `stillOwned` (`t.Id == teamId && t.AdminId == effectiveAdmin.Id` with `.IgnoreQueryFilters([AppDbContext.AdminFilter])`, keeping `SoftDeleteFilter` active so `DeletedAt == null` is enforced).
    - If `stillOwned`, call `_tracker.AddScopeConnectionsToTeam(effectiveAdmin.Id, teamId)` (includes target Admin + `SuperAdmin` connections) and `Groups.AddToGroupAsync(...)`; on per-connection error call `_tracker.RemoveConnectionFromTeam(connectionId, teamId)`.
12. Return `200 OK` with full `TeamDto` (`Id = team.Id`, `Name = team.Name`, `AdminId = effectiveAdmin.Id`, `AdminEmail = effectiveAdmin.Email`, `LeadUserId = null`, `LeadEmail = null`, `MemberCount = 0`, `CreatedAt = team.CreatedAt`).

---

### 4.5 `TaskHub.OnConnectedAsync` & `ConnectionTracker` Updates
- **`ConnectionTracker.cs`:** Add `GetAllTeamConnectionIds(Guid teamId)` (returns all connection IDs subscribed to `teamId`, including `SuperAdmin`).
- **`TaskHub.cs`:** Remove the unlocked `SuperAdmin` fast-path so **all** roles (including `SuperAdmin`) acquire `_tracker.GetTeamLock(teamId)` and re-check `IsAuthorizedForTeamAsync` (which respects `Team.SoftDeleteFilter`) before calling `TryAddConnectionToTeam` and `Groups.AddToGroupAsync`.

---

## 5. Frontend Design (`src/TMS.Web/`)

All components use Brand Kit tokens (`Documents/TMS_brand_kit.html`), named function exports, plain `useState`/`interface`, and no new npm packages. `ProblemDetails` alerts render `error.detail ?? error.title ?? "..."` (because `ApiControllerBase` puts `Result.Fail` messages in `title`). Note `TeamManagementPage.tsx` (176 lines) and `TrashPage.tsx` (188 lines) already exceed the ~150-line guideline; keep new Phase 7 UI in child components (`ReassignUserModal`, `DeletedTeamsTable`, `RestoreTeamModal`) rather than bloating those pages.

| File | Action | Purpose |
| :--- | :--- | :--- |
| `src/types/api.ts` | Edit | Add `ReassignUserRequest`, `ReassignUserResultDto`, `DeletedTeamDto`, `RestoreTeamRequest`. |
| `src/features/super-admin/useAdmins.ts` | Edit | Add `useReassignUser()` (typed with `ApiError`) calling `POST /api/super-admin/users/{userId}/reassign`; invalidate `users`, `admins`, `teams`, `team-members`, `team-tasks`, `task-trash`, `team-assignees` in `onSuccess` and in `onError` for `404`/`409` (plus `admins` on `422`). |
| `src/features/teams/useTeams.ts` | Edit | Add `useDeleteTeam()`, `useTeamTrash(adminId, enabled)`, `useRestoreTeam()` (all typed with `ApiError`; `useRestoreTeam` always sends `body: payload ?? {}` so `Content-Type: application/json` is set) invalidating `teams`, `team-trash`, `team-members`, `team-tasks`, `task-trash`, `team-assignees`, `admins` in `onSuccess` and in `onError` for `404`/`409`. |
| `src/features/teams/ReassignUserModal.tsx` | New | Flat modal modeled on `ReassignTeamModal.tsx`: excludes current `adminId` and inactive Admins, handles `adminsQuery.isError`/empty targets, closes on success and passes `tasksUnassigned` notice to `TeamManagementPage`, and renders inline `role="alert"` errors. |
| `src/features/teams/UsersDirectoryPanel.tsx` | Edit | Add optional `onReassign?: (user: ManagedUserDto) => void`; render `Reassign` button (disabled when `!user.isActive`, wrapped in `<span title={...}>`) only when provided (`SuperAdmin` only). |
| `src/features/teams/TeamsPanel.tsx` | Edit | Add optional `onDeleteTeam?: (team: TeamDto) => void`; render `Delete` button in the card footer row alongside `View tasks` (never nested inside the selection `<button>`), `SuperAdmin` only, disabled when `team.memberCount > 0` with `<span title="Remove all members before deleting this team.">`. Backend still enforces `409` for active open tasks. |
| `src/features/teams/TeamManagementPage.tsx` | Edit | Wire `ReassignUserModal` (`SuperAdmin` only) and reuse `ConfirmDialog` for Delete Team (`SuperAdmin` only, keeping dialog open on `409` inline error, clearing `selectedTeamId` after deletion). Reset `reassignTarget`, `deleteTeamTarget`, and `deleteTeamError` when `selectedAdminId` changes. |
| `src/features/tasks/DeletedTeamsTable.tsx` | New | Table showing deleted team name, owner Admin email + `Inactive!` badge when `!adminIsActive`, deleted-by email, deleted date, total task count, loading/error/empty states, and `Restore` button. |
| `src/features/tasks/RestoreTeamModal.tsx` | New | Shown when restoring a deleted team whose owner Admin is inactive; calls `useAdmins(open)` for active Admins dropdown, handles empty list / `adminsQuery.isError`, displays inline `role="alert"` `409`/`422` errors. |
| `src/features/tasks/TrashPage.tsx` | Edit | Add `Tasks` / `Teams` tabs (`Teams` tab `SuperAdmin` only). Move `teamsQuery.isPending`, `teamsQuery.isError`, and `teams.length === 0` states **inside the `Tasks` tab panel** so `SuperAdmin` can still switch to `Teams` and restore the last deleted team even if `GET /api/teams` is empty or fails. On `selectedAdminId` (the existing SuperAdmin filter selector) change, reset modal and notice state (keep current tab). Wire 1-click restore when `adminIsActive`, `RestoreTeamModal` when `!adminIsActive`, and preserve `?adminId=` on `GET /api/teams/trash`. |

---

## 6. Test Plan

- **Backend (`tests/TMS.Api.Tests/UserReassignAndTeamSoftDeleteTests.cs`):**
  - Reassign User: `403`, `400` (missing/same), `404` (missing/Admin/SuperAdmin), `409` (inactive), `422` (missing/inactive/Standard target); happy path frees `TeamLead` slot, deletes memberships, unassigns open non-deleted tasks keeping `Done` + trashed, updates `AdminId` and both Admins' `activeUserCount`, rotates `SecurityStamp` (next HTTP request `401`), aborts SignalR connection, broadcasts `TaskUpdated`.
  - Delete Team: `403` (Admin/TeamLead/Member), `404` (missing/already deleted), `409` (`memberCount > 0`), `409` (active open task); succeeds (`204`) with `0` members and `Done` + trashed tasks; hides team from `GET /api/teams`, `GET /api/teams/{teamId}/tasks`, `GET /api/teams/{teamId}/tasks/trash` (`404`); frees team name under filtered `UX_Teams_AdminId_Name`; owning Admin still sees active `Standard` users; soft-deleted team does NOT block Admin deactivation; evicts live SignalR connections including `SuperAdmin`.
  - Team Trash & Restore: `403` non-SuperAdmin, `404` missing/active, `?adminId=` filtering, `TaskCount` includes active `Done` + trashed; in-place restore (`409` name collision, `400` different `targetAdminId` when owner active); inactive-owner restore (`409` without `targetAdminId`, `422` invalid target, `409` name collision under target, happy path moves team + all tasks, clears non-`Done` assignees including trashed tasks, preserves `Done` history, re-subscribes target Admin + SuperAdmin SignalR connections).
  - Update `SchemaAndFilterTests.cs`: expect **11 FKs (10 `NO_ACTION`, 1 `CASCADE`)** after adding `Team.DeletedById`, assert `has_filter = 1` on `UX_Teams_AdminId_Name`, and cover `Team.SoftDeleteFilter` in `NamedQueryFilters_IsolateAdminSilosUnauthenticatedAndSoftDelete`.
- **Frontend (`src/TMS.Web/src/__tests__/`):**
  - New `features/teams/ReassignUserModal.test.tsx`.
  - Updates to `features/teams/TeamManagementPage.test.tsx` (SuperAdmin vs Admin visibility for `Reassign` and `Delete` team, disabled state on `memberCount > 0`, inline `409` error in `ConfirmDialog`).
  - Updates to `features/tasks/TrashPage.test.tsx` (SuperAdmin `Tasks`/`Teams` tabs, visible `Teams` tab even when `teams.length === 0`, `Inactive!` badge, 1-click restore vs `RestoreTeamModal`, `409` error alert, Admin sees no `Teams` tab).

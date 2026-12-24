# governance Specification (Phase 7 Delta)

## ADDED Requirements

### Requirement: Reassign Standard User Across Admin Scopes
The system SHALL expose `POST /api/super-admin/users/{userId}/reassign` (`SuperAdminOnly`).
- It SHALL return `400` for missing/empty `targetAdminId` or same Admin, `404` for missing or non-`Standard` users, `409` for inactive users, and `422` for missing/inactive/non-`Admin` targets.
- In a single `READ COMMITTED` transaction locking `Users` (`UPDLOCK, HOLDLOCK`, sorted by ID) -> `TeamMemberships` -> `Tasks`, it SHALL delete all `TeamMemberships`, unassign open non-deleted tasks (`AssigneeId == userId && AdminId == oldAdminId && Status != Done && DeletedAt == null`), preserve `Done` history and trashed tasks, update `AdminId`, rotate `SecurityStamp`, and keep `IsActive = true`.
- Post-commit, it SHALL evict `IMemoryCache`, abort user SignalR connections, and broadcast `TaskUpdated` for tasks matched by the re-applied `ExecuteUpdateAsync` predicates and `UpdatedAt == now` re-read, under `teamLock` after verifying `t.AdminId == oldAdminId` (keeping `SoftDeleteFilter` active).

### Requirement: Soft-Delete Empty Active Teams
The `Teams` table SHALL have `DeletedAt`, `DeletedById` (FK `Users.Id`, Restrict), a `"SoftDelete"` Named Query Filter (`DeletedAt == null`), and a filtered unique index `UX_Teams_AdminId_Name` (`WHERE [DeletedAt] IS NULL`).
- `DELETE /api/teams/{teamId}` (`SuperAdminOnly`) SHALL return `404` if missing or already deleted, and `409` if `TeamMemberships` count > 0 or any active open (`Status != Done`, `DeletedAt == null`) task exists.
- Soft-deleted teams SHALL be excluded from `GET /api/teams`, `teamCount`, Admin deactivation blocking, task/member endpoints (`404`), and `GET /api/teams/{teamId}/tasks/trash` (`404`). Owning Admins SHALL continue seeing their active `Standard` users via `GET /api/users`.
- Post-commit under `teamLock`, all tracked SignalR connections (including `SuperAdmin`) SHALL be removed from `team-{teamId}` (aborting on failure), and `TaskHub.OnConnectedAsync` SHALL verify authorization under `teamLock` for all roles including `SuperAdmin`.

### Requirement: Team Trash and Restore
- `GET /api/teams/trash` (`SuperAdminOnly`, optional `?adminId=`) SHALL use `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` and return `DeletedTeamDto[]` (including `AdminIsActive` and total `TaskCount`) ordered by `DeletedAt` descending.
- `POST /api/teams/{teamId}/restore` (`SuperAdminOnly`, optional `TargetAdminId`) SHALL lock the team row (ignoring only `SoftDeleteFilter`) and lock `ownerAdmin` (`UPDLOCK, HOLDLOCK`) in deterministic ID order with any `targetAdminId`.
- When `ownerAdmin` is active, it SHALL restore in place (`400` if a different `TargetAdminId` is supplied; `409` on active name collision).
- When `ownerAdmin` is inactive, it SHALL require a valid active `TargetAdminId` (`409` if omitted or name collision; `422` if invalid/inactive/non-`Admin`), atomically update `Teams.AdminId` and all `Tasks.AdminId` (active + soft-deleted) with `UpdatedAt = now`, clear `AssigneeId` on all non-`Done` tasks (active + soft-deleted) with `UpdatedAt = now`, preserve `Done` history, and clear `DeletedAt`/`DeletedById`.
- Post-commit under `teamLock`, it SHALL re-verify ownership with `SoftDeleteFilter` active and add target Admin + `SuperAdmin` live SignalR connections to `team-{teamId}`.

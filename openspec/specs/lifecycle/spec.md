# lifecycle Specification

## Purpose

Defines Phase 5 and Phase 6 lifecycle and hardening behavior for TMS: soft-deleting tasks with `Done` protection, Admin-isolated task trash and restore, safe user and Admin deactivation, covering index query plans, and RFC 9457 `ProblemDetails` error handling.

## Requirements

### Requirement: Soft Delete with Done Protection
`DELETE /api/teams/{teamId}/tasks/{taskId}` SHALL require `TeamLeadOrHigher`, reject `Done` tasks with `409 Conflict`, set `DeletedAt` and `DeletedById`, return `204 No Content`, and broadcast `TaskDeleted({ taskId, teamId })` to `team-{teamId}`.

#### Scenario: Soft-deleting a non-Done task succeeds
- **WHEN** a `TeamLeadOrHigher` calls `DELETE /api/teams/{teamId}/tasks/{taskId}` for an active non-`Done` task
- **THEN** the API sets `DeletedAt` and `DeletedById`, returns `204 No Content`, and broadcasts `TaskDeleted({ taskId, teamId })` to `team-{teamId}`

#### Scenario: Deleting a Done task is rejected
- **WHEN** a caller calls `DELETE /api/teams/{teamId}/tasks/{taskId}` for a `Done` task
- **THEN** the API returns `409 Conflict`

### Requirement: Admin-Isolated Trash & Restore
`GET /api/teams/{teamId}/tasks/trash` and `POST /api/teams/{teamId}/tasks/{taskId}/restore` SHALL require `AdminOrSuperAdmin`, use `.IgnoreQueryFilters(["SoftDelete"])` (keeping `"Admin"` active), return `404` for cross-silo resources, auto-clear invalid `AssigneeId` on restore, and broadcast `TaskCreated(TaskDto)`.

#### Scenario: Cross-silo trash and restore return 404
- **WHEN** an `Admin` calls `GET /api/teams/{teamId}/tasks/trash` or `POST /api/teams/{teamId}/tasks/{taskId}/restore` for another Admin's team or task
- **THEN** the API returns `404 Not Found`

#### Scenario: Restoring a task clears invalid assignee and broadcasts TaskCreated
- **WHEN** an `AdminOrSuperAdmin` restores a soft-deleted task whose previous assignee is no longer eligible
- **THEN** the API clears `AssigneeId`, restores the task, and broadcasts `TaskCreated(TaskDto)`

### Requirement: Safe User & Admin Deactivation
- `PATCH /api/users/{userId}/deactivate` (`AdminOrSuperAdmin`) SHALL be idempotent (`204`), reject self-deactivation (`400`), reject single `SuperAdmin` (`409`), return `404` cross-silo or for `Admin` callers targeting an `Admin`, unassign open non-deleted tasks (preserving `Done` history), delete all `TeamMemberships`, set `IsActive = false`, rotate `SecurityStamp`, evict cache, abort SignalR connections, and broadcast `TaskUpdated`.
- `PATCH /api/super-admin/admins/{adminId}/deactivate` (`SuperAdminOnly`) SHALL be idempotent (`204`), reject self (`400`), reject single `SuperAdmin` (`409`), reject Admins owning any teams or active Standard users (`409`), set `IsActive = false`, rotate `SecurityStamp`, evict cache, and abort SignalR connections.

#### Scenario: Deactivating a Standard user cleans up access and open tasks
- **WHEN** an `AdminOrSuperAdmin` calls `PATCH /api/users/{userId}/deactivate` for an active `Standard` user
- **THEN** the API unassigns open non-deleted tasks (preserving `Done` history), deletes all `TeamMemberships`, sets `IsActive = false`, rotates `SecurityStamp`, evicts cache, aborts SignalR connections, broadcasts `TaskUpdated`, and returns `204 No Content`

#### Scenario: Deactivating an Admin with dependencies is blocked
- **WHEN** a `SuperAdmin` calls `PATCH /api/super-admin/admins/{adminId}/deactivate` for an `Admin` who still owns teams or active `Standard` users
- **THEN** the API returns `409 Conflict`

### Requirement: Phase 6 Query Plan & ProblemDetails Hardening
- Active team task list query SHALL use covering index `IX_Tasks_Team_Status_DueDate` (`WHERE [DeletedAt] IS NULL`) without key lookups.
- Representative `400`, `401`, `403`, `404`, `409`, and `422` responses SHALL return RFC 9457 `application/problem+json` without leaking `passwordHash`, `securityStamp`, or cross-Admin IDs.

#### Scenario: Error responses conform to RFC 9457 without leaking secrets
- **WHEN** the API returns representative `400`, `401`, `403`, `404`, `409`, or `422` responses
- **THEN** the response uses `application/problem+json` and omits `passwordHash`, `securityStamp`, and cross-Admin IDs

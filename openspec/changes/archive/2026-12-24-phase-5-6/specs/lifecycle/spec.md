# Lifecycle & Hardening Spec

## ADDED Requirements

### Requirement: Soft Delete with Done Protection
`DELETE /api/teams/{teamId}/tasks/{taskId}` SHALL require `TeamLeadOrHigher`, reject `Done` tasks with `409 Conflict`, set `DeletedAt` and `DeletedById`, return `204 No Content`, and broadcast `TaskDeleted({ taskId, teamId })` to `team-{teamId}`.

### Requirement: Admin-Isolated Trash & Restore
`GET /api/teams/{teamId}/tasks/trash` and `POST /api/teams/{teamId}/tasks/{taskId}/restore` SHALL require `AdminOrSuperAdmin`, use `.IgnoreQueryFilters(["SoftDelete"])` (keeping `"Admin"` active), return `404` for cross-silo resources, auto-clear invalid `AssigneeId` on restore, and broadcast `TaskCreated(TaskDto)`.

### Requirement: Safe User & Admin Deactivation
- `PATCH /api/users/{userId}/deactivate` (`AdminOrSuperAdmin`) SHALL be idempotent (`204`), reject self-deactivation (`400`), reject single `SuperAdmin` (`409`), return `404` cross-silo or for `Admin` callers targeting an `Admin`, unassign open non-deleted tasks (preserving `Done` history), delete all `TeamMemberships`, set `IsActive = false`, rotate `SecurityStamp`, evict cache, abort SignalR connections, and broadcast `TaskUpdated`.
- `PATCH /api/super-admin/admins/{adminId}/deactivate` (`SuperAdminOnly`) SHALL be idempotent (`204`), reject self (`400`), reject single `SuperAdmin` (`409`), reject Admins owning any teams or active Standard users (`409`), set `IsActive = false`, rotate `SecurityStamp`, evict cache, and abort SignalR connections.

### Requirement: Phase 6 Query Plan & ProblemDetails Hardening
- Active team task list query SHALL use covering index `IX_Tasks_Team_Status_DueDate` (`WHERE [DeletedAt] IS NULL`) without key lookups.
- Representative `400`, `401`, `403`, `404`, `409`, and `422` responses SHALL return RFC 9457 `application/problem+json` without leaking `passwordHash`, `securityStamp`, or cross-Admin IDs.

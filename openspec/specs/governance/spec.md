# governance Specification

## Purpose

Defines Phase 2 governance for TMS: strict Admin isolation, authorization policies, database conflict and deadlock mapping, Admin account management, atomic orphaned team reassignment, Standard user management with manual password reset, team creation and roster operations, and role-based UI routing using shared reusable components.

## Requirements

### Requirement: Authorization Policies & Strict Admin Isolation
`Program.cs` SHALL register `SuperAdminOnly` (`SuperAdmin`) and `AdminOrSuperAdmin` (`Admin`, `SuperAdmin`).
- On tables without EF Core Named Query Filters (`Users`, `TeamMemberships`), handlers SHALL scope explicitly by `AdminId` / `Role`.
- Handlers SHALL return `404 application/problem+json` (never `403` or `422`) when an `Admin` references a resource or user outside the calling Admin's `Standard`-user scope.
- `JsonStringEnumConverter(null, allowIntegerValues: false)` SHALL reject integer enum values (`400`), and request DTO value types (`Guid? TargetAdminId`, `TeamRole? Role`) SHALL be nullable with `[Required]` so `{}` returns `400`.

#### Scenario: Cross-Admin resource returns 404
- **WHEN** Admin A calls `GET /api/teams/{teamId}/members`, `PUT/DELETE /api/teams/{teamId}/members/{userId}`, or `POST /api/users/{userId}/reset-password` for Admin B's team/user, or probes an `Admin`/`SuperAdmin` UUID
- **THEN** the API returns `404 application/problem+json`

#### Scenario: Standard user blocked from governance endpoints
- **WHEN** a `Standard` user calls `SuperAdminOnly` or `AdminOrSuperAdmin` endpoints
- **THEN** the API returns `403 application/problem+json`

#### Scenario: Numeric enum or missing required value-type payload returns 400
- **WHEN** a caller sends `{ "role": 1 }`, `{ "role": "1" }`, or `{}` to `PUT /api/teams/{teamId}/members/{userId}`, or `{}` to `POST /api/super-admin/teams/{teamId}/reassign`
- **THEN** the API returns `400 application/problem+json`

### Requirement: Database Conflict & Deadlock Error Mapping
`GlobalExceptionHandler` SHALL start walking the exception chain at the root `Exception` (not only `InnerException`) so direct `SqlException` thrown by `ExecuteUpdateAsync`/`ExecuteDeleteAsync` is mapped alongside `DbUpdateException`.
- SQL errors `2601`/`2627` SHALL map to `409 application/problem+json` (`"Duplicate record conflict."`).
- SQL error `1205` (deadlock) SHALL map to `409 application/problem+json` (`"Concurrent modification conflict. Please retry."`).

#### Scenario: Direct SqlException or deadlock maps to 409
- **WHEN** `GlobalExceptionHandler` handles a direct `SqlException` with error `2601`, `2627`, or `1205`
- **THEN** it returns `409 application/problem+json`

### Requirement: Admin Management & Atomic Orphaned Team Reassignment
- `GET /api/super-admin/admins`: returns active and inactive Admins ordered by `Email` with `id`, `email`, `isActive`, `teamCount`, `activeUserCount`, and `createdAt`.
- `POST /api/super-admin/admins`: validates `PasswordRules.IsValid` (`400`), normalizes email, rejects duplicate email (`409`), creates `Admin` (`Id = Guid.CreateVersion7()`, `AdminId = null`, `MustChangePassword = true`, `SecurityStamp = Guid.NewGuid()`), returns `201 AdminDto`.
- `POST /api/super-admin/teams/{teamId}/reassign`: validates `TargetAdminId` (`400` if omitted/`Guid.Empty`). Inside a `READ COMMITTED` transaction locking `Teams -> TeamMemberships -> Tasks` (`.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")`):
  1. Missing team → `404` (`"Team not found."`).
  2. `targetAdminId == team.AdminId` → `400` (`"Team already belongs to this Admin."`).
  3. Missing, inactive, or non-`Admin` target → `422` (`"Target Admin must be an active Admin account."`).
  4. Duplicate team name under `targetAdminId` → `409` (`"Target Admin already has a team with this name."`).
  5. Conditionally update `Teams.AdminId = targetAdminId` (`Team` has no `UpdatedAt` column; `!= 1` → `409`).
  6. Delete all `TeamMemberships` for `{teamId}`.
  7. Update `Tasks.AdminId = targetAdminId` on active and soft-deleted tasks (`.IgnoreQueryFilters(["SoftDelete"])`) and clear `AssigneeId = null` on active and soft-deleted open (`Status != Done`) tasks while preserving `Done` history.
  8. Return `200 { teamId, newAdminId, tasksReassigned }` counting all moved tasks.

#### Scenario: Orphaned team reassignment transfers scope cleanly
- **WHEN** Super Admin reassigns Team Alpha (with active + soft-deleted open and `Done` tasks and memberships) from Admin A to Admin B
- **THEN** the API returns `200` with total moved task count, Admin A sees `404` on Team Alpha, all old `TeamMemberships` are deleted, all open task assignees are `null`, and `Done` task history is preserved

#### Scenario: Reassign to same Admin is blocked
- **WHEN** Super Admin calls `POST /api/super-admin/teams/{teamId}/reassign` with `targetAdminId == team.AdminId`
- **THEN** the API returns `400 application/problem+json` without modifying memberships or tasks

#### Scenario: Create Admin validates password and uniqueness
- **WHEN** Super Admin sends a weak password or duplicate email to `POST /api/super-admin/admins`
- **THEN** the API returns `400` (weak password) or `409` (duplicate email)

### Requirement: User Management & Manual Password Reset
- `GET /api/users?adminId={guid?}`: returns active and inactive `Standard` users ordered by `Email` (`Admin` ignores `?adminId=`; unknown `?adminId=` returns `200 []`).
- `POST /api/users`: validates `PasswordRules.IsValid` (`400`); `Admin` auto-stamps own `AdminId`; `SuperAdmin` requires an `adminId` belonging to an active `Admin` (`400` if omitted, `422` if missing, inactive, or non-`Admin`); rejects duplicate email (`409`); returns `201 ManagedUserDto` (`MustChangePassword = true`, `Role = Standard`, `isTeamLead = false`).
- `POST /api/users/{userId}/reset-password`:
  - `Admin`: resets own `Standard` users (including `TeamLead` and `Member`); returns `404` for cross-Admin users, `Admin`, or `SuperAdmin` (precedes self-check).
  - `SuperAdmin`: resets `Admin` or `Standard`; returns `400` on self and `403` on another `SuperAdmin`.
  - Inactive target → `422` (`"Cannot reset password for an inactive user."`).
  - Validates `PasswordRules.IsValid` (`400`).
  - Inside a transaction (lock order `PasswordResetOtps -> Users`): invalidates active `PasswordResetOtps`, updates `PasswordHash`, sets `MustChangePassword = true`, rotates `SecurityStamp` (explicit `AdminId.HasValue` vs `== null` check; `!= 1` → `409`), commits, then calls `SecurityStampValidator.Evict` **after commit**. Returns `204 No Content`.

#### Scenario: Admin resets Team Lead password and old cookie fails
- **WHEN** Admin A resets a Team Lead's password in Admin A's scope
- **THEN** the API returns `204 No Content`, subsequent requests with the old cookie return `401`, and the user must change password on next login

#### Scenario: Super Admin reset boundaries enforced
- **WHEN** Super Admin targets self, another Super Admin, or an inactive user on `POST /api/users/{userId}/reset-password`
- **THEN** the API returns `400` (self), `403` (other Super Admin), or `422` (inactive)

#### Scenario: Inactive users remain visible
- **WHEN** Admin or Super Admin calls `GET /api/users` or `GET /api/super-admin/admins` while inactive accounts exist
- **THEN** inactive accounts are returned with `isActive: false`

#### Scenario: Create user enforces Admin scoping and rules
- **WHEN** Super Admin omits `adminId` or passes a missing/inactive/non-`Admin` `adminId` on `POST /api/users`
- **THEN** the API returns `400` (omitted) or `422` (missing, inactive, or non-`Admin`)

### Requirement: Team Creation, Roster Endpoint & Safe Member Removal
- `GET /api/teams?adminId={guid?}`: returns lightweight `TeamDto` items ordered by `Name`, then `Id` (`SuperAdmin` all + optional `?adminId=`, unknown `?adminId=` → `200 []`; `Admin` own; `Standard` joined only).
- `POST /api/teams`: trims `name` (whitespace-only → `400`, `MaxLength(100)`); `Admin` auto-stamps own `AdminId`; `SuperAdmin` requires an `adminId` belonging to an active `Admin` (`400` omitted, `422` missing, inactive, or non-`Admin`); duplicate name under same `Admin` → `409`; returns `201 TeamDto`.
- `GET /api/teams/{teamId}/members` (`AdminOrSuperAdmin`): single `.AsNoTracking()` projection query ordered by `TeamLead` first, then `Email`; returns `404` for missing/cross-Admin team, `403` for `Standard`.
- `PUT /api/teams/{teamId}/members/{userId}` (`AdminOrSuperAdmin`): validates `Role.HasValue && Enum.IsDefined` (`400`); locks `Teams` first (`.AsNoTracking()` `WITH (UPDLOCK, HOLDLOCK)`); `Admin` gets `404` on missing/cross-Admin team or any non-`Standard` / cross-Admin user; `SuperAdmin` gets `404` on cross-Admin `Standard` user and `422` on non-`Standard` user; inactive user → `422`; uses tracked entity `Add`/update + `SaveChangesAsync()` (preserving `JoinedAt`); catches `DbUpdateException` unique violations returning `"Team already has a Team Lead. Demote the current Lead first."` (`UX_TeamMemberships_OneLeadPerTeam`), `"User is already a member of this team."` (`PK_TeamMemberships`), or `"Concurrent modification conflict. Please retry."` (fallback); returns `200 TeamMemberDto`.
- `DELETE /api/teams/{teamId}/members/{userId}` (`AdminOrSuperAdmin`): locks `Teams` first (`.AsNoTracking()` `WITH (UPDLOCK, HOLDLOCK)`), `404` for missing/cross-Admin team or non-member; deletes `TeamMembership` and clears `AssigneeId = null` on active open (`Status != Done`, `DeletedAt == null`) tasks in that team (preserving `Done` history); returns `204`.

#### Scenario: Second Team Lead is blocked with 409
- **WHEN** Admin assigns a second `TeamLead` to a team that already has one (sequentially or concurrently)
- **THEN** the API returns `409` with `"Team already has a Team Lead. Demote the current Lead first."`

#### Scenario: Super Admin adding non-Standard user returns 422 while Admin gets 404
- **WHEN** a caller calls `PUT /api/teams/{teamId}/members/{adminOrSuperAdminId}`
- **THEN** `Admin` receives `404` and `SuperAdmin` receives `422`

#### Scenario: Removing member unassigns active open tasks only
- **WHEN** Admin removes a member assigned to one `ToDo` task and one `Done` task in Team Alpha
- **THEN** the API returns `204`, the membership is deleted, the `ToDo` task becomes unassigned, and the `Done` task keeps its assignee

#### Scenario: Team roster orders Team Lead first then email
- **WHEN** Admin calls `GET /api/teams/{teamId}/members` on a team with multiple members and one Team Lead
- **THEN** the response places the `TeamLead` first followed by remaining members sorted alphabetically by `email`

### Requirement: Role-Based UI Routing & Shared Reusable Components
The SPA SHALL route `/super-admin`, `/admin`, `/teams` (shared by `Admin` and `SuperAdmin`; `SuperAdmin` filter defaults to All Admins), `/team-lead`, and `/member` through one shared `DashboardLayout` and reusable feature components:
- `DashboardLayout`: shared by all 5 authenticated routes.
- `TeamManagementPage`: shared by `/admin` and `/teams`.
- `StandardWorkspace` (`src/TMS.Web/src/features/teams/StandardWorkspace.tsx`): shared by `/team-lead` and `/member`, displaying joined teams from `GET /api/teams` and Phase 3 placeholder note.
- `ResetPasswordModal`, `TempPasswordField`, `CredentialsCard`: shared by `AdminManagementPage` and `TeamManagementPage`.
- Temp password modals SHALL provide manual input, a CSPRNG `"Generate"` button (`generatePassword.ts`, 16 alphanumeric ASCII chars), and a one-time copyable `CredentialsCard` stored in React state only (cleared on modal close).

#### Scenario: Each role lands on its designated route using shared components
- **WHEN** `SuperAdmin`, `Admin`, `TeamLead`, or `Member` logs in
- **THEN** the SPA redirects to `safeDefaultRoute(user)`, redirects cross-role URL visits to `safeDefaultRoute(user)`, and renders the shared components for that route

#### Scenario: Standard workspace displays joined teams
- **WHEN** a `Member` or `TeamLead` lands on `/member` or `/team-lead`
- **THEN** `StandardWorkspace` displays their joined teams from `GET /api/teams` (or an empty state if none)

#### Scenario: Credentials card clears on modal close
- **WHEN** an Admin or Super Admin creates a user/admin or resets a password (`204`)
- **THEN** `CredentialsCard` displays the temporary password until the modal closes, after which React state clears it

### Requirement: Reactivate deactivated user or Admin
The system SHALL expose `PATCH /api/users/{userId:guid}/reactivate` under `Policies.AdminOrSuperAdmin` accepting an optional JSON body `{ "targetAdminId": "<guid> | null" }`.

#### Scenario: Admin reactivates own-silo inactive Standard user
- **WHEN** an active `Admin` calls `PATCH /api/users/{userId}/reactivate` with no body, `{}`, `{ "targetAdminId": null }`, or `{ "targetAdminId": "00000000-0000-0000-0000-000000000000" }` for an inactive `Standard` user in their own scope
- **THEN** the API returns `204 No Content`, sets `IsActive = true`, rotates `SecurityStamp`, evicts `IMemoryCache`, preserves `PasswordHash` and `MustChangePassword`, keeps `TeamMemberships` empty, and allows the user to sign in again with their previous password

#### Scenario: Admin cross-silo or non-Standard reactivation is hidden
- **WHEN** an `Admin` calls `PATCH /api/users/{userId}/reactivate` targeting a `Standard` user from another `Admin` silo, an `Admin`, the `SuperAdmin`, or themselves
- **THEN** the API returns `404 Not Found` (checked before any `409` conflict guard, including concurrent `AdminId` change and `SuperAdmin` target checks)

#### Scenario: Missing user or malformed GUID
- **WHEN** a caller calls `PATCH /api/users/{userId}/reactivate` with a non-existent GUID or malformed non-GUID route parameter
- **THEN** the API returns `404 Not Found`

#### Scenario: Standard user missing owning Admin
- **WHEN** a `SuperAdmin` calls `PATCH /api/users/{userId}/reactivate` for a `Standard` user whose `AdminId` is `null`
- **THEN** the API returns `409 Conflict`

#### Scenario: SuperAdmin reactivates inactive Admin
- **WHEN** a `SuperAdmin` calls `PATCH /api/users/{userId}/reactivate` with no non-empty `targetAdminId` for an inactive `Admin`
- **THEN** the API returns `204 No Content`, sets `IsActive = true`, rotates `SecurityStamp`, and evicts `IMemoryCache`
- **AND** supplying a non-empty `targetAdminId` for an `Admin` returns `400 Bad Request`

#### Scenario: SuperAdmin reactivates Standard user whose owning Admin is inactive
- **WHEN** a `SuperAdmin` calls `PATCH /api/users/{userId}/reactivate` for an inactive `Standard` user whose owning `Admin` is inactive
- **THEN** omitting `targetAdminId` (or passing `null`/`Guid.Empty`) returns `409 Conflict`
- **AND** passing a missing, inactive, or non-`Admin` `targetAdminId` returns `422 Unprocessable Entity`
- **AND** passing an active `Admin` `targetAdminId` atomically updates `user.AdminId`, sets `IsActive = true`, rotates `SecurityStamp`, evicts `IMemoryCache`, updates computed `ActiveUserCount` on the target `Admin`, and returns `204 No Content`

#### Scenario: Active owning Admin accepts same targetAdminId and rejects reassignment
- **WHEN** a caller supplies a `targetAdminId` equal to the user's active owning `Admin`
- **THEN** the API reactivates in place and returns `204 No Content`
- **AND** supplying a different `targetAdminId` returns `400 Bad Request`

#### Scenario: Idempotency and active user guard
- **WHEN** the target user is already active and no conflicting non-empty `targetAdminId` is supplied
- **THEN** the API evicts `IMemoryCache` for `userId` and returns `204 No Content`
- **AND** supplying a different `targetAdminId` for an active `Standard` user (or any non-empty `targetAdminId` for an active `Admin`) returns `400 Bad Request`

#### Scenario: SuperAdmin target rejected
- **WHEN** a `SuperAdmin` calls `PATCH /api/users/{userId}/reactivate` targeting the `SuperAdmin` account
- **THEN** the API returns `409 Conflict`

#### Scenario: Standard user caller rejected
- **WHEN** a `TeamLead` or `Member` calls `PATCH /api/users/{userId}/reactivate`
- **THEN** the API returns `403 Forbidden`

#### Scenario: Unauthenticated caller or missing AdminId claim rejected
- **WHEN** an unauthenticated caller or a non-`SuperAdmin` missing the `AdminId` claim calls `PATCH /api/users/{userId}/reactivate`
- **THEN** the API returns `401 Unauthorized`

#### Scenario: Concurrent AdminId change and deadlock-free locking
- **WHEN** two concurrent `PATCH /api/users/{userId}/reactivate` calls lock overlapping `{ userId, userHint.AdminId, requestedTargetAdminId }` rows
- **THEN** all distinct non-null IDs are locked in global ascending .NET `Guid` order (`UPDLOCK, HOLDLOCK`)
- **AND** if `user.AdminId != userHint.AdminId` after locking (and caller passed the cross-silo `404` check), the API returns `409 Conflict`
- **AND** concurrent cross-targeting calls complete with `204` or `409` with zero SQL Server `1205` deadlocks or `500` responses

### Requirement: Expose owning Admin active status on `ManagedUserDto`
The system SHALL include `AdminIsActive` (`bool`) on `ManagedUserDto`, populated from `u.Admin!.IsActive` in `GetUsersHandler.cs` (which filters to `SystemRole.Standard && AdminId != null`) and `targetAdmin.IsActive` in `CreateUserHandler.cs`.

#### Scenario: Owning Admin active state returned on GET and POST
- **WHEN** `GET /api/users` returns a `Standard` user under an inactive `Admin`
- **THEN** `adminIsActive` is `false`
- **WHEN** `POST /api/users` creates a `Standard` user under an active `Admin`
- **THEN** `adminIsActive` is `true`

### Requirement: Email uniqueness preserved
Creating a new `Standard` user or `Admin` with the same email as an existing deactivated account SHALL continue to return `409 Conflict`.

#### Scenario: Duplicate create with deactivated email fails
- **WHEN** a caller calls `POST /api/users` or `POST /api/super-admin/admins` with an email belonging to an inactive account
- **THEN** the API returns `409 Conflict`

### Requirement: Frontend reactivation UX and cache consistency
The frontend SHALL expose reactivation via `UsersDirectoryPanel.tsx`, `TeamManagementPage.tsx`, `ReactivateUserModal.tsx`, and `AdminManagementPage.tsx`, reusing `ConfirmDialog` (`confirmVariant="primary"`) and `useReactivateUser`.

#### Scenario: Users directory and TeamManagementPage reactivation states
- **WHEN** a `Standard` user is inactive and `user.adminIsActive` is `true`
- **THEN** `UsersDirectoryPanel` replaces `Deactivate` with `Reactivate`, and clicking it opens `ConfirmDialog` (`confirmVariant="primary"`) in `TeamManagementPage`
- **WHEN** a `Standard` user is inactive and `user.adminIsActive` is `false`
- **THEN** `SuperAdmin` (`canReactivateOrphan = true`) opens `ReactivateUserModal` to select an active target `Admin`
- **AND** an `Admin` (`canReactivateOrphan = false`) sees `Reactivate` disabled with native `title="Owner Admin is inactive"`

#### Scenario: AdminManagementPage reactivation flow
- **WHEN** an `Admin` row is inactive on `AdminManagementPage`
- **THEN** `Deactivate` is replaced with `Reactivate`, opening `ConfirmDialog` (`confirmVariant="primary"`) calling `useReactivateUser` (`PATCH /api/users/{userId}/reactivate`) and surfacing errors inline

#### Scenario: Cache invalidation on reactivate and deactivate
- **WHEN** `useReactivateUser` completes with success or `400`/`404`/`409`/`422`
- **THEN** it invalidates both `["users"]` and `ADMINS_QUERY_KEY`
- **WHEN** `useDeactivateAdmin` completes with success or `404`/`409`
- **THEN** it invalidates both `["users"]` and `ADMINS_QUERY_KEY`

### Requirement: Reassign Standard User Across Admin Scopes
The system SHALL expose `POST /api/super-admin/users/{userId}/reassign` (`SuperAdminOnly`).
- It SHALL return `400` for missing/empty `targetAdminId` or same Admin, `404` for missing or non-`Standard` users, `409` for inactive users, and `422` for missing/inactive/non-`Admin` targets.
- In a single `READ COMMITTED` transaction locking `Users` (`UPDLOCK, HOLDLOCK`, sorted by ID) -> `TeamMemberships` -> `Tasks`, it SHALL delete all `TeamMemberships`, unassign open non-deleted tasks (`AssigneeId == userId && AdminId == oldAdminId && Status != Done && DeletedAt == null`), preserve `Done` history and trashed tasks, update `AdminId`, rotate `SecurityStamp`, and keep `IsActive = true`.
- Post-commit, it SHALL evict `IMemoryCache`, abort user SignalR connections, and broadcast `TaskUpdated` for tasks matched by the re-applied `ExecuteUpdateAsync` predicates and `UpdatedAt == now` re-read, under `teamLock` after verifying `t.AdminId == oldAdminId` (keeping `SoftDeleteFilter` active).

#### Scenario: SuperAdmin reassigns an active Standard user to another active Admin
- **WHEN** `SuperAdmin` calls `POST /api/super-admin/users/{userId}/reassign` with a valid active `targetAdminId` different from the user's current `AdminId`
- **THEN** memberships are deleted, open non-deleted tasks are unassigned (`Done` and trashed preserved), `AdminId` updates, `SecurityStamp` rotates, cache is evicted, SignalR connections are aborted, and `TaskUpdated` is broadcast

#### Scenario: Invalid user reassignment requests are rejected
- **WHEN** `targetAdminId` is missing/empty/same (`400`), user is missing or non-`Standard` (`404`), user is inactive (`409`), or target is missing/inactive/non-`Admin` (`422`)
- **THEN** the API returns the matching `application/problem+json` status code

### Requirement: Soft-Delete Empty Active Teams
The `Teams` table SHALL have `DeletedAt`, `DeletedById` (FK `Users.Id`, Restrict), a `"SoftDelete"` Named Query Filter (`DeletedAt == null`), and a filtered unique index `UX_Teams_AdminId_Name` (`WHERE [DeletedAt] IS NULL`).
- `DELETE /api/teams/{teamId}` (`SuperAdminOnly`) SHALL return `404` if missing or already deleted, and `409` if `TeamMemberships` count > 0 or any active open (`Status != Done`, `DeletedAt == null`) task exists.
- Soft-deleted teams SHALL be excluded from `GET /api/teams`, `teamCount`, Admin deactivation blocking, task/member endpoints (`404`), and `GET /api/teams/{teamId}/tasks/trash` (`404`). Owning Admins SHALL continue seeing their active `Standard` users via `GET /api/users`.
- Post-commit under `teamLock`, all tracked SignalR connections (including `SuperAdmin`) SHALL be removed from `team-{teamId}` (aborting on failure), and `TaskHub.OnConnectedAsync` SHALL verify authorization under `teamLock` for all roles including `SuperAdmin`.

#### Scenario: Deleting an empty team without active open tasks succeeds
- **WHEN** `SuperAdmin` calls `DELETE /api/teams/{teamId}` on an active team with zero memberships and zero active open tasks
- **THEN** the team is soft-deleted, excluded from normal queries and `teamCount`, and all tracked SignalR connections are removed from `team-{teamId}`

#### Scenario: Deleting a team with members or open tasks returns 409
- **WHEN** `SuperAdmin` calls `DELETE /api/teams/{teamId}` on a team with `TeamMemberships` or any active open task
- **THEN** the API returns `409 Conflict`

### Requirement: Team Trash and Restore
- `GET /api/teams/trash` (`SuperAdminOnly`, optional `?adminId=`) SHALL use `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` and return `DeletedTeamDto[]` (including `AdminIsActive` and total `TaskCount`) ordered by `DeletedAt` descending.
- `POST /api/teams/{teamId}/restore` (`SuperAdminOnly`, optional `TargetAdminId`) SHALL lock the team row (ignoring only `SoftDeleteFilter`) and lock `ownerAdmin` (`UPDLOCK, HOLDLOCK`) in deterministic ID order with any `targetAdminId`.
- When `ownerAdmin` is active, it SHALL restore in place (`400` if a different `TargetAdminId` is supplied; `409` on active name collision).
- When `ownerAdmin` is inactive, it SHALL require a valid active `TargetAdminId` (`409` if omitted or name collision; `422` if invalid/inactive/non-`Admin`), atomically update `Teams.AdminId` and all `Tasks.AdminId` (active + soft-deleted) with `UpdatedAt = now`, clear `AssigneeId` on all non-`Done` tasks (active + soft-deleted) with `UpdatedAt = now`, preserve `Done` history, and clear `DeletedAt`/`DeletedById`.
- Post-commit under `teamLock`, it SHALL re-verify ownership with `SoftDeleteFilter` active and add target Admin + `SuperAdmin` live SignalR connections to `team-{teamId}`.

#### Scenario: SuperAdmin restores a soft-deleted team under an active owner
- **WHEN** `SuperAdmin` calls `POST /api/teams/{teamId}/restore` with no conflicting `TargetAdminId` and the owning `Admin` is active
- **THEN** the team is restored in place (clearing `DeletedAt`/`DeletedById`) and live SignalR connections for the owner `Admin` and `SuperAdmin` are added to `team-{teamId}`

#### Scenario: SuperAdmin restores an orphaned team to an active target Admin
- **WHEN** `SuperAdmin` calls `POST /api/teams/{teamId}/restore` for a team whose owning `Admin` is inactive with a valid active `TargetAdminId`
- **THEN** `Teams.AdminId` and all `Tasks.AdminId` move atomically, non-`Done` task assignees are cleared, `Done` history is preserved, and `DeletedAt`/`DeletedById` are cleared

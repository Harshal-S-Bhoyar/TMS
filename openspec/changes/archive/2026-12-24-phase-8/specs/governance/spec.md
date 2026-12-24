# Governance Delta Spec — Phase 8: User & Admin Reactivation

## ADDED Requirements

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

# TMS Phase 8 Design Spec — User & Admin Reactivation

## 1. Grounding & Terminology

- Follows canonical glossary in `project_context.md`: **Super Admin**, **Admin**, **Standard** user, **Team**, **Team Lead**, **Member**, **Task**.
- Role model: TMS has **no** separate `Member` vs `TeamLead` `SystemRole` — both are `SystemRole.Standard`. Deactivation deletes `TeamMemberships` (including any `TeamLead` slot) and unassigns open non-deleted tasks. Reactivation brings the account back active and unassigned.
- Zero database migrations, zero new NuGet or npm packages, and no email index changes.
- **Explicit non-goals:** No duplicate `/api/super-admin/admins/{userId}/reactivate` endpoint, no restoring deleted `TeamMemberships` or old task assignments, no password or `MustChangePassword` reset on reactivation, no filtered email unique index, no hard-deleting users.

---

## 2. Design Alternatives Considered

| Seam | Chosen Design | Rejected Alternative & Why |
| :--- | :--- | :--- |
| Reactivation endpoint shape | Single `PATCH /api/users/{userId:guid}/reactivate` (`Policies.AdminOrSuperAdmin`) handling `Standard` (own-silo for `Admin`, any for `SuperAdmin`) and `Admin` (`SuperAdmin` only) | Duplicate `/api/super-admin/admins/{userId}/reactivate` (`ReactivateAdminHandler` + `useReactivateAdmin`) — `ResetPasswordModal` already reuses `POST /api/users/{userId}/reset-password` for both roles, and a separate hook risked omitting `["users"]` invalidation. |
| Inactive owning `Admin` | Optional `targetAdminId` on `PATCH /api/users/{userId:guid}/reactivate` + `ReactivateUserModal.tsx` when `user.role === "Standard" && !user.adminIsActive` | Blocking with `409` requiring `SuperAdmin` to reactivate the owning `Admin` first — move-during-reactivation matches `RestoreTeamHandler` / `RestoreTeamModal` (`src/TMS.Api/Features/Teams/RestoreTeamHandler.cs`, `src/TMS.Web/src/features/tasks/RestoreTeamModal.tsx`). |
| Frontend modal reuse | Dedicated `ReactivateUserModal.tsx` (within the ~150-line component ceiling, following `RestoreTeamModal.tsx`) | Adding `mode?: "reassign" \| "reactivate"` to `ReassignUserModal.tsx` (already 155 lines) — combines reassign and reactivate state/submit logic in one component past `AGENTS.md` §4.1's ~150-line ceiling. |
| Lock ordering | Hint-read `user.AdminId` without lock → sort **all** distinct non-null IDs `{ userId, observedOwnerAdminId, requestedTargetAdminId }` ascending via .NET `Guid.CompareTo` → `UPDLOCK, HOLDLOCK` each → re-verify cross-silo `404` then `user.AdminId == observedOwnerAdminId` (`409` if changed) | Locking `userId` before sorting `ownerAdminId`/`targetAdminId` — causes AB-BA deadlocks when two reactivation calls cross-target each other. |
| Password & `MustChangePassword` | Keep existing `PasswordHash` and `MustChangePassword` unchanged; rotate `SecurityStamp` and evict `IMemoryCache` | Forcing `MustChangePassword = true` or issuing a new temporary password during reactivation — `Reset password` already handles credential resets separately. |
| Email uniqueness | Keep `UX_Users_Email` across active and inactive rows (no filtered index); `409` on duplicate create | Filtered `WHERE IsActive = 1` email index — breaks `Done` task history and audit ID continuity (`CreatedById`, `DeletedById`). |
| UI button placement | Swap `Deactivate` ↔ `Reactivate` in place based on `isActive` | Adding a 4th action button per row. |

---

## 3. API Contract & DTOs

### 3.1 `ManagedUserDto` (`src/TMS.Api/DTOs/Users/ManagedUserDto.cs`)
- Add `public required bool AdminIsActive { get; init; }`
- Set in `src/TMS.Api/Features/Users/GetUsersHandler.cs`: `AdminIsActive = u.Admin!.IsActive` (safe because `GetUsersHandler.cs` L30 filters `.Where(u => u.Role == SystemRole.Standard && u.AdminId != null)`).
- Set in `src/TMS.Api/Features/Users/CreateUserHandler.cs`: `AdminIsActive = targetAdmin.IsActive` (always `true` after active `Admin` validation).

### 3.2 `ReactivateUserRequest` (`src/TMS.Api/DTOs/Users/ReactivateUserRequest.cs`)
```csharp
namespace TMS.Api.DTOs.Users;

public sealed class ReactivateUserRequest
{
    public Guid? TargetAdminId { get; init; }
}
```
- `Guid.Empty` is normalized to `null` inside `ReactivateUserHandler.cs` (not on the DTO), matching `RestoreTeamHandler.cs`.
- Accepted "omitted" inputs: empty body, `{}`, `{ "targetAdminId": null }`, `{ "targetAdminId": "00000000-0000-0000-0000-000000000000" }`. Passing `""` is rejected by ASP.NET Core `System.Text.Json` with `400 Bad Request`.

### 3.3 `PATCH /api/users/{userId:guid}/reactivate`
- Policy: `Policies.AdminOrSuperAdmin` (allows `SystemRole.Admin` and `SystemRole.SuperAdmin`; returns `403` for `Standard` users). `MustChangePasswordFilter` applies normally because this is a non-auth endpoint.
- Route constraint: `{userId:guid}` returns `404` for malformed non-GUID IDs.
- Controller action on `src/TMS.Api/Features/Users/UsersController.cs`:
  - `[HttpPatch("{userId:guid}/reactivate")]`
  - `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReactivateUserRequest? request` (`Microsoft.AspNetCore.Mvc.ModelBinding`, matching `TeamsController.cs` `RestoreTeam`).
- Handler: `src/TMS.Api/Features/Users/ReactivateUserHandler.cs`, registered via `builder.Services.AddScoped<ReactivateUserHandler>()` in `src/TMS.Api/Program.cs`.

#### Locking, Query Filters & Cross-Handler Order
- `AppDbContext.cs` defines **no** EF Core query filter on `Users` (`AdminFilter` and `SoftDeleteFilter` apply only to `Teams` and `Tasks`).
- Use the existing `FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {id}")` pattern (matching `RestoreTeamHandler.cs`, `DeactivateUserHandler.cs`, and `DeactivateAdminHandler.cs`).
- Collect distinct non-null IDs from `{ userId, userHint.AdminId, requestedTargetAdminId }`, sort ascending with .NET `Guid.CompareTo`, and lock each ID once inside a `READ COMMITTED` transaction:
  - Track the row when `id == userId` (mutated on save).
  - Use `.AsNoTracking()` for read-only admin lock rows (`id != userId`).
  - Resolve `ownerAdmin` and `targetAdmin` references from the fetched rows by ID (handles coinciding IDs such as `ownerAdminId == targetAdminId` or `userId == targetAdminId` without re-querying).
- Cross-handler compatibility: `DeactivateUserHandler`, `DeactivateAdminHandler`, and `CreateUserHandler` lock single `Users` rows; `RestoreTeamHandler` locks `Teams` then `Users` sorted by .NET `Guid.CompareTo`. Single-table `Users` flows never take opposite table locks; any SQL Server `1205` deadlock from multi-table flows maps to `409 Conflict` via `GlobalExceptionHandler`.

#### Validation & Error Order
1. `!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue` → `401 Unauthorized`.
2. `_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue` → `401 Unauthorized`.
3. Normalize `requestedTargetAdminId` (`Guid.Empty` → `null`).
4. Hint-read `userHint = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new { u.Id, u.AdminId }).FirstOrDefaultAsync(ct)`.
   - If `userHint == null` → `404 Not Found`.
5. Lock distinct non-null IDs `{ userId, userHint.AdminId, requestedTargetAdminId }` in global ascending .NET `Guid` order inside a `READ COMMITTED` transaction.
6. Re-read guards under lock (rollback before returning error):
   - `user == null` → `404 Not Found`.
   - **Cross-silo / role check first (before any `409`, preventing ID enumeration):**
     If `_currentUser.Role == SystemRole.Admin && (user.Role != SystemRole.Standard || user.AdminId != _currentUser.AdminId)` → `404 Not Found`.
   - `user.AdminId != userHint.AdminId` → `409 Conflict` ("User changed concurrently. Please retry.").
   - `user.Role == SystemRole.SuperAdmin` → `409 Conflict` ("The Super Admin account cannot be reactivated here.").
   - `user.Role == SystemRole.Standard && !user.AdminId.HasValue` → `409 Conflict` ("User is missing an owning Admin.").
7. **Already active (idempotency):**
   - If `user.IsActive`:
     - If `user.Role == SystemRole.Admin && requestedTargetAdminId.HasValue` → rollback, `400 Bad Request` ("Target Admin ID is only valid for Standard users.").
     - If `user.Role == SystemRole.Standard && requestedTargetAdminId.HasValue && requestedTargetAdminId.Value != user.AdminId.Value` → rollback, `400 Bad Request` ("User is already active. Use reassign user to move them.").
     - Rollback, call `_stampValidator.Evict(userId)` (clears any stale `IsActive = false` cache entry, matching `DeactivateUserHandler.cs` L90 and `DeactivateAdminHandler.cs` L69), return `204 No Content` (no reactivation log).
8. **`user.Role == SystemRole.Admin` (`SuperAdmin` only):**
   - If `requestedTargetAdminId.HasValue` → rollback, `400 Bad Request` ("Target Admin ID is only valid for Standard users.").
   - `user.IsActive = true;`
9. **`user.Role == SystemRole.Standard`:**
   - `bool ownerIsActive = ownerAdmin != null && ownerAdmin.IsActive && ownerAdmin.Role == SystemRole.Admin;`
   - If `ownerIsActive`:
     - If `requestedTargetAdminId.HasValue && requestedTargetAdminId.Value != ownerAdmin!.Id` → rollback, `400 Bad Request` ("User's owning Admin is active. Use reassign user to move them.").
     - `user.IsActive = true;`
   - Else (owning `Admin` is inactive):
     - If `!requestedTargetAdminId.HasValue` → rollback, `409 Conflict` ("Select an active target Admin to reactivate this user.").
     - If `targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin` → rollback, `422 Unprocessable Entity` ("Target Admin must be an active Admin account.").
     - `user.AdminId = targetAdmin.Id;`
     - `user.IsActive = true;`
10. Rotate `user.SecurityStamp = Guid.NewGuid();`, `await _db.SaveChangesAsync(ct);`, `await transaction.CommitAsync(ct);`.
    - `ActiveUserCount` on `AdminDto` is computed at read time in `src/TMS.Api/Features/SuperAdmin/GetAdminsHandler.cs` L30–33 (not stored or mutated here).
11. Post-commit: `_stampValidator.Evict(userId);` (invalidates cached auth-cookie check in `SecurityStampValidator`). Log structured info: `User {UserId} reactivated by {ActorId} (ownerChanged={OwnerChanged})` where `ownerChanged` is `true` only when a `Standard` user's `AdminId` changed to `targetAdmin.Id`. Return `204 No Content`. (If logging throws post-commit, DB state is already committed.)

#### Self-Target Behavior
- `Admin` targeting self: `404 Not Found` (non-`Standard`).
- `SuperAdmin` targeting self: `409 Conflict` (`SuperAdmin` guard).

#### Error Codes Summary
| Status | Cause |
| :--- | :--- |
| `400` | Malformed `targetAdminId` (e.g., `""`), any non-empty `targetAdminId` for an `Admin`, or a different `targetAdminId` for an active user / active owning `Admin` |
| `401` | Unauthenticated caller, or non-`SuperAdmin` missing `AdminId` claim |
| `403` | `Standard` user (`TeamLead` or `Member`), or `MustChangePassword == true` |
| `404` | Missing user, malformed GUID, or `Admin` targeting cross-silo / non-`Standard` account |
| `409` | Concurrent `AdminId` change, `SuperAdmin` target, `Standard` missing `AdminId`, inactive owning `Admin` without `targetAdminId`, or SQL Server deadlock `1205` |
| `422` | Inactive owning `Admin` with missing, inactive, or non-`Admin` `targetAdminId` |

#### Known Existing Ceilings
- `SecurityStampValidator` uses in-process `IMemoryCache` (5m sliding / 15m absolute). If deploying more than one API replica, replace it with a distributed cache or accept up to 5m sliding / 15m absolute lag on reactivation.
- An unexpired unused `PasswordResetOtp` issued before deactivation remains usable after reactivation until it expires.

---

## 4. Frontend Design (`src/TMS.Web`)

### Shared Infrastructure Contracts
- `apiRequest<T>(path, options)` (`src/TMS.Web/src/lib/apiClient.ts`): attaches `X-CSRF-TOKEN` on `PATCH`, skips `Content-Type: application/json` when `body === undefined`, sends `credentials: "include"`, returns `undefined as T` on `204`, and throws `ApiError { status, title, detail?, code? }`. UI renders `error.detail ?? error.title ?? fallback`.
- `ADMINS_QUERY_KEY` (`src/TMS.Web/src/features/super-admin/useAdmins.ts`): `["admins"] as const`.
- `ConfirmDialog` (`src/TMS.Web/src/components/ConfirmDialog.tsx`): props `{ open, title, description, confirmLabel?, confirmVariant?, isPending?, errorMessage?, onConfirm, onCancel }`. Add optional `confirmVariant?: "danger" | "primary"` (default `"danger"`) so `Reactivate` confirmations use `"primary"` instead of a red destructive button.

### Changes
1. **`src/TMS.Web/src/types/api.ts`**:
   - Add `adminIsActive: boolean;` to `ManagedUserDto`.
   - Add `export interface ReactivateUserRequest { targetAdminId?: string | null; }`.
2. **`src/TMS.Web/src/features/teams/useUsers.ts`**:
   - Add `useReactivateUser()`:
     - Accepts `{ userId: string; payload?: ReactivateUserRequest }`.
     - Calls `PATCH /api/users/${encodeURIComponent(userId)}/reactivate`; includes `body: payload` only when `payload?.targetAdminId` is a non-empty string (omits `body` for `undefined`, `null`, or `""`).
     - Invalidates `["users"]` and `ADMINS_QUERY_KEY` on success and on `400`/`404`/`409`/`422` errors.
3. **`src/TMS.Web/src/features/super-admin/useAdmins.ts`**:
   - Update `useDeactivateAdmin()` to invalidate `["users"]` alongside `ADMINS_QUERY_KEY` on success and on `404`/`409` errors so `UsersDirectoryPanel` does not retain stale `adminIsActive: true`.
4. **`src/TMS.Web/src/features/teams/ReactivateUserModal.tsx`** (follows `RestoreTeamModal.tsx` structure: dialog shell, `useAdmins(open)` dropdown, inline `role="alert"` error, disabled submit while pending):
   - Props: `{ user: ManagedUserDto | null; onClose: () => void }`.
   - Filters `adminsQuery.data` client-side to `admin.isActive`.
   - Tracks `activeUserIdRef.current = user?.id ?? null`; ignores async resolution/rejection if `activeUserIdRef.current !== submittedUserId`.
   - Disables Submit when pending, when `targetOptions.length === 0` (shows `"No active Admins available."`), or when `!targetAdminId` / `!isValidTarget`.
   - Submits `useReactivateUser().mutateAsync({ userId: submittedUserId, payload: { targetAdminId } })`.
   - Displays `400`/`409`/`422` `ApiError` (`error.detail ?? error.title`) inline inside `role="alert"`.
5. **`src/TMS.Web/src/features/teams/UsersDirectoryPanel.tsx`** (currently 141 lines — keep change minimal):
   - Adds optional props `onReactivate?: (user: ManagedUserDto) => void` and `canReactivateOrphan?: boolean` (default `false`; `TeamManagementPage` passes `isSuperAdmin`).
   - When `user.isActive`: shows `Deactivate` button (`variant="danger"`).
   - When `!user.isActive` and `onReactivate` is provided: shows `Reactivate` button (`variant="outline"`); disabled with native `title="Owner Admin is inactive"` when `!user.adminIsActive && !canReactivateOrphan`.
6. **`src/TMS.Web/src/features/teams/TeamManagementPage.tsx`** (uses `selectedAdminId` SuperAdmin silo filter state):
   - Adds `reactivateTarget`, `reactivateError`, `reactivateModalUser` states (all reset in `useEffect([selectedAdminId])`, guarded with `selectedAdminIdRef` matching existing `deleteTeam` callback pattern).
   - On `onReactivate(user)`: if `user.adminIsActive`, opens `ConfirmDialog` (`title="Reactivate user"`, `confirmVariant="primary"`); if `!user.adminIsActive && isSuperAdmin`, opens `ReactivateUserModal`.
   - If direct `ConfirmDialog` hits `409` (owning `Admin` deactivated concurrently after page load), keeps `ConfirmDialog` open displaying `error.detail ?? error.title` while `useReactivateUser` refreshes `["users"]` and `ADMINS_QUERY_KEY`.
7. **`src/TMS.Web/src/features/super-admin/AdminManagementPage.tsx`** (already 173 lines — keep change minimal):
   - Reuses `useReactivateUser` from `../teams/useUsers` (invalidates both `["users"]` and `ADMINS_QUERY_KEY`).
   - Adds `reactivateTarget` and `reactivateError` states.
   - When `admin.isActive`: shows `Deactivate` button (`variant="danger"`).
   - When `!admin.isActive`: shows `Reactivate` button (`variant="outline"`) opening `ConfirmDialog` (`title="Reactivate Admin"`, `confirmVariant="primary"`). Displays `error.detail ?? error.title` inline on failure.

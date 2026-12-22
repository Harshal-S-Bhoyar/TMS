# TMS Phase 2 Design Spec — Governance, Admin Users, Team Management & Role-Based Routing

## 1. Grounding & Terminology

### 1.1 Terminology & Filter Map
- Use **`cross-Admin`** (not `cross-silo`) across all Phase 2 docs.
- Use backticked identifiers (`` `SuperAdmin` ``, `` `Admin` ``, `` `Standard` ``, `` `TeamLead` ``, `` `Member` ``) for enum/code values and plain prose ("Super Admin", "Admin", "Standard user", "Team Lead", "Member") for UI copy.
- **VSA:** Vertical Slice Architecture (one thin `[ApiController]` delegating each action to a dedicated `*Handler.cs` class).
- **EF Core Named Query Filters (`AppDbContext`):**
  - `Teams`: `"Admin"` filter only (no `"SoftDelete"` filter).
  - `Tasks`: `"Admin"` and `"SoftDelete"` (`AppDbContext.SoftDeleteFilter`, value `"SoftDelete"`).
  - `Users` and `TeamMemberships`: no named query filters — every handler scopes explicitly by `AdminId` / `Role`.
- **`SecurityStampValidator`:** Existing singleton backed by `IMemoryCache` (5m sliding / 15m absolute TTL); call `Evict(userId)` after commit on password resets.
- **`PasswordRules.IsValid` (existing `src/TMS.Api/Common/Auth/PasswordRules.cs`):** `8–128` characters, at least one ASCII uppercase (`A–Z`), one ASCII lowercase (`a–z`), and one ASCII digit (`0–9`); symbols and whitespace allowed.

### 1.2 Baseline & Impacted Seams
- Phase 0 + Phase 1 committed on branch `phase-0-1` (`8d2acbe`), with all 8 Phase 1 gates met (`G1`–`G8`).
- Existing seams modified in Phase 2:
  - `src/TMS.Api/Program.cs`: register `SuperAdminOnly` and `AdminOrSuperAdmin` policies; register 11 scoped Phase 2 VSA handlers; configure `new JsonStringEnumConverter(null, allowIntegerValues: false)` on Controllers so numeric enum payloads fail with `400`.
  - `src/TMS.Api/Common/Errors/GlobalExceptionHandler.cs`: start exception chain walk at `exception` itself (not `InnerException`) so direct `SqlException` thrown by `ExecuteUpdateAsync`/`ExecuteDeleteAsync` is caught alongside `DbUpdateException` (`2601`/`2627`), keeping `ForgotPasswordHandler.cs:142` compatible; map SQL Server `1205` deadlock to `409 Conflict`.
  - `src/TMS.Api/DTOs/Auth/UserDto.cs`: add `required bool IsTeamLead` and `required string DefaultRoute`.
  - `src/TMS.Api/Features/Auth/AuthSessionResult.cs`: expose claim fields `Id`, `Email`, `Role`, `AdminId`, `SecurityStamp` directly alongside optional `UserDto? User` so `ChangePasswordHandler` skips an unneeded `TeamMemberships` query on its `204` response.
  - `src/TMS.Api/Common/Auth/AuthClaims.cs`: add overload `CreatePrincipal(Guid id, string email, SystemRole role, Guid? adminId, Guid securityStamp)` and delegate existing `CreatePrincipal(UserDto user, Guid securityStamp)` to it.
  - `src/TMS.Api/Features/Auth/LoginHandler.cs`: populate claim fields on `AuthSessionResult` plus `User` with `IsTeamLead` and `DefaultRoute` via `UserRouteHelper`.
  - `src/TMS.Api/Features/Auth/GetMeHandler.cs`: project an intermediate anonymous object first, compute `IsTeamLead` and `DefaultRoute` via `UserRouteHelper`, then construct `UserDto`.
  - `src/TMS.Api/Features/Auth/ChangePasswordHandler.cs`: populate `AuthSessionResult` claim fields directly (no `IsTeamLeadAsync` query); reorder transaction writes to `PasswordResetOtps -> Users` matching `Auth/ResetPasswordHandler` and `Users/AdminResetPasswordHandler`. If the conditional `Users` update affects `!= 1` row, roll back OTP invalidation, call `_stampValidator.Evict(user.Id)`, and return `401 Unauthorized` (`"Authentication required."`), matching Phase 1 so `AuthController.ChangePassword` signs out the dead cookie. Keep existing cookie refresh via `SignInAsync` on success.
  - `src/TMS.Api/Features/Auth/AuthController.cs`: guard `result.Value.User == null` in `Login` (defensive `500` check) and update `SignInSessionAsync` to read raw claim fields from `AuthSessionResult`.
  - `tests/TMS.Api.Tests/AuthIntegrationTests.cs`:
    - Rename `TeamsProbeController` `[Route("api/teams")]` (line 38) to `[Route("api/probe/teams")]` (also verify `AntiforgeryFilterTests.cs:40` still loads it harmlessly).
    - Update all 4 probe calls (lines 493, 496, 570, 1140) across `MustChangePasswordFilter_OrdersAfterAntiforgery_AndBlocksNonExemptRoutes`, `ChangePassword_EnforcesOrderAndBoundaries_RefreshesCookieAndUnlocksTeams`, and `AuthCookie_AccessDenied_Returns403ProblemDetailsNot302`.
    - Update both `new UserDto { ... }` initializers in `AuthClaims_StandardIncludesAdminId_AdminAndSuperAdminOmitAdminId` (lines 587, 597) with `IsTeamLead` and `DefaultRoute`.
    - Assert `isTeamLead` and `defaultRoute` on `POST /api/auth/login` and `GET /api/auth/me`.
  - `src/TMS.Web/package.json` & `package-lock.json`: install `@radix-ui/react-dialog` and `@radix-ui/react-select` (approved by user; see §2.5).
  - `src/TMS.Web/src/lib/utils.ts`: **already exists** (exports `cn(...)`). Leave untouched per `project_rules.md` §8.4 (primitives may keep plain string concatenation or import `cn`).
  - `src/TMS.Web/src/types/api.ts`, `src/TMS.Web/src/features/auth/{AuthGuard.tsx,LoginPage.tsx,ChangePasswordPage.tsx}` (`LoginPage` and `ChangePasswordPage` both navigate via `safeDefaultRoute(user)` — no redirect via `/`), `src/TMS.Web/src/App.tsx` (deletes `HomeShell` and renders shared `DashboardLayout`).
  - `src/TMS.Web/src/__tests__/setup.ts`: add minimal jsdom polyfills (`hasPointerCapture`, `setPointerCapture`, `releasePointerCapture`, `scrollIntoView`, `ResizeObserver`) required by `@radix-ui/react-select`.
  - `src/TMS.Web/src/__tests__/features/auth/{AuthGuard,LoginPage,ChangePasswordPage,ForgotPasswordPage,HomeShellLogout}.test.tsx`: update `UserDto` fixtures and role-route `<Route>` entries. In `HomeShellLogout.test.tsx` (filename kept to preserve existing test history; covers `DashboardLayout` logout), add MSW handler for `GET /api/super-admin/admins` (avoids `onUnhandledRequest: "error"`) and replace the `"Workspace Ready"` assertion. (`apiClient.test.ts` and `useCurrentUser.test.tsx` require no edits.)
  - Docs inside `OWNS`: `Documents/project_rules.md`, `Documents/feature_specifications.md` (including stale lines 14, 74, and 172), `Documents/architecture_decisions_and_folder_structure.md`.

### 1.3 Locked Scope & Non-Goals
- **Included (matches `GATES.md`):**
  - Policies: `SuperAdminOnly`, `AdminOrSuperAdmin`.
  - `UserDto.{isTeamLead, defaultRoute}` (`"/super-admin"`, `"/admin"`, `"/team-lead"`, `"/member"`).
  - `SuperAdminController`, `UsersController`, `TeamsController` endpoints listed in §2.3.
  - Inactive accounts remain visible in `GET /api/users` and `GET /api/super-admin/admins`.
  - Brand-Kit-styled `shadcn/ui` primitives (`button`, `badge`, `dialog`, `input`, `select`, `table`) backed by `@radix-ui/react-dialog` and `@radix-ui/react-select`.
  - Reusable `DashboardLayout` + role-based routing (`/super-admin`, `/admin`, `/teams`, `/team-lead`, `/member`).
  - Temp password modals with manual input, CSPRNG `"Generate"` button, and one-time copyable credentials card in React state only.
- **Excluded (deferred or outside `OWNS`):**
  - `DeactivateUserHandler` and `DeactivateAdminHandler` (Phase 5).
  - SignalR `TaskHub` (`/hubs/tasks`), `TaskUpdated` broadcast on `RemoveTeamMember`, and `ConnectionTracker.AbortUserConnections` on password reset (Phase 4/5).
  - `TasksController`, `ValidAssigneePool`, `features/tasks/` (Phase 3).
  - `UseForwardedHeaders`, pagination on admins/users/teams lists (assumed scale: `<500` concurrent users per `Documents/architecture_decisions_and_folder_structure.md` ADR-0003).
  - Non-`OWNS` doc files (`Documents/development_plan.md`, `Documents/ui_wireframes.md`, and unrelated sections of `Documents/architecture_decisions_and_folder_structure.md` §5.1/§5.5 & `Documents/feature_specifications.md` §2) are left untouched in Phase 2 to keep edits scoped.

---

## 2. Design Decisions & Alternatives Considered

### 2.1 Brainstormed Alternatives

| Seam | Chosen Design | Rejected Alternative | Why Chosen |
|---|---|---|---|
| **Team Roster Loading** | Add `GET /api/teams/{teamId}/members` (`AdminOrSuperAdmin`); keep `GET /api/teams` lightweight | Embed `members[]` inside `GET /api/teams` | Smaller payload for workspace/sidebar team lists; avoids loading all rosters when viewing 1 team. |
| **Role-Based Routes** | Backend computes `isTeamLead` + `defaultRoute` on `UserDto`; role routes compose one shared `DashboardLayout` & reusable feature components | Separate dashboard codebases per role, or single `/` URL for all roles | Backend-verified URL per role with no duplicated layouts or pages. |
| **Cross-Admin Transaction Locking** | `READ COMMITTED` + `.AsNoTracking()` row lock on `Teams` (`WITH (UPDLOCK, HOLDLOCK)`), lock order `Teams -> TeamMemberships -> Tasks` | `IsolationLevel.Serializable` range locks on `Reassign` alone | Prevents cross-Admin `TeamMembership` race leaks without `Serializable` range-lock deadlocks or tracked-entity drift. |
| **UI Primitive Dependencies** | Add only `@radix-ui/react-dialog` and `@radix-ui/react-select`; plain `Record<Variant, string>` maps in `button.tsx`/`badge.tsx` | Add `class-variance-authority`, `clsx`, `tailwind-merge`, `lucide-react` | Avoids helper libraries for 2–3 variants; beginner-friendly. |
| **Users Directory** | `UsersDirectoryPanel` as a tab inside `TeamManagementPage` showing all `Standard` users (active + inactive, incl. 0-team users) | Only show users who belong to a team | Admins/Super Admins must inspect inactive users and reset passwords for 0-team users. |
| **`AuthSessionResult` Shape** | Claim fields directly on `AuthSessionResult` + optional `UserDto? User` (`LoginHandler` only) | Run an unused `IsTeamLeadAsync` query inside `ChangePasswordHandler` | Removes an unneeded DB query while keeping `UserDto` properties `required`. |

### 2.2 Authorization Policies & `UserRouteHelper`
- `src/TMS.Api/Common/Auth/Policies.cs`: `SuperAdminOnly`, `AdminOrSuperAdmin`.
- Registered in `Program.cs`:
  - `SuperAdminOnly`: `policy.RequireRole(nameof(SystemRole.SuperAdmin))`
  - `AdminOrSuperAdmin`: `policy.RequireRole(nameof(SystemRole.Admin), nameof(SystemRole.SuperAdmin))`
- `src/TMS.Api/Common/Auth/UserRouteHelper.cs`:
  - `IsTeamLeadAsync(AppDbContext db, Guid userId, SystemRole role, CancellationToken ct)`: returns `false` for `Admin`/`SuperAdmin`; for `Standard`, runs `db.TeamMemberships.AsNoTracking().AnyAsync(m => m.UserId == userId && m.Role == TeamRole.TeamLead, ct)`.
  - `ResolveDefaultRoute(SystemRole role, bool isTeamLead)`: `SuperAdmin` → `"/super-admin"`, `Admin` → `"/admin"`, `Standard` + `isTeamLead` → `"/team-lead"`, `Standard` + `!isTeamLead` → `"/member"`.
- `AuthClaims.CreatePrincipal` does not store `isTeamLead` or `defaultRoute` in cookies (always freshly computed from DB on `login`/`me`).

### 2.3 DTO Contracts, Concurrency & Handler Rules

#### Response DTOs (C# / TS types & nullability)
| DTO | Properties (C# types) |
|---|---|
| `AdminDto` | `Guid Id`, `string Email`, `bool IsActive`, `int TeamCount`, `int ActiveUserCount` (`Role == Standard && IsActive && AdminId == admin.Id`), `DateTimeOffset CreatedAt` |
| `ReassignTeamResultDto` | `Guid TeamId`, `Guid NewAdminId`, `int TasksReassigned` |
| `ManagedUserDto` | `Guid Id`, `string Email`, `SystemRole Role`, `Guid AdminId`, `string AdminEmail`, `bool IsActive`, `bool MustChangePassword`, `bool IsTeamLead`, `DateTimeOffset CreatedAt` (only `Standard` users are returned, so `AdminId`/`AdminEmail` are non-null) |
| `TeamDto` | `Guid Id`, `string Name`, `Guid AdminId`, `string AdminEmail`, `Guid? LeadUserId`, `string? LeadEmail`, `int MemberCount` (all `TeamMemberships` incl. `TeamLead`), `DateTimeOffset CreatedAt` |
| `TeamMemberDto` | `Guid UserId`, `string Email`, `bool IsActive`, `TeamRole Role`, `DateTimeOffset JoinedAt` |

*(No `Location` header required on `201` responses; callers read the returned DTO body.)*

#### Shared Locking & Error Rules
- **Team-mutating lock order:** `Teams` (`.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")` — full column list required by EF Core; EF wraps it as a derived table with the `"Admin"` filter applied in the outer `WHERE`, preserving `404` and avoiding tracked-entity drift against subsequent `ExecuteUpdateAsync`) → `TeamMemberships` → `Tasks`.
- **Password-reset/change lock order:** `PasswordResetOtps` → `Users` (enforced across `Auth/ResetPasswordHandler`, `Auth/ChangePasswordHandler`, and `Users/AdminResetPasswordHandler` to prevent AB-BA deadlocks).
- **`GlobalExceptionHandler` updates:** `IsUniqueConstraintViolation(Exception)` starts walking at `exception` itself and unwraps both `DbUpdateException` and direct `SqlException` for SQL errors `2601`/`2627` → `409 Conflict` (`"Duplicate record conflict."`). `IsDeadlock(Exception)` matches SQL error `1205` → `409 Conflict` (`"Concurrent modification conflict. Please retry."`).
- **Caller identity check:** Verify `_currentUser.UserId` is non-null (`401`). Verify `_currentUser.AdminId` is non-null only when `_currentUser.Role != SystemRole.SuperAdmin`.
- **Validation precedence:** Shape/required/password checks (`400`) run before DB existence/active checks (`422`), except on `Admin` callers probing non-`Standard` or cross-Admin resources (returns `404` first to avoid ID enumeration).
- **Verified SQL Server index/constraint names** (`InitialSchema.cs`): `PK_TeamMemberships`, `UX_TeamMemberships_OneLeadPerTeam`, `UX_Teams_AdminId_Name`, `UX_Users_Email`.
- **Soft-delete divergence rationale:** `ReassignOrphanedTeamHandler` clears `AssigneeId` on active **and** soft-deleted open tasks because the entire team leaves the old Admin's silo. `RemoveTeamMemberHandler` clears active open tasks only (`DeletedAt == null`) so historical deleted tasks remain untouched; Phase 5/3 `RestoreTaskHandler` auto-clears any invalid `AssigneeId` upon restore (matching `project_context.md`).

#### `SuperAdminController` (`[Authorize(Policy = Policies.SuperAdminOnly)]`, `[Route("api/super-admin")]`)
- **`GET /api/super-admin/admins`** → `GetAdminsHandler`:
  - Returns `200 AdminDto[]` (active and inactive Admins, ordered by `Email`), single `.AsNoTracking()` projection query.
- **`POST /api/super-admin/admins`** → `CreateAdminHandler`:
  - Request: `CreateAdminRequest { [Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(256)] string Password }`.
  - Validates `PasswordRules.IsValid` (`400`, `PasswordRules.ValidationErrorMessage`), normalizes `email.Trim().ToLowerInvariant()`, checks duplicate email (`409` `"An account with this email already exists."`).
  - Inserts `User` (`Id = Guid.CreateVersion7()`, `Role = Admin`, `AdminId = null`, `IsActive = true`, `MustChangePassword = true`, `SecurityStamp = Guid.NewGuid()`). Returns `201 AdminDto` (`teamCount = 0`, `activeUserCount = 0`).
- **`POST /api/super-admin/teams/{teamId}/reassign`** → `ReassignOrphanedTeamHandler`:
  - Request: `ReassignTeamRequest { [Required] Guid? TargetAdminId }` (`nullable` so `{}` returns `400`; also reject `TargetAdminId == Guid.Empty` with `400`).
  - Inside `READ COMMITTED` transaction (`Teams -> TeamMemberships -> Tasks`):
    1. Lock `Teams` row via `.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")`. Missing → rollback & `404` (`"Team not found."`).
    2. Capture `oldAdminId = team.AdminId`. If `targetAdminId == oldAdminId` → rollback & `400` (`"Team already belongs to this Admin."`).
    3. Load target `User` (`.AsNoTracking()`). Missing, `!IsActive`, or `Role != Admin` → rollback & `422` (`"Target Admin must be an active Admin account."`).
    4. Duplicate team name check (`t.AdminId == targetAdminId && t.Name == team.Name && t.Id != teamId`) → rollback & `409` (`"Target Admin already has a team with this name."`).
    5. Conditional update `Teams.Where(t => t.Id == teamId && t.AdminId == oldAdminId)` setting `AdminId = targetAdminId` (`Team` has no `UpdatedAt` column). If `updated != 1`, rollback & `409` (`"Concurrent modification conflict. Please retry."`). (Race on `UX_Teams_AdminId_Name` caught by `GlobalExceptionHandler` → `409`.)
    6. Delete all `TeamMemberships` where `TeamId == teamId` (`ExecuteDeleteAsync`).
    7. Update `Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(t => t.TeamId == teamId)` setting `AdminId = targetAdminId`, `UpdatedAt = now` → captures `tasksReassigned` (active + soft-deleted).
    8. Update `Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).Where(t => t.TeamId == teamId && t.Status != WorkStatus.Done && t.AssigneeId != null)` setting `AssigneeId = null`, `UpdatedAt = now` (preserves `Done` history).
    9. Commit, log `{TeamId}`, `{OldAdminId}`, `{NewAdminId}`, `{TasksReassigned}`, return `200 ReassignTeamResultDto`.

#### `UsersController` (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`, `[Route("api/users")]`)
- **`GET /api/users?adminId={guid?}`** → `GetUsersHandler`:
  - `Admin`: ignores `?adminId=`; filters `u.Role == Standard && u.AdminId == currentAdminId`.
  - `SuperAdmin`: filters `u.Role == Standard` (plus `u.AdminId == adminId.Value` when supplied; unknown `adminId` returns `200 []`; an inactive `Admin` retains and returns any `Standard` users whose `AdminId` still matches).
  - Returns active and inactive users, ordered by `u.Email`, as `200 ManagedUserDto[]`.
- **`POST /api/users`** → `CreateUserHandler`:
  - Request: `CreateUserRequest { [Required, EmailAddress, MaxLength(256)] string Email, [Required, MaxLength(256)] string Password, Guid? AdminId }`.
  - Validates `PasswordRules.IsValid` (`400`) first.
  - `Admin`: ignores `request.AdminId`, stamps `currentAdminId`. `SuperAdmin`: requires non-empty `request.AdminId` (`400` `"Target Admin ID is required."`) and verifies an existing active `Admin` (`422` `"Target Admin must be an active Admin account."`).
  - Normalizes email, checks duplicate email (`409` `"An account with this email already exists."`).
  - Inserts `User` (`Id = Guid.CreateVersion7()`, `Role = Standard`, `AdminId = targetAdminId`, `IsActive = true`, `MustChangePassword = true`, `SecurityStamp = Guid.NewGuid()`). Returns `201 ManagedUserDto` (`isTeamLead = false`, `adminEmail` populated).
- **`POST /api/users/{userId}/reset-password`** → `AdminResetPasswordHandler`:
  - Request: `AdminResetPasswordRequest { [Required, MaxLength(256)] string NewPassword }`.
  - Check authorization/visibility before `PasswordRules.IsValid` so cross-Admin probes always return `404` even on malformed passwords:
    - Missing target → `404` (`"User not found."`).
    - Caller `Admin`: `target.Role != Standard || target.AdminId != currentAdminId` → `404` (`"User not found."`) (intentionally precedes self-check; covers cross-Admin users, `Admin`, `SuperAdmin`; allows both `Member` and `TeamLead`).
    - Caller `SuperAdmin`: `target.Id == currentUserId` → `400` (`"Cannot reset your own password here. Use change password."`); `target.Role == SuperAdmin` → `403` (`"Cannot reset another Super Admin's password."`).
    - `!target.IsActive` → `422` (`"Cannot reset password for an inactive user."`).
    - `!PasswordRules.IsValid(request.NewPassword)` → `400` (`PasswordRules.ValidationErrorMessage`).
  - Inside transaction (`PasswordResetOtps -> Users`):
    1. Invalidate active `PasswordResetOtps` (`UsedAt = now` where `UserId == userId && UsedAt == null`).
    2. Conditional update on `Users` matching `u.Id == userId && u.IsActive && u.Role == target.Role` plus explicit branch `target.AdminId.HasValue ? u.AdminId == target.AdminId.Value : u.AdminId == null` (avoids relying on EF `NULL == NULL` translation), setting `PasswordHash`, `MustChangePassword = true`, `SecurityStamp = Guid.NewGuid()`. If `updated != 1`, rollback & `409` (`"Concurrent modification conflict. Please retry."`).
    3. Commit, then call `_stampValidator.Evict(target.Id)` **after commit**. Return `204 No Content`.

#### `TeamsController` (`[Route("api/teams")]`)
- **`GET /api/teams?adminId={guid?}`** (`[Authorize]`) → `GetTeamsHandler`:
  - `"Admin"` filter active. `SuperAdmin`: optional `?adminId=` (unknown/inactive returns `200 []`). `Admin`: ignores `?adminId=`. `Standard`: ignores `?adminId=` and filters `t.Memberships.Any(m => m.UserId == currentUserId)`.
  - Ordered by `t.Name`, then `t.Id`. Returns lightweight `200 TeamDto[]`.
- **`POST /api/teams`** (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`) → `CreateTeamHandler`:
  - Request: `CreateTeamRequest { [Required, MaxLength(100)] string Name, Guid? AdminId }`.
  - Trims `name` (preserves display case; SQL Server CI collation enforces case-insensitive uniqueness via `UX_Teams_AdminId_Name`); rejects whitespace-only (`400` `"Team name is required."`).
  - `Admin` stamps own `AdminId`; `SuperAdmin` requires non-empty `adminId` (`400` `"Target Admin ID is required."`) belonging to an existing active `Admin` (`422` `"Target Admin must be an active Admin account."`).
  - Duplicate name under `targetAdminId` → `409` (`"A team with this name already exists for this Admin."`). Returns `201 TeamDto`.
- **`GET /api/teams/{teamId}/members`** (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`) → `GetTeamMembersHandler`:
  - Single `.AsNoTracking()` projection query starting from `_db.Teams.Where(t => t.Id == teamId)` (eliminates 2-query TOCTOU window). Returns `404` (`"Team not found."`) if missing/cross-Admin.
  - Ordered by `.OrderByDescending(m => m.Role == TeamRole.TeamLead).ThenBy(m => m.User.Email)`. Returns `200 TeamMemberDto[]`.
- **`PUT /api/teams/{teamId}/members/{userId}`** (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`) → `UpsertTeamMemberHandler`:
  - Request: `UpsertTeamMemberRequest { [Required] TeamRole? Role }` (`nullable` so `{}` returns `400`).
  - Check `!request.Role.HasValue || !Enum.IsDefined(request.Role.Value)` → `400` (`"A valid team role is required."`).
  - Inside `READ COMMITTED` transaction locking `Teams` first via `.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")` → `404` (`"Team not found."`) if missing or cross-Admin.
  - Load `User` by `userId` (`404` `"User not found."` if missing).
  - Scope checks:
    - Caller `Admin`: `user.Role != Standard || user.AdminId != team.AdminId` → `404` (`"User not found."`) (prevents enumerating `Admin`, `SuperAdmin`, or other Admins' users).
    - Caller `SuperAdmin`: `user.Role == Standard && user.AdminId != team.AdminId` → `404` (`"User not found."`); `user.Role != Standard` → `422` (`"Only standard users can be added to a team roster."`).
  - `!user.IsActive` → `422` (`"Inactive users cannot be added to a team."`).
  - If `role == TeamRole.TeamLead` and another user (`m.UserId != userId`) holds `TeamLead` in `teamId` → `409` (`"Team already has a Team Lead. Demote the current Lead first."`).
  - **Persistence:** Use tracked entity `Add` (for new membership, `JoinedAt = now`) or property update (`membership.Role = role`, **preserving `JoinedAt`**) + `SaveChangesAsync(ct)` (do NOT use `ExecuteUpdateAsync`, which throws raw `SqlException` and bypasses the local `DbUpdateException` catch).
  - Local `catch (DbUpdateException ex) when (GlobalExceptionHandler.IsUniqueConstraintViolation(ex))` inspects `SqlException.Message`:
    - Contains `UX_TeamMemberships_OneLeadPerTeam` → `409` `"Team already has a Team Lead. Demote the current Lead first."`
    - Contains `PK_TeamMemberships` → `409` `"User is already a member of this team."`
    - Fallback → `409` `"Concurrent modification conflict. Please retry."`
  - Commit and return `200 TeamMemberDto`.
- **`DELETE /api/teams/{teamId}/members/{userId}`** (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`) → `RemoveTeamMemberHandler`:
  - Inside `READ COMMITTED` transaction locking `Teams` first via `.AsNoTracking().FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")` → `404` (`"Team not found."`) if missing/cross-Admin.
  - Lock order `Teams -> TeamMemberships -> Tasks`:
    1. `TeamMemberships.Where(m => m.TeamId == teamId && m.UserId == userId && m.Team.AdminId == team.AdminId).ExecuteDeleteAsync(ct)` → if `0`, rollback & `404` (`"User is not a member of this team."`).
    2. `Tasks.Where(t => t.TeamId == teamId && t.AssigneeId == userId && t.Status != WorkStatus.Done).ExecuteUpdateAsync(...)` setting `AssigneeId = null`, `UpdatedAt = now` (active open tasks only; `Done` history preserved).
    3. Commit & return `204 No Content`.

### 2.4 Error Response Summary (`application/problem+json`)
| Case | HTTP | Exact `title` |
|---|---|---|
| Cross-Admin / missing team or user | `404` | `"Team not found."` / `"User not found."` |
| Non-member on `DELETE .../members/{userId}` | `404` | `"User is not a member of this team."` |
| Missing `adminId` (`SuperAdmin` `POST /users` or `/teams`) | `400` | `"Target Admin ID is required."` |
| Whitespace-only team name | `400` | `"Team name is required."` |
| Same-Admin team reassign | `400` | `"Team already belongs to this Admin."` |
| `SuperAdmin` self reset-password | `400` | `"Cannot reset your own password here. Use change password."` |
| Invalid/missing enum (`{}` / `1` / `"1"`) | `400` | `"A valid team role is required."` (or model-binding `400 ProblemDetails`) |
| `PasswordRules` failure | `400` | `PasswordRules.ValidationErrorMessage` |
| `SuperAdmin` resetting another `SuperAdmin` | `403` | `"Cannot reset another Super Admin's password."` |
| Authorization policy failure | `403` | `"Access denied."` |
| Duplicate email / team name | `409` | `"An account with this email already exists."` / `"A team with this name already exists for this Admin."` / `"Target Admin already has a team with this name."` |
| Second `TeamLead` / duplicate PK | `409` | `"Team already has a Team Lead. Demote the current Lead first."` / `"User is already a member of this team."` |
| Concurrency / SQL `1205` deadlock | `409` | `"Concurrent modification conflict. Please retry."` |
| Generic `GlobalExceptionHandler` `2601`/`2627` | `409` | `"Duplicate record conflict."` |
| Inactive / non-`Admin` `adminId` or `targetAdminId` | `422` | `"Target Admin must be an active Admin account."` |
| Inactive user reset-password | `422` | `"Cannot reset password for an inactive user."` |
| Inactive / non-`Standard` member upsert (`SuperAdmin`) | `422` | `"Inactive users cannot be added to a team."` / `"Only standard users can be added to a team roster."` |

### 2.5 Frontend Packages, Routing, Query Contract & UI Architecture
- **New npm dependencies in `src/TMS.Web/package.json` (user-approved):**
  - `@radix-ui/react-dialog`
  - `@radix-ui/react-select`
  - *(No `class-variance-authority`, `clsx`, `tailwind-merge`, `lucide-react`, `framer-motion`, `zod`, `react-hook-form`, or `axios`.)*
- **Mandatory frontend skills during `b-implement`:** `ui-ux-pro-max`, `unslop`, `baseline-ui`, `improve-ui`.
- **Brand Kit:** Reuse CSS variables from `src/TMS.Web/src/index.css` (`Documents/TMS_brand_kit.html`), `Space Grotesk` headings, `Inter` body, `Material Symbols Rounded` icons, 4dp grid, pill buttons, rounded cards. No `animate-in` or custom keyframe CSS.

#### `safeDefaultRoute(user)` & Route Guard Precedence (`AuthGuard.tsx`)
1. **Unauthenticated** (`!user`): allow `/login` and `/forgot-password`; redirect all other routes to `/login`.
2. **Auth query loading/error on `/forgot-password`**: allow `/forgot-password` while `useCurrentUser()` is `isPending` or `isError`.
3. **Forced password change** (`user.mustChangePassword === true`): allow `/change-password` and `/forgot-password`; redirect all other routes to `/change-password`.
4. **Role/route check**: compute `safeDefaultRoute(user)`:
   - If `user.defaultRoute` is in `["/super-admin", "/admin", "/team-lead", "/member"]`, return it.
   - Otherwise **derive fallback from `user.role` and `user.isTeamLead`** (`SuperAdmin` → `"/super-admin"`, `Admin` → `"/admin"`, `Standard && isTeamLead` → `"/team-lead"`, else `"/member"`). **Never** return `"/login"` for an authenticated user, and never emit `<Navigate to={location.pathname} replace />`.
5. **`ChangePasswordPage` after `204`:** refetch `/me`; on success navigate to `safeDefaultRoute(updatedUser)`. If `/me` refetch fails, show an inline error banner with a `"Retry"` button and a `"Sign in"` link to `/login` (do not redirect blindly).

| Route | Allowed | Component Tree |
|---|---|---|
| `/login` | Unauthenticated | `LoginPage` |
| `/forgot-password` | Unauthenticated, `useCurrentUser()` `isPending`/`isError`, or `mustChangePassword` | `ForgotPasswordPage` |
| `/change-password` | Authenticated with `mustChangePassword === true` | `ChangePasswordPage` |
| `/super-admin` | `SuperAdmin` | `DashboardLayout` + `AdminManagementPage` |
| `/admin` | `Admin` | `DashboardLayout` + `TeamManagementPage` |
| `/teams` | `Admin`, `SuperAdmin` | `DashboardLayout` + `TeamManagementPage` (`SuperAdmin` Admin filter defaults to All Admins) |
| `/team-lead` | `Standard` with `isTeamLead === true` | `DashboardLayout` + inline `StandardWorkspace` (in `App.tsx`) |
| `/member` | `Standard` with `isTeamLead === false` | `DashboardLayout` + inline `StandardWorkspace` (in `App.tsx`) |
| `/` or `*` | Any | Redirect: unauth → `/login`, `mustChangePassword` → `/change-password`, else `safeDefaultRoute(user)` |

- **Exact Component Reuse:**
  - `DashboardLayout`: shared by all 5 authenticated routes (`/super-admin`, `/admin`, `/teams`, `/team-lead`, `/member`).
  - `TeamManagementPage`: shared by `/admin` and `/teams`.
  - Inline `StandardWorkspace` (in `App.tsx`): shared by `/team-lead` and `/member`.
  - `ResetPasswordModal`, `TempPasswordField`, `CredentialsCard`: shared by `AdminManagementPage` and `TeamManagementPage`.
- **`DashboardLayout` Nav Links per Role:**
  - `SuperAdmin`: `"Admins"` (`/super-admin`), `"Teams & Users"` (`/teams`).
  - `Admin`: `"Teams & Users"` (`/admin`; `/teams` remains an alias routing to the same view).
  - `Standard` (`TeamLead` / `Member`): `"Workspace"` (`user.defaultRoute`).
- **`useCurrentUser.staleTime` (`60_000`):** role promotion/demotion updates the frontend route on the next `/me` refetch or reload; backend authorization policies enforce immediately.

#### Canonical TanStack Query Keys & Invalidation Matrix
| Hook | Query Key | Endpoint |
|---|---|---|
| `useAdmins` | `["admins"]` | `GET /api/super-admin/admins` |
| `useTeams(adminId?)` | `["teams", adminId ?? "all"]` | `GET /api/teams` (`?adminId=` when set) |
| `useTeamMembers(teamId)` | `["team-members", teamId]` | `GET /api/teams/{teamId}/members` |
| `useUsers(adminId?)` | `["users", adminId ?? "all"]` | `GET /api/users` (`?adminId=` when set) |

| Mutation | Invalidates |
|---|---|
| `createAdmin` | `["admins"]` |
| `reassignTeam` | `["teams"]`, `["admins"]`, `["team-members", teamId]`, `["users"]` |
| `createTeam` | `["teams"]`, `["admins"]` |
| `createUser` | `["users"]`, `["admins"]` |
| `adminResetPassword` | `["users"]`, `["admins"]` (no secret stored in cache) |
| `upsertTeamMember` | `["team-members", teamId]`, `["teams"]`, `["users"]` |
| `removeTeamMember` | `["team-members", teamId]`, `["teams"]`, `["users"]` |

#### UI Behaviors, Modal Contracts & States
- **All pages/panels:** render explicit loading text/skeleton, `ProblemDetails` error alert (with Retry for queries), and descriptive empty state.
- **`TeamManagementPage` layout:** Top Admin filter `<Select>` for `SuperAdmin` (defaults to `"All Admins"`; hidden for `Admin`). Two tabs: **"Teams & Members"** (split pane: `TeamsPanel` left, auto-selecting first team when present; `MembersPanel` right) and **"Users"** (`UsersDirectoryPanel` showing active + inactive `Standard` users, including 0-team users).
- **`MembersPanel`:** Keep the `"TeamLead"` option **enabled** in the role `<Select>` even when a team already has a Lead so users can hit and observe the server `409 Conflict` message directly (inline role `<Select>` and remove confirmation `<Dialog>`).
- **`AddMemberModal`:** Filters candidates client-side from `useUsers(selectedTeam.adminId)` to `isActive && role === "Standard" && adminId === selectedTeam.adminId` excluding existing member IDs.
- **`ReassignTeamModal`:** Opened from each Admin row in `AdminManagementPage` (`sourceAdminId` pre-filtered in `useTeams(sourceAdminId)`). Target Admin `<Select>` lists active Admins excluding `sourceTeam.adminId` (API `400`/`409`/`422` `ProblemDetails` errors render inline in the modal; tests verify `400`/`422` via mocked server responses).
- **`ResetPasswordModal`:** Disabled on inactive user rows with tooltip `"Inactive user"`. On `204`, transitions in-place to display `CredentialsCard` (`{ email, password }`) until the user closes the modal (clearing state on close).
- **`TempPasswordField` & `CredentialsCard`:** `TempPasswordField` uses `type="password"` with a Show/Hide visibility toggle + `"Generate"` button (server `PasswordRules` errors render inline). `CredentialsCard` keeps `{ email, password }` in React state only, clears on close, and wraps `navigator.clipboard.writeText` in `try/catch` displaying `"Copy failed — select and copy manually."` if rejected.
- **`StandardWorkspace` (inline in `App.tsx`):** Shows role badge, joined teams from `GET /api/teams` (`name`, `leadEmail`, `memberCount`), empty state (`"You are not assigned to any team yet."`), loading/error states, and `"Task boards arrive in Phase 3."` note.

#### Temporary Password Utility (`src/TMS.Web/src/lib/generatePassword.ts`)
- Character pools:
  - Uppercase: `ABCDEFGHIJKLMNOPQRSTUVWXYZ`
  - Lowercase: `abcdefghijklmnopqrstuvwxyz`
  - Digits: `0123456789`
  - Combined pool (remaining 13 chars): uppercase + lowercase + digits (`62` alphanumeric ASCII chars — always passes `PasswordRules.IsValid` and avoids shell/clipboard quoting surprises).
- Uses `crypto.getRandomValues(new Uint32Array(16))`, picks ≥1 char from each class, fills 13 from combined pool, and shuffles with CSPRNG Fisher-Yates.

#### Component Structure (~150-line ceiling; 23 component/hook + 1 helper = 24 new `src` files, + 6 new test files = 30 total)
- `src/components/ui/`: `button.tsx`, `badge.tsx`, `dialog.tsx`, `input.tsx`, `select.tsx`, `table.tsx` (plain relative imports, `Record<Variant, string>` maps, native HTML `<label>`, no `@radix-ui/react-label`).
- `src/components/`: `DashboardLayout.tsx`, `CredentialsCard.tsx`, `TempPasswordField.tsx`, `ResetPasswordModal.tsx`.
- `src/features/super-admin/`: `useAdmins.ts`, `AdminManagementPage.tsx`, `CreateAdminModal.tsx`, `ReassignTeamModal.tsx`.
- `src/features/teams/`: `useTeams.ts`, `useUsers.ts`, `TeamManagementPage.tsx`, `TeamsPanel.tsx`, `MembersPanel.tsx`, `UsersDirectoryPanel.tsx`, `CreateTeamModal.tsx`, `CreateUserModal.tsx`, `AddMemberModal.tsx`.

---

## 3. File-by-File Inventory

### Backend (`src/TMS.Api/`)
| Action | Path | Purpose |
|---|---|---|
| Add | `src/TMS.Api/Common/Auth/Policies.cs` | `SuperAdminOnly` & `AdminOrSuperAdmin` constants |
| Add | `src/TMS.Api/Common/Auth/UserRouteHelper.cs` | `IsTeamLeadAsync` & `ResolveDefaultRoute` |
| Modify | `src/TMS.Api/Common/Auth/AuthClaims.cs` | Add `CreatePrincipal(Guid, string, SystemRole, Guid?, Guid)` overload |
| Modify | `src/TMS.Api/Common/Errors/GlobalExceptionHandler.cs` | Walk from `exception` for direct `SqlException` (`2601`/`2627`) + SQL `1205` → `409` |
| Modify | `src/TMS.Api/DTOs/Auth/UserDto.cs` | Add `required IsTeamLead` & `required DefaultRoute` |
| Modify | `src/TMS.Api/Features/Auth/AuthSessionResult.cs` | Decouple claim fields from optional `UserDto? User` |
| Modify | `src/TMS.Api/Features/Auth/{LoginHandler.cs,GetMeHandler.cs,ChangePasswordHandler.cs,AuthController.cs}` | Populate `IsTeamLead`/`DefaultRoute` on `login`/`me`; intermediate projection in `GetMeHandler`; reorder `ChangePasswordHandler` to `PasswordResetOtps -> Users` (`!= 1` keeps `401` + `Evict`); null guard + raw claim sign-in in `AuthController` |
| Add | `src/TMS.Api/DTOs/SuperAdmin/{AdminDto.cs,CreateAdminRequest.cs,ReassignTeamRequest.cs,ReassignTeamResultDto.cs}` | Super Admin DTOs (`Guid? TargetAdminId`) |
| Add | `src/TMS.Api/DTOs/Users/{ManagedUserDto.cs,CreateUserRequest.cs,AdminResetPasswordRequest.cs}` | Users DTOs |
| Add | `src/TMS.Api/DTOs/Teams/{TeamDto.cs,CreateTeamRequest.cs,TeamMemberDto.cs,UpsertTeamMemberRequest.cs}` | Teams DTOs (`TeamRole? Role`) |
| Add | `src/TMS.Api/Features/SuperAdmin/{SuperAdminController.cs,GetAdminsHandler.cs,CreateAdminHandler.cs,ReassignOrphanedTeamHandler.cs}` | Super Admin vertical slices |
| Add | `src/TMS.Api/Features/Users/{UsersController.cs,GetUsersHandler.cs,CreateUserHandler.cs,AdminResetPasswordHandler.cs}` | Users vertical slices |
| Add | `src/TMS.Api/Features/Teams/{TeamsController.cs,GetTeamsHandler.cs,CreateTeamHandler.cs,GetTeamMembersHandler.cs,UpsertTeamMemberHandler.cs,RemoveTeamMemberHandler.cs}` | Teams vertical slices |
| Modify | `src/TMS.Api/Program.cs` | Register policies, 11 scoped handlers, `allowIntegerValues: false` |

### Tests (`tests/TMS.Api.Tests/`)
| Action | Path | Purpose |
|---|---|---|
| Modify | `tests/TMS.Api.Tests/AuthIntegrationTests.cs` | Itemized updates listed in §1.2 |
| Modify | `tests/TMS.Api.Tests/AntiforgeryFilterTests.cs` | Unit tests for direct `SqlException` (`2601`/`2627`) and SQL `1205` → `409` |
| Add | `tests/TMS.Api.Tests/GovernanceIntegrationTests.cs` | Full Phase 2 xUnit suite covering every `G2` assertion (incl. `{}`, `1`, `"1"` enum/required `400` tests) |

### Frontend (`src/TMS.Web/`)
| Action | Path | Purpose |
|---|---|---|
| Modify | `src/TMS.Web/package.json`, `package-lock.json` | Add `@radix-ui/react-dialog` and `@radix-ui/react-select` |
| Add | `src/TMS.Web/src/lib/generatePassword.ts` | CSPRNG 16-char alphanumeric password generator |
| Add | `src/TMS.Web/src/components/ui/{button,badge,dialog,input,select,table}.tsx` | Brand-Kit-styled `shadcn/ui` primitives |
| Add | `src/TMS.Web/src/components/{DashboardLayout,CredentialsCard,TempPasswordField,ResetPasswordModal}.tsx` | Shared reusable dashboard components |
| Add | `src/TMS.Web/src/features/super-admin/{useAdmins.ts,AdminManagementPage.tsx,CreateAdminModal.tsx,ReassignTeamModal.tsx}` | Super Admin screens |
| Add | `src/TMS.Web/src/features/teams/{useTeams.ts,useUsers.ts,TeamManagementPage.tsx,TeamsPanel.tsx,MembersPanel.tsx,UsersDirectoryPanel.tsx,CreateTeamModal.tsx,CreateUserModal.tsx,AddMemberModal.tsx}` | Teams & Users screens |
| Modify | `src/TMS.Web/src/types/api.ts` | Add `isTeamLead`/`defaultRoute` & Phase 2 DTOs |
| Modify | `src/TMS.Web/src/features/auth/{AuthGuard.tsx,LoginPage.tsx,ChangePasswordPage.tsx}` | Safe role-based route matrix & `/me` refetch error fallback |
| Modify | `src/TMS.Web/src/App.tsx` | Delete `HomeShell`; wire 5 role routes + inline `StandardWorkspace` |
| Modify | `src/TMS.Web/src/__tests__/setup.ts` | Add jsdom polyfills for `@radix-ui/react-select` |
| Modify | `src/TMS.Web/src/__tests__/features/auth/{AuthGuard,LoginPage,ChangePasswordPage,ForgotPasswordPage,HomeShellLogout}.test.tsx` | Update `UserDto` fixtures, role-route entries, MSW `GET /api/super-admin/admins` & `"Workspace Ready"` in `HomeShellLogout.test.tsx` |
| Add | `src/TMS.Web/src/__tests__/lib/generatePassword.test.ts` | Unit tests for length, ASCII classes, and randomness |
| Add | `src/TMS.Web/src/__tests__/features/super-admin/{useAdmins.test.ts,AdminManagementPage.test.tsx}` | Hook & page MSW tests |
| Add | `src/TMS.Web/src/__tests__/features/teams/{useTeams.test.ts,useUsers.test.ts,TeamManagementPage.test.tsx}` | Hook & page MSW tests |

### Docs (`OWNS`)
| Action | Path | Purpose |
|---|---|---|
| Modify | `Documents/project_rules.md` | Add reusable components rule ("do not recreate a dashboard per role"); sync §1 folder layout (`AdminResetPasswordHandler.cs`, `GetTeamMembersHandler.cs`, `UserRouteHelper.cs`, shared UI paths); update §3.4 (direct `SqlException` + SQL `1205` deadlock → `409`) |
| Modify | `Documents/feature_specifications.md` | Update §1 (`isTeamLead`/`defaultRoute` + line 14 replacing *"Main Dashboard"*), §3 (line 74 replacing *"lands on /"* + role routes replacing *"Must NOT build separate landing dashboards per role"*), and §6 (`GET /api/teams/{teamId}/members` + line 172 aligning `404` vs `422`) |
| Modify | `Documents/architecture_decisions_and_folder_structure.md` | Update §4.1 (`Users/AdminResetPasswordHandler.cs`, `GetTeamMembersHandler.cs`, `UserRouteHelper.cs`, frontend paths), §5.3 (`UserDto.{isTeamLead, defaultRoute}`), and §5.5 (`GET /api/teams/{teamId}/members`) |

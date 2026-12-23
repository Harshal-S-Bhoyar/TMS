# Feature Specifications (`feature.md`)

This document defines every locked feature of the **Multi-Team Task Management System**. Each feature includes its exact allowed roles, happy path, business rules, edge/error cases, explicit non-goals (**Must NOT do**), and testable acceptance criteria.

## 1. Login & Session Management

* **Purpose:** Authenticate users via email and password into an HttpOnly cookie session (`All active roles: Super Admin, Admin, Standard [Team Lead / Member]`).
* **Happy path:**
  1. Client fetches `GET /api/auth/antiforgery` and stores the returned `requestToken` (`{ "token": "..." }`).
  2. User submits `email` and `password` to `POST /api/auth/login`.
  3. Backend queries `Users` directly (no `.IgnoreQueryFilters()` needed — `User` has no Named Query Filter) by normalized email and verifies password via `PasswordHasher<User>`.
  4. Backend issues an `HttpOnly`, `Secure`, `SameSite=Lax` auth cookie containing `ClaimTypes.NameIdentifier` (`sub`), `ClaimTypes.Email`, `ClaimTypes.Role`, `"admin_id"`, and `"security_stamp"`.
  5. Response returns `200 OK` with `{ id, email, role, adminId, mustChangePassword, isTeamLead, defaultRoute }`. Frontend **clears the cached CSRF token and calls `refreshCsrfToken()`** (ASP.NET Core binds CSRF tokens to user identity; a pre-login token fails `400` post-login).
  6. If `mustChangePassword == true`, frontend redirects to **Change Password**; otherwise, redirects to the user's `defaultRoute` (`/super-admin`, `/admin`, `/team-lead`, or `/member`) and opens SignalR `/hubs/tasks`.
* **Business rules:**
  * `Users.IsActive` must be `true`.
  * Every subsequent HTTP request validates `security_stamp` in `OnValidatePrincipal` against `IMemoryCache` (fallback to SQL Server).
  * `POST /api/auth/logout` clears the auth cookie (`204 No Content`), and frontend clears the cached CSRF token (`refreshCsrfToken()`) and closes the SignalR connection.
* **Edge/error cases:**
  * Wrong email or password → `401 Unauthorized` (generic message; never reveal which field failed).
  * Deactivated user (`IsActive == false`) → `401 Unauthorized`.
  * Missing/invalid `X-CSRF-TOKEN` on logout → `400 Bad Request`.
  * Expired or revoked `SecurityStamp` → `401 Unauthorized` + redirect to Login.
* **Must NOT do:**
  * Must NOT store tokens or user secrets in `localStorage` or `sessionStorage`.
  * Must NOT implement self-service registration, OAuth/SSO, or custom password hashing/salting.
* **Acceptance criteria:**
  * [ ] Valid active user receives HttpOnly cookie and `200 OK`.
  * [ ] Invalid credentials or inactive user receive `401 Unauthorized`.
  * [ ] Rotating `SecurityStamp` in DB immediately rejects the user's next HTTP request with `401`.

## 2. Forgot Password (Brevo Email OTP) & Forced First-Login Password Change

* **Purpose:** Support self-service password recovery via **Brevo Email OTP** verification (`All active users`, unauthenticated), keep manual reset (`Super Admin, Admin`), and force temporary passwords to be replaced on first login (`Change Password: All authenticated users`).
* **Happy path:**
  1. **Forgot Password — Step 1 (Request OTP):** User clicks `"Forgot password?"` on Login → navigates to `/forgot-password`, enters email, and calls `POST /api/auth/forgot-password`. Backend always returns generic `200 OK` (zero email enumeration), enforces a 60s per-user cooldown, invalidates prior unused OTPs, stores a PBKDF2-hashed 6-digit CSPRNG OTP (`10`-minute expiry) in `PasswordResetOtps`, and emails it via Brevo HTTP API (`POST https://api.brevo.com/v3/smtp/email`) using `Brevo:ApiKey` from backend `dotnet user-secrets` / env vars.
  2. **Forgot Password — Step 2 (Verify OTP):** User enters the 6-digit code → `POST /api/auth/verify-reset-otp`. Backend verifies the OTP hash (max `5` failed attempts before invalidation), stores a SHA-256-hashed 32-byte CSPRNG `resetToken` (`5`-minute expiry), and returns `200 { resetToken }`.
  3. **Forgot Password — Step 3 (Reset Password):** User enters New Password + Confirm New Password → `POST /api/auth/reset-password` with `{ email, resetToken, newPassword }`. Backend validates `resetToken` (fixed-time compare) and password rules (`400`), updates `PasswordHash`, sets `MustChangePassword = false`, rotates `SecurityStamp`, marks `UsedAt`, evicts `IMemoryCache`, and returns `204 No Content`. Frontend redirects to `/login`.
  4. **Admin/Super Admin Reset (Manual Fallback):** Authorized authority calls `POST /api/users/{userId}/reset-password` with `{ newPassword }`. Backend hashes `newPassword`, sets `MustChangePassword = true`, rotates `SecurityStamp`, evicts cache, aborts active SignalR connections, and returns `204 No Content`.
  5. **Forced Change:** User logs in with temporary credentials → UI locks navigation to the **Change Password** screen. User submits `{ currentPassword, newPassword }` to `POST /api/auth/change-password`. Backend verifies `currentPassword`, hashes `newPassword`, sets `MustChangePassword = false`, rotates `SecurityStamp`, updates cache, **re-issues the auth cookie via `HttpContext.SignInAsync(...)`**, and returns `204 No Content`.
* **Business rules:**
  * New password must be 8–128 chars with ≥1 ASCII uppercase, ≥1 ASCII lowercase, and ≥1 ASCII digit (and differ from `currentPassword` on `change-password`).
  * **Backend Guard:** While `MustChangePassword == true`, `MustChangePasswordFilter` blocks **every** endpoint with `403 Forbidden` (`PASSWORD_CHANGE_REQUIRED`) **except** `GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout`, and anonymous auth endpoints (`antiforgery`, `login`, `forgot-password`, `verify-reset-otp`, `reset-password`), and `TaskHub.OnConnectedAsync` rejects SignalR connections.
  * **Rate Limiting:** Built-in ASP.NET Core `AddRateLimiter()` protects the 3 forgot-password endpoints (`429 Too Many Requests`).
  * **Admin** can only manually reset passwords for users in their own scope; **Super Admin** can reset any user or Admin.
* **Edge/error cases:**
  * Unknown or inactive email on `forgot-password` → identical generic `200 OK` (no email sent, no enumeration).
  * Wrong, expired, used, or locked-out (≥5 attempts) OTP → `400 Bad Request`.
  * Invalid, expired, or reused `resetToken` → `400 Bad Request`.
  * Incorrect `currentPassword` on `change-password` → `400 Bad Request`.
  * `newPassword` equals `currentPassword` on `change-password` → `422 Unprocessable Entity`.
  * User with `MustChangePassword == true` calls `/api/teams` or connects to `/hubs/tasks` via DevTools/Postman → `403 Forbidden` (`PASSWORD_CHANGE_REQUIRED`).
  * **Admin** attempting to reset a user in another Admin's scope → `404 Not Found`.
* **Must NOT do:**
  * Must NOT allow unauthenticated password reset by email alone (without OTP verification).
  * Must NOT store plaintext OTPs, plaintext reset tokens, or Brevo API keys in the DB, repo, logs, or frontend `.env*`.
  * Must NOT rely solely on frontend redirects to enforce `MustChangePassword`.
  * Must NOT rotate `SecurityStamp` in `change-password` without re-issuing the auth cookie via `SignInAsync`.
* **Acceptance criteria:**
  * [ ] `forgot-password` returns identical generic `200` for existing/unknown/inactive emails and emails a 6-digit OTP only for active users via Brevo.
  * [ ] 5 failed OTP attempts invalidate the OTP; valid OTP + matching compliant password resets the account (`204`), clears `MustChangePassword`, and revokes old cookies (`401`).
  * [ ] Resetting a user's password via Admin immediately disconnects their active SignalR session and invalidates old cookies.
  * [ ] Direct API calls to `/api/teams` or SignalR connections while `MustChangePassword == true` are rejected server-side (`403 PASSWORD_CHANGE_REQUIRED`).
  * [ ] After changing password, `MustChangePassword` is `false`, the user remains logged in with a refreshed cookie, and dashboard + SignalR access succeeds.

## 3. Main Dashboard (Unified Task Hub)

* **Purpose:** Provide a single real-time task workspace with role-adaptive navigation, status counters, filtering, and live sync (`All active roles: Super Admin, Admin, Team Lead, Member`).
* **Happy path:**
  1. Authenticated user lands on their `defaultRoute` (`/super-admin`, `/admin`, `/team-lead`, or `/member`; `/teams` is shared by `Admin` and `SuperAdmin`, and `/teams/:teamId/tasks` is shared by all roles) rendered inside one shared `DashboardLayout` + `SidebarNav` and fetches `GET /api/teams` + `GET /api/teams/{teamId}/tasks`.
  2. UI renders whole-team non-deleted `statusCounts` summary counters (`To Do`, `In Progress`, `Done`), filter bar (`Search`, `Status`, `Priority`, `Assignee`, `"My Tasks"` toggle), and TanStack Table v9 with a `Last Status Change` column.
  3. Role-based sidebar displays:
     * **Member / Team Lead:** Joined **Teams** + `"My Tasks"` toggle.
     * **Admin:** Owned **Teams** + `Users`, `Teams`, and `Trash` navigation.
     * **Super Admin:** All **Teams** + **Admin** filter + `Admins`, `Users`, `Teams`, and `Trash` navigation.
  4. SignalR `/hubs/tasks` connects automatically; server joins the connection to authorized `team-{teamId}` groups.
  5. Incoming `TaskCreated`, `TaskUpdated`, and `TaskDeleted` events patch the TanStack Query cache in-place without resetting active filters or open dropdowns.
* **Business rules:**
  * All participants of a **Team** see every non-deleted **Task** in that **Team**.
  * **Admin** sees all **Teams**/**Tasks** in their scope; **Super Admin** sees all **Teams**/**Tasks** system-wide.
  * `+ New Task`, `Edit`, and `Delete` controls render only for **Team Lead** (in led team), **Admin**, and **Super Admin**.
  * Inline **Status** dropdown is enabled **only** on rows where `task.assigneeId === currentUser.id`.
* **Edge/error cases:**
  * User belongs to 0 **Teams** → clean empty state (*"You have not been assigned to any team yet."*).
  * Filter returns 0 rows → empty table state with *"Clear filters"* button.
  * SignalR disconnects → top bar shows `○ Reconnecting` badge and refetches active query on reconnect.
* **Must NOT do:**
  * Must compose role routes from shared reusable components (`DashboardLayout`, `SidebarNav`, `TeamManagementPage`, `TaskTablePage`, `ResetPasswordModal`) rather than duplicating dashboards per role.
  * Must NOT trigger full-page spinners or full table refetches on every SignalR event.
  * Must NOT build a drag-and-drop Kanban board.
* **Acceptance criteria:**
  * [ ] Member sees all Team tasks but cannot see Edit/Delete buttons and can only change Status on own assigned tasks.
  * [ ] Live updates from another user appear in the table without clearing the user's active search/filter inputs.
  * [ ] Super Admin can filter teams and tasks by Admin.

## 4. Admin Creation

* **Purpose:** Provision new isolated **Admin** accounts (`Super Admin only`).
* **Happy path:**
  1. **Super Admin** submits `{ email, password }` to `POST /api/super-admin/admins`.
  2. Backend validates email uniqueness (no `.IgnoreQueryFilters()` needed — `User` has no Named Query Filter), hashes temporary password, creates `User` with `Role = SystemRole.Admin`, `AdminId = null`, `IsActive = true`, `MustChangePassword = true`.
  3. Returns `201 Created` with `{ id, email, isActive }`.
  4. **Super Admin** shares temporary credentials manually with the new **Admin**.
* **Business rules:**
  * Enforced by `SuperAdminOnly` policy.
  * Email must be globally unique (`UX_Users_Email`).
* **Edge/error cases:**
  * Non-SuperAdmin caller → `403 Forbidden`.
  * Duplicate email → `409 Conflict`.
  * Invalid email format or weak password → `400 Bad Request`.
* **Must NOT do:**
  * Must NOT allow an **Admin** to create another **Admin**.
  * Must NOT auto-create default teams for a new **Admin**.
* **Acceptance criteria:**
  * [ ] Super Admin creates an Admin with `AdminId == null` and `MustChangePassword == true`.
  * [ ] Admin or Standard user calling the endpoint receives `403 Forbidden`.

## 5. User Creation (Members & Future Team Leads)

* **Purpose:** Create `Standard` user accounts scoped to an **Admin** (`Admin` for own scope; `Super Admin` for any active Admin).
* **Happy path:**
  1. **Admin** submits `{ email, password }` (or **Super Admin** submits `{ email, password, adminId }`) to `POST /api/users`.
  2. Backend determines target `AdminId`: auto-stamped from cookie for **Admin**; validated from request body for **Super Admin**.
  3. Backend creates `User` with `Role = SystemRole.Standard`, `AdminId = targetAdminId`, `IsActive = true`, `MustChangePassword = true`.
  4. Returns `201 Created` with `{ id, email, adminId, isActive }`.
* **Business rules:**
  * Enforced by `AdminOrSuperAdmin` policy.
  * **Super Admin** MUST pass an active `Admin`'s `adminId`; **Admin**'s payload `adminId` is always ignored and overwritten from session.
  * New users start with 0 team memberships; **Member** or **Team Lead** roles are assigned per **Team** in `TeamMemberships`.
* **Edge/error cases:**
  * **Super Admin** omits `adminId` → `400 Bad Request`.
  * **Super Admin** passes inactive or non-Admin `adminId` → `422 Unprocessable Entity`.
  * Duplicate email → `409 Conflict`.
* **Must NOT do:**
  * Must NOT create `TeamLead` as a global `SystemRole` on `Users`.
  * Must NOT trust client-supplied `adminId` when caller is an **Admin**.
* **Acceptance criteria:**
  * [ ] Admin-created user is automatically stamped with the Admin's `Id` and `MustChangePassword == true`.
  * [ ] Super Admin omitting `adminId` receives `400 Bad Request`.

## 6. Team Creation & Lead / Member Assignment

* **Purpose:** Create **Teams** under an **Admin** and manage per-team **Member** and **Team Lead** (`0..1`) memberships (`Admin` for own scope; `Super Admin` for any Admin).
* **Happy path:**
  1. **Create Team:** Caller sends `POST /api/teams` with `{ name }` (**Admin**) or `{ name, adminId }` (**Super Admin**). Backend creates `Team` with generated `Guid.CreateVersion7()` and returns `201 Created`.
  2. **Assign Member / Team Lead:** Caller sends `PUT /api/teams/{teamId}/members/{userId}` with `{ role: "Member" | "TeamLead" }`. Roster is loaded via `GET /api/teams/{teamId}/members` (`AdminOrSuperAdmin`, ordered `TeamLead` first then `Email`).
  3. Backend verifies `user` is active and belongs to the same `AdminId` as `team`, upserts `TeamMembership`, and returns `200 OK`.
  4. **Remove Member:** Caller sends `DELETE /api/teams/{teamId}/members/{userId}`. Inside one transaction, backend deletes the `TeamMembership` row **and** unassigns any open tasks (`Status != Done`, `DeletedAt == null`) in `{teamId}` where `AssigneeId == userId` (keeping `Done` history), broadcasts `TaskUpdated` for affected tasks, and returns `204 No Content`.
* **Business rules:**
  * Team `Name` is unique per `AdminId` (`UX_Teams_AdminId_Name`).
  * Database filtered unique index `UX_TeamMemberships_OneLeadPerTeam` (`WHERE [Role] = 'TeamLead'`) enforces max 1 **Team Lead** per **Team**.
  * A **User** can belong to multiple **Teams** with different roles (e.g., **Team Lead** in Team A, **Member** in Team B).
* **Edge/error cases:**
  * Assigning a 2nd **Team Lead** to a **Team** that already has one → `409 Conflict` (must demote/remove existing lead first).
  * Adding a user from another **Admin**'s scope returns `404 Not Found` (cross-Admin isolation). Adding an inactive user returns `422 Unprocessable Entity`. Adding a non-`Standard` user returns `404 Not Found` for `Admin` and `422 Unprocessable Entity` for `SuperAdmin`.
  * Duplicate team name under same Admin → `409 Conflict`.
* **Must NOT do:**
  * Must NOT drop `Team.AdminId` or store the owning **Admin** inside `TeamMemberships`.
  * Must NOT require a **Team Lead** at team creation time (0..1 lead is valid).
  * Must NOT leave an ex-member assigned to open tasks after removing them from the Team.
* **Acceptance criteria:**
  * [ ] Team creation succeeds with 0 initial members.
  * [ ] Attempting to assign a second Team Lead to the same Team returns `409 Conflict`.
  * [ ] Removing a user from a Team unassigns their `ToDo`/`InProgress` tasks in that Team while preserving `Done` tasks.

## 7. Task Creation & Assignment

* **Purpose:** Create a **Task** inside a **Team** and optionally assign it to an eligible user (`Team Lead` in led team, `Admin` in own scope, `Super Admin` system-wide).
* **Happy path:**
  1. Caller submits `{ title, description, priority, assigneeId, dueDate }` to `POST /api/teams/{teamId}/tasks`.
  2. Backend validates `TeamLeadOrHigher` policy for `{teamId}`.
  3. If `assigneeId` is provided, backend verifies the user is active and in the **Valid Assignee Pool**.
  4. Backend inserts `TaskItem` with `Status = WorkStatus.ToDo`, `AdminId = team.AdminId`, `CreatedById = currentUserId`.
  5. Backend broadcasts `TaskCreated(dto)` to SignalR group `team-{teamId}` and returns `201 Created` with full `TaskDto` (including Base64 `rowVersion`).
* **Business rules:**
  * **Valid Assignee Pool (Role-Scoped):** Active user in `TeamMemberships` for `{teamId}` (all callers); `Admin` and `SuperAdmin` callers may also assign the Team's active owning `Admin`. `SuperAdmin` users are **never** assignable (`422`) or returned. Loaded for `TeamParticipant` callers via `GET /api/teams/{teamId}/assignees` (`[{ userId, email, roleLabel }]`); `?forFilter=true` includes the active owning `Admin` for all team participants.
  * `Title` is required (max 200 chars); `Description` max 2000 chars.
  * Unassigned tasks (`AssigneeId = null`) are valid; their **Status** cannot be changed until assigned.
* **Edge/error cases:**
  * **Member** calling `POST` → `403 Forbidden`.
  * `assigneeId` belongs to another team, another Admin, or is inactive → `422 Unprocessable Entity`.
  * Missing `title` → `400 Bad Request`.
* **Must NOT do:**
  * Must NOT allow creating a task with an initial `Status` other than `ToDo` (or bypass assignee-only status flow).
  * Must NOT allow assigning tasks to users outside the Valid Assignee Pool.
* **Acceptance criteria:**
  * [ ] Team Lead, Admin, and Super Admin can create tasks in scope; Member receives `403`.
  * [ ] Assigning a task to a user from another team returns `422 Unprocessable Entity`.
  * [ ] Connected team participants receive `TaskCreated` in real time.

## 8. Task Details Update

* **Purpose:** Edit a **Task**'s metadata (`title`, `description`, `priority`, `dueDate`, `assigneeId`) with optimistic concurrency (`Team Lead` in led team, `Admin` in own scope, `Super Admin` system-wide).
* **Happy path:**
  1. Caller sends `PUT /api/teams/{teamId}/tasks/{taskId}` with `{ title, description, priority, assigneeId, dueDate, rowVersion }`.
  2. Backend validates `TeamLeadOrHigher`, validates `assigneeId` against the Valid Assignee Pool, and checks `RowVersion`.
  3. Backend updates fields + `UpdatedAt = UtcNow`, saves to SQL Server, broadcasts `TaskUpdated(dto)` to `team-{teamId}`, and returns `200 OK` with the new `rowVersion`.
* **Business rules:**
  * `PUT` **never** updates `Status`; status mutations go strictly through `PATCH /status`.
  * Optimistic concurrency (`RowVersion`) is mandatory on every `PUT`.
* **Edge/error cases:**
  * Stale `rowVersion` → `409 Conflict` (`DbUpdateConcurrencyException`).
  * Task soft-deleted or in another Admin's scope → `404 Not Found`.
  * **Member** calling `PUT` → `403 Forbidden`.
* **Must NOT do:**
  * Must NOT accept or mutate `status` inside `PUT /tasks/{taskId}`.
  * Must NOT silently overwrite concurrent edits when `rowVersion` is stale.
* **Acceptance criteria:**
  * [ ] Concurrent `PUT` with an outdated `rowVersion` returns `409 Conflict`.
  * [ ] Passing a `status` field in the `PUT` payload does not change the task's status.

## 9. Task Status Update (Optimistic UI + Live Sync)

* **Purpose:** Transition a **Task**'s **Status** (`ToDo`, `InProgress`, `Done`) with instant UI feedback and real-time broadcast (`Strict Assignee-Only: Task.AssigneeId == CurrentUserId across all roles`).
* **Happy path:**
  1. Assigned user selects a new **Status** in the table dropdown.
  2. TanStack Query `onMutate` snapshots cache and optimistically updates the row's `status`.
  3. Frontend sends `PATCH /api/teams/{teamId}/tasks/{taskId}/status` with `{ status, rowVersion }`.
  4. Backend validates `TaskAssigneeOnly` (`Task.AssigneeId == CurrentUserId`) and `RowVersion`.
  5. SQL Server updates `Status`, `LastStatusChangedById`, `LastStatusChangedFrom`, `LastStatusChangedAt`, and `UpdatedAt`, returns new `RowVersion` (no-op same-status updates with current `RowVersion` return `200` without modifying `LastStatusChanged*`, `UpdatedAt`, or `RowVersion`).
  6. Backend broadcasts `TaskUpdated(dto)` to `team-{teamId}` and returns `200 OK`.
* **Business rules:**
  * **Strict Assignee-Only:** Even a **Team Lead**, **Admin**, or **Super Admin** receives `403 Forbidden` if they are not `Task.AssigneeId`.
  * Unassigned tasks (`AssigneeId == null`) cannot have their status updated (`403 Forbidden`).
* **Edge/error cases:**
  * Non-assignee calls `PATCH /status` → `403 Forbidden` + frontend rolls back optimistic update + shows toast.
  * Stale `rowVersion` → `409 Conflict` + frontend rolls back + shows *"Task was modified by another user"* toast.
  * Invalid enum value for `status` → `400 Bad Request`.
* **Must NOT do:**
  * Must NOT allow role-based override of `TaskAssigneeOnly` without first reassigning the task.
  * Must NOT leave the UI in an inconsistent state on network/server failure.
* **Acceptance criteria:**
  * [ ] Assigned user updates status and sees instant UI change; other online team members see the update live.
  * [ ] Team Lead/Admin attempting to call `PATCH /status` on a task assigned to Bob receives `403 Forbidden`.
  * [ ] Simulated `409 Conflict` cleanly reverts the dropdown to its previous status.

## 10. Task Reassignment (Absent Assignee Override)

* **Purpose:** Reassign a **Task** to another eligible user (or self) when the current assignee is absent so work is not blocked (`Team Lead` in led team, `Admin` in own scope, `Super Admin` system-wide).
* **Happy path:**
  1. Bob (**Member**) is absent; **Team Lead**, **Admin**, or **Super Admin** opens Bob's task (or clicks Reassign) and selects a new assignee (e.g., Carol, or self).
  2. Frontend calls `PUT /api/teams/{teamId}/tasks/{taskId}` with the new `assigneeId` and current `rowVersion`.
  3. Backend validates `TeamLeadOrHigher` and verifies the new `assigneeId` is in the caller's role-scoped **Valid Assignee Pool** (Team roster; `Admin`/`SuperAdmin` may also assign the owning `Admin`; `SuperAdmin` is never assignable).
  4. Backend updates `AssigneeId`, broadcasts `TaskUpdated(dto)` to `team-{teamId}`, and returns `200 OK`.
  5. The new assignee's UI immediately enables the **Status** dropdown for that task.
* **Business rules:**
  * Reassignment does **not** automatically change `Status`; the new assignee changes `Status` via `PATCH /status`.
  * Retaining an unchanged `assigneeId` on `PUT` skips Valid Assignee Pool validation so a `Team Lead` can still edit title, description, priority, or due date on an existing `Admin`-assigned task (while any changed `assigneeId` is validated against the caller's pool).
  * Supports unassigning (`assigneeId: null`).
* **Edge/error cases:**
  * Target user is inactive or outside the Valid Assignee Pool → `422 Unprocessable Entity`.
  * Stale `rowVersion` → `409 Conflict`.
  * **Member** attempting to reassign → `403 Forbidden`.
* **Must NOT do:**
  * Must NOT allow reassigning to a user in another team or another Admin's scope.
  * Must NOT combine reassignment and status mutation into a single bypass endpoint.
* **Acceptance criteria:**
  * [ ] Team Lead, Admin, or Super Admin can reassign an absent Member's task to another Team member or themselves.
  * [ ] Once reassigned, the new assignee can immediately update the task's `Status`.

## 11. Task Soft Deletion

* **Purpose:** Soft-delete active (non-`Done`) **Tasks** so accidental deletions can be recovered while preserving completed history (`Team Lead` in led team, `Admin` in own scope, `Super Admin` system-wide).
* **Happy path:**
  1. Caller clicks Delete and confirms in the UI modal → sends `DELETE /api/teams/{teamId}/tasks/{taskId}`.
  2. Backend validates `TeamLeadOrHigher` and verifies `task.Status != WorkStatus.Done`.
  3. Backend sets `DeletedAt = DateTimeOffset.UtcNow` and `DeletedById = CurrentUserId`.
  4. EF Core 10 `"SoftDelete"` Named Query Filter automatically hides the task from standard queries.
  5. Backend broadcasts `TaskDeleted({ taskId, teamId })` to `team-{teamId}` and returns `204 No Content`.
* **Business rules:**
  * Deleting a task with `Status == Done` is strictly blocked (`409 Conflict`).
  * `Team` and `TaskItem` use the EF Core 10 `"Admin"` Named Query Filter (`x => _currentUser.IsAuthenticated && (_currentUser.Role == SystemRole.SuperAdmin || (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId))`), and `TaskItem` also uses `"SoftDelete"` (`DeletedAt == null`).
  * SQL Server task indexes include `WHERE DeletedAt IS NULL` to keep active table queries fast.
* **Edge/error cases:**
  * Task is already `Done` → `409 Conflict` (*"Completed tasks cannot be deleted."*).
  * Task already soft-deleted or in another Admin's scope → `404 Not Found`.
  * **Member** calling `DELETE` → `403 Forbidden`.
* **Must NOT do:**
  * Must NOT physically `DELETE` rows from the `Tasks` table.
  * Must NOT allow deleting `Done` tasks.
* **Acceptance criteria:**
  * [ ] Deleting a `ToDo` or `InProgress` task sets `DeletedAt`, hides it from `GET /tasks`, and removes it live via SignalR.
  * [ ] Attempting to delete a `Done` task returns `409 Conflict`.

## 12. Task Trash & Restoration

* **Purpose:** Allow privileged recovery of soft-deleted **Tasks** without leaking data across **Admins** (`Admin` for own scope; `Super Admin` system-wide).
* **Happy path:**
  1. **View Trash:** Caller sends `GET /api/teams/{teamId}/tasks/trash`. Backend queries `Tasks.IgnoreQueryFilters(["SoftDelete"])` (keeping `"Admin"` filter active) where `DeletedAt != null`.
  2. **Restore:** Caller sends `POST /api/teams/{teamId}/tasks/{taskId}/restore`.
  3. Backend checks if the task's original `AssigneeId` is still active and still in the **Valid Assignee Pool**; if not, auto-clears `AssigneeId = null`.
  4. Backend sets `DeletedAt = null`, `DeletedById = null`, `UpdatedAt = UtcNow`, saves, broadcasts `TaskCreated(dto)` to `team-{teamId}`, and returns `200 OK`.
* **Business rules:**
  * Enforced by `AdminOrSuperAdmin` policy (**Team Leads** and **Members** cannot view Trash or restore tasks).
  * Admin isolation (`"Admin"` query filter) remains enforced for **Admins**.
* **Edge/error cases:**
  * **Team Lead** or **Member** accessing Trash or Restore → `403 Forbidden`.
  * Task is not deleted or belongs to another Admin → `404 Not Found`.
  * Original assignee was deactivated or removed from team → restored cleanly with `AssigneeId = null`.
* **Must NOT do:**
  * Must NOT call `.IgnoreQueryFilters()` without specifying `["SoftDelete"]` (which would disable Admin isolation).
  * Must NOT restore a task with a ghost/inactive assignee.
* **Acceptance criteria:**
  * [ ] Admin and Super Admin can view Trash and restore deleted tasks; Team Lead receives `403 Forbidden`.
  * [ ] Restoring a task whose original assignee was deactivated automatically clears `AssigneeId` to `null`.
  * [ ] Restored task reappears live in the Team's Task Table via SignalR.

## 13. Orphaned Team Reassignment

* **Purpose:** Transfer ownership of a **Team** (and all its active + soft-deleted **Tasks**) from one **Admin** to another with zero cross-Admin user leaks (`Super Admin only`).
* **Happy path:**
  1. **Super Admin** sends `POST /api/super-admin/teams/{teamId}/reassign` with `{ targetAdminId }`.
  2. Backend validates `targetAdminId` is an active `Admin`.
  3. Inside a single SQL Server transaction, backend:
     * Updates `Teams.AdminId = targetAdminId`.
     * Updates `Tasks.AdminId = targetAdminId` on **both active AND soft-deleted** tasks (via `.IgnoreQueryFilters(["SoftDelete"])`).
     * Deletes **all** `TeamMemberships` rows for `{teamId}` (so zero users from the old Admin remain attached to the Team).
     * Clears `AssigneeId = null` on **all** open tasks (`Status != Done`) in `{teamId}` (preserving `Done` task history).
  4. Returns `200 OK` with `{ teamId, newAdminId, tasksReassigned }`. The new **Admin** staffs the Team fresh.
* **Business rules:**
  * Enforced by `SuperAdminOnly` policy.
  * Updating `Teams.AdminId`, all `Tasks.AdminId` (active + soft-deleted), clearing `TeamMemberships`, and unassigning open tasks must happen atomically in one transaction.
* **Edge/error cases:**
  * `targetAdminId` is inactive or not an `Admin` → `422 Unprocessable Entity`.
  * Team name already exists under target Admin (`UX_Teams_AdminId_Name`) → `409 Conflict`.
  * `teamId` not found → `404 Not Found`.
* **Must NOT do:**
  * Must NOT leave old `TeamMemberships` attached to the transferred Team (cross-Admin leak).
  * Must NOT update `Teams.AdminId` without updating both active and soft-deleted `Tasks.AdminId` in the same transaction.
  * Must NOT leave open tasks assigned to users from the old Admin's scope.
* **Acceptance criteria:**
  * [ ] After reassignment, the old Admin and their users can no longer see the Team, its active Tasks, or its soft-deleted Tasks in Trash, and the new Admin sees all of them.
  * [ ] All `TeamMemberships` for the transferred Team are deleted and all open tasks have `AssigneeId = null` (`Done` tasks retain history).
  * [ ] If any part of the update fails, the transaction rolls back completely.

## 14. User Deactivation (Member, Team Lead, Admin, Super Admin)

* **Purpose:** Safely revoke access for departing users while cleaning up active assignments and preventing orphaned teams or users (`Admin` for own scope users; `Super Admin` for any user or Admin).
* **Happy path:**
  1. Caller sends `PATCH /api/users/{userId}/deactivate` (or `PATCH /api/super-admin/admins/{adminId}/deactivate`).
  2. **If target is a `SuperAdmin`:** Single `SuperAdmin` account is enforced via `UX_Users_SingleSuperAdmin`; deactivation is blocked (`409 Conflict`).
  3. **If target is an `Admin`:** Backend checks if the Admin owns **any `Teams` OR any active `Standard` `Users`**. If either count > 0, abort with `409 Conflict` (*"Reassign all teams and deactivate all active users before deactivating this Admin."*).
  4. **If target is a `Standard` user (Member / Team Lead):** Inside a single transaction:
     * Unassign all open tasks (`Status != Done` and `DeletedAt == null`) where `AssigneeId == userId` (set `AssigneeId = null`). Keep `Done` tasks intact for history.
     * Remove **all** `TeamMemberships` rows for `userId` (frees the `0..1` **Team Lead** slot and keeps team rosters and assignee dropdowns clean).
  5. Set `IsActive = false`, rotate `SecurityStamp = Guid.NewGuid()`, evict/update `IMemoryCache`, and call `ConnectionTracker.AbortUserConnections(userId)` to kill active SignalR sockets.
  6. Broadcast `TaskUpdated` for any unassigned open tasks and return `204 No Content`.
* **Business rules:**
  * Users are **never** hard-deleted (preserves `CreatedById` and `Done` task history).
  * Self-deactivation is blocked (`400 Bad Request` / `409 Conflict` for Super Admin).
  * Standard Users are not transferred between Admins; they are deactivated before their Admin is deactivated.
* **Edge/error cases:**
  * Deactivating an **Admin** who still owns 1+ **Teams** or 1+ active **Standard Users** → `409 Conflict`.
  * Deactivating the single **Super Admin** → `409 Conflict`.
  * Deactivating an already inactive user → `204 No Content` (idempotent).
  * **Admin** attempting to deactivate a user in another Admin's scope or a **Super Admin** → `404 Not Found` / `403 Forbidden`.
* **Must NOT do:**
  * Must NOT hard-delete rows from `Users`.
  * Must NOT clear `AssigneeId` on `Done` tasks.
  * Must NOT leave a deactivated **Member** or **Team Lead** in `TeamMemberships`.
* **Acceptance criteria:**
  * [ ] Deactivating a Member/Team Lead immediately disconnects their SignalR session, rejects their next HTTP request with `401`, removes their `TeamMemberships`, unassigns their `ToDo`/`InProgress` tasks, and preserves their `Done` tasks.
  * [ ] Deactivating a Team Lead immediately allows the Admin to assign a new Team Lead to that Team.
  * [ ] Attempting to deactivate the single Super Admin returns `409 Conflict`.
  * [ ] Attempting to deactivate an Admin who still owns a Team or has active Standard Users returns `409 Conflict`.
  * [ ] Attempting to deactivate the single **Super Admin** returns `409 Conflict`.
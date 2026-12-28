# Task Management System (TMS)

TMS is a full-stack, multi-tenant **Task Management System** built with **ASP.NET Core (.NET 10)**, **EF Core 10 + SQL Server**, **SignalR**, and **React 19 + TypeScript (Vite)**.

Each **Admin** owns an isolated workspace (silo) of teams, users, and tasks. A single **SuperAdmin** governs Admin accounts and can reassign orphaned teams across silos. Within a team, **Standard** users participate as either a **TeamLead** or a **Member**.

---

## Table of Contents

1. [Architecture & Tech Stack](#architecture--tech-stack)
2. [How the Application Works](#how-the-application-works)
3. [User Roles & Complete Lifecycles](#user-roles--complete-lifecycles)
   - [SuperAdmin Lifecycle](#1-superadmin-lifecycle)
   - [Admin Lifecycle](#2-admin-lifecycle)
   - [TeamLead Lifecycle](#3-teamlead-lifecycle)
   - [Member Lifecycle](#4-member-lifecycle)
4. [Feature Explanations](#feature-explanations)
5. [Permission Matrix](#permission-matrix)
6. [API Reference](#api-reference)
7. [Frontend Routes](#frontend-routes)
8. [Database & Security Invariants](#database--security-invariants)
9. [Local Setup & Running](#local-setup--running)
10. [Testing & Verification](#testing--verification)
11. [Development Approach & Key Learnings](#development-approach--key-learnings)

---

## Architecture & Tech Stack

### Tech Stack

| Layer | Technology |
| :--- | :--- |
| **Backend API** | ASP.NET Core (.NET 10 LTS), Vertical Slice Architecture (VSA) |
| **Database** | SQL Server with EF Core 10 (Code-First Migrations, `RowVersion`, Named Query Filters) |
| **Real-Time** | ASP.NET Core SignalR (`/hubs/tasks`) + `@microsoft/signalr` |
| **Email (OTP)** | Brevo transactional email via queued background worker (`OtpEmailWorker`) |
| **Frontend** | React 19, TypeScript, Vite, React Router, TanStack Query v5, TanStack Table |
| **UI Styling** | Tailwind CSS + plain `shadcn/ui` primitives following `Documents/TMS_brand_kit.html` |
| **Testing** | xUnit against local SQL Server (`TMS_Test`) + Vitest / React Testing Library / MSW |

### Monorepo Layout

```text
TMS/
├── src/
│   ├── TMS.Api/                  # ASP.NET Core REST API & SignalR Hub
│   │   ├── Program.cs            # DI registration, middleware, auth, CORS, rate limits
│   │   ├── Common/
│   │   │   ├── Auth/             # CurrentUser, claims, policies, SecurityStamp, PasswordRules, ValidAssigneePool
│   │   │   ├── Data/             # AppDbContext, Entities, Migrations, SuperAdminSeeder
│   │   │   ├── Email/            # IEmailSender, BrevoEmailSender, OtpEmailQueue, OtpEmailWorker
│   │   │   ├── Errors/           # Result<T>, ApiControllerBase, GlobalExceptionHandler, CSRF filter
│   │   │   └── Realtime/         # TaskHub, ConnectionTracker
│   │   ├── DTOs/                 # Request/Response DTOs grouped by feature
│   │   └── Features/             # Thin Controllers + VSA *Handler.cs slices
│   │       ├── Auth/
│   │       ├── SuperAdmin/
│   │       ├── Users/
│   │       ├── Teams/
│   │       └── Tasks/
│   └── TMS.Web/                  # React 19 + TypeScript (Vite) frontend
│       └── src/
│           ├── App.tsx           # Route definitions + RouterBridge
│           ├── types/api.ts      # Plain TypeScript interfaces mirroring backend DTOs
│           ├── lib/              # apiClient.ts, signalr.ts, adminFilter.ts, generatePassword.ts
│           ├── components/       # DashboardLayout, SidebarNav, ConfirmDialog, ResetPasswordModal, ui/
│           ├── features/         # auth/, super-admin/, teams/, tasks/
│           └── __tests__/        # Mirrored Vitest + RTL + MSW tests
├── tests/
│   └── TMS.Api.Tests/            # xUnit integration & verification tests (SQL Server TMS_Test)
├── Documents/                    # Project rules, brand kit, specs, and architecture docs
└── docs/designs/                 # Phase design specifications
```

### High-Level Request & Real-Time Flow

```mermaid
flowchart LR
    Browser["React 19 App (TMS.Web)"]
    API["ASP.NET Core API (TMS.Api)"]
    Hub["SignalR TaskHub (/hubs/tasks)"]
    DB[("SQL Server (EF Core 10)")]
    Worker["OtpEmailWorker + Brevo"]

    Browser -->|"HTTP + Cookie + X-CSRF-TOKEN"| API
    Browser <-->|"WebSocket / SignalR (withCredentials)"| Hub
    API -->|"Named Query Filters + RowVersion + Transactions"| DB
    API -->|"TaskCreated / TaskUpdated / TaskDeleted"| Hub
    API -->|"Enqueue OTP email"| Worker
```

---

## How the Application Works

1. **Cookie Auth + CSRF Protection**
   - Login sets an `HttpOnly`, `Secure`, `SameSite=Lax` cookie with an 8-hour sliding expiration.
   - Every state-changing request (`POST`, `PUT`, `PATCH`, `DELETE`) requires an `X-CSRF-TOKEN` header obtained from `GET /api/auth/antiforgery`.
   - `src/TMS.Web/src/lib/apiClient.ts` wraps all HTTP calls, automatically attaches `credentials: "include"` and `X-CSRF-TOKEN`, parses RFC 9457 `ProblemDetails`, refreshes CSRF tokens after login/logout, and redirects on `401` or `403 PASSWORD_CHANGE_REQUIRED`.

2. **Per-Request Session Validation (`SecurityStamp`)**
   - Each user stores a `SecurityStamp` GUID in SQL Server.
   - Whenever a user changes their password, has their password reset, or is deactivated, the server rotates `SecurityStamp`, evicts `IMemoryCache`, and aborts their active SignalR sockets via `ConnectionTracker.AbortUserConnections(userId)`.
   - On the very next HTTP request, the cookie's old `SecurityStamp` fails validation and the user is signed out immediately.

3. **Strict Multi-Tenant Isolation (Admin Silos)**
   - Every `Team`, `Standard` `User`, and `TaskItem` carries an `AdminId`.
   - EF Core applies two **Named Query Filters**:
     - `"Admin"` — scopes all queries to the logged-in Admin's silo (bypassed automatically only for `SuperAdmin`).
     - `"SoftDelete"` — hides soft-deleted tasks (`DeletedAt != null`) from normal queries.
   - Cross-silo lookups always return **`404 Not Found`** (never `403` or `409`) so users cannot enumerate IDs or roles belonging to other Admins.

4. **Thin Controllers + Vertical Slice Handlers**
   - Every endpoint delegates directly to a single `*Handler.cs` injected via `[FromServices]`.
   - Expected business failures (`400`, `404`, `409`, `422`) return `Result<T>` mapped to RFC 9457 `ProblemDetails`.
   - Unexpected concurrency conflicts (`DbUpdateConcurrencyException`), unique constraint violations (`2601`/`2627`), and SQL Server deadlocks (`1205`) are mapped to `409 Conflict` by `GlobalExceptionHandler`.

5. **Concurrency & Locking Safety**
   - Tasks use a SQL Server `RowVersion` token to prevent lost updates.
   - Write handlers that coordinate user deactivation, team membership, reassignment, or task restoration execute inside `READ COMMITTED` transactions using SQL Server `WITH (UPDLOCK, HOLDLOCK)` row locks so concurrent operations serialize cleanly.

---

## User Roles & Complete Lifecycles

TMS has **3 system roles** (`SuperAdmin`, `Admin`, `Standard`) and **2 team roles** (`TeamLead`, `Member`) for `Standard` users, giving **4 effective user personas**:

```mermaid
flowchart TD
    SA["SuperAdmin (1 account max)"]
    A["Admin (owns isolated silo)"]
    TL["TeamLead (Standard user leading 1 team)"]
    M["Member (Standard user in 0+ teams)"]

    SA -->|"Creates / Resets / Deactivates"| A
    SA -->|"Reassigns orphaned teams"| A
    A -->|"Creates / Resets / Deactivates"| TL
    A -->|"Creates / Resets / Deactivates"| M
    A -->|"Creates teams & assigns 1 Lead per team"| TL
    A -->|"Adds/removes members"| M
    TL -->|"Creates / Edits / Soft-Deletes tasks"| M
```

### 1. SuperAdmin Lifecycle

There can be **at most one** `SuperAdmin` account in the database (enforced by filtered unique index `UX_Users_SingleSuperAdmin`).

1. **Bootstrap (Seeding):** Created on startup in Development by `SuperAdminSeeder` using configured `Seed:SuperAdminEmail` and `Seed:SuperAdminPassword` (never hardcoded or committed).
2. **First Login:** Signs in at `/login`. If `MustChangePassword == true`, redirected to `/change-password` until updated.
3. **Day-to-Day Operations (`/super-admin`, `/teams`, `/trash`, `/teams/:teamId/tasks`):**
   - **Manage Admins:** View all Admins with their `teamCount` and `activeUserCount`, create new Admins with temporary passwords, issue Admin password resets, or deactivate Admins.
   - **Cross-Silo View:** Can filter `/teams` and `/trash` by any Admin scope using `?adminId=<id>`.
   - **Reassign Orphaned Teams:** Move a team (and all its active + soft-deleted tasks) to another active Admin. This removes all old team memberships, unassigns open tasks, preserves `Done` history, and updates SignalR group membership immediately.
   - **Task & Trash Access:** Can create, edit, soft-delete, view Trash, and restore tasks in any team. Cannot be assigned to tasks (`422`) and cannot update a task's status unless they are the assignee (which is impossible for SuperAdmin).
4. **Password Reset:** Can reset any Admin or Standard user's password (setting `MustChangePassword = true`) and can use `/forgot-password` OTP flow for their own account.
5. **Deactivation:** **Cannot be deactivated** (self-deactivation returns `400 Bad Request` before role-specific checks; otherwise returns `409 Conflict` for SuperAdmin callers or `404` for Admin callers to avoid role enumeration).

---

### 2. Admin Lifecycle

Each **Admin** owns an isolated silo (`AdminId == user.Id`).

1. **Creation:** Created by `SuperAdmin` at `/super-admin` (`POST /api/super-admin/admins`) with a temporary password and `MustChangePassword = true`.
2. **First Login & Forced Password Change:** Logs in at `/login`, is blocked from all non-auth API endpoints (`403 PASSWORD_CHANGE_REQUIRED`), and is redirected to `/change-password` to set a permanent password.
3. **Day-to-Day Operations (`/admin`, `/trash`, `/teams/:teamId/tasks`):**
   - **Manage Users:** View, create, reset passwords for, and deactivate `Standard` users strictly inside their own silo.
   - **Manage Teams & Rosters:** Create teams, add/remove `Standard` users from their own silo, and promote/demote at most one `TeamLead` per team.
   - **Manage Tasks:** Create, edit, reassign (to active team members or themselves), and soft-delete non-`Done` tasks in their own teams.
   - **Status Updates:** Can update a task's status **only if the task is assigned to them**.
   - **Trash & Restore:** View soft-deleted tasks for any team in their silo at `/trash` and restore them. If a restored task's former assignee is no longer active in the team, the task is restored as **Unassigned**.
4. **Password Recovery / Reset:** Can self-recover via `/forgot-password` (OTP email) or have `SuperAdmin` issue a temporary password (forcing password change on next login).
5. **Safe Deactivation (by SuperAdmin):**
   - Blocked with **`409 Conflict`** if `teamCount > 0` or `activeUserCount > 0`.
   - `SuperAdmin` must first reassign all teams and deactivate all active `Standard` users under that Admin.
   - Once empty, deactivation marks `IsActive = false`, rotates `SecurityStamp`, evicts `IMemoryCache`, and aborts active SignalR connections. Idempotent retries repeat eviction and socket abort safely.

---

### 3. TeamLead Lifecycle

A **TeamLead** is a `Standard` user assigned the `TeamRole.TeamLead` role on a team. Each team allows **at most one TeamLead** (enforced by filtered unique index `UX_TeamMemberships_OneLeadPerTeam`).

1. **Creation:** Created by their owning `Admin` (or `SuperAdmin` specifying `adminId`) at `/admin` or `/teams` (`POST /api/users`) with `MustChangePassword = true`.
2. **First Login & Forced Password Change:** Redirected to `/change-password` before accessing any team or task routes.
3. **Promotion to TeamLead:** Assigned `TeamRole.TeamLead` on a team by an `Admin` or `SuperAdmin` via `PUT /api/teams/{teamId}/members/{userId}`.
   - If the user's `defaultRoute` becomes `/team-lead`, they land on their team's unified task workspace.
   - Their active SignalR connection is immediately added to `team-{teamId}`.
4. **Day-to-Day Operations (`/team-lead`, `/teams/:teamId/tasks`):**
   - **Team Tasks:** View, search, filter, sort, and paginate tasks in teams they belong to.
   - **Task Management:** Create new tasks, edit task details (title, description, priority, due date, assignee), reassign tasks to active team members, and **soft-delete non-`Done` tasks** (moving them to Trash).
   - **Status Updates:** Can update a task's status **only if `task.assigneeId == currentUserId`** (even for teams they lead).
   - **Restrictions:** Cannot view `/trash`, cannot restore deleted tasks, cannot manage users or team rosters, and cannot assign tasks to the owning Admin (only `Admin`/`SuperAdmin` callers can assign tasks to the Admin).
5. **Demotion or Removal:** Can be demoted to `Member` or removed from the team by an `Admin`/`SuperAdmin`. Removed users lose access to that team's tasks and are evicted from its SignalR group.
6. **Password Reset / Recovery:** Can self-reset via `/forgot-password` OTP email or receive a temporary password from their owning `Admin` / `SuperAdmin`.
7. **Safe Deactivation (by owning Admin or SuperAdmin):**
   - Removes **all** `TeamMemberships` first (freeing the `TeamLead` slot so another user can be promoted).
   - Unassigns all **open** (non-`Done`, non-deleted) tasks and broadcasts `TaskUpdated` to affected teams (under per-team lock with ownership verification).
   - Preserves `Done` tasks and historical attribution.
   - Sets `IsActive = false`, rotates `SecurityStamp`, evicts `IMemoryCache`, and aborts all SignalR connections immediately.

---

### 4. Member Lifecycle

A **Member** is a `Standard` user assigned the `TeamRole.Member` role on one or more teams.

1. **Creation:** Created by their owning `Admin` (or `SuperAdmin`) with a temporary password and `MustChangePassword = true`.
2. **First Login & Forced Password Change:** Must set a new password at `/change-password` before accessing `/member` or `/teams/:teamId/tasks`.
3. **Joining Teams:** Added to a team via `PUT /api/teams/{teamId}/members/{userId}` with `Role = Member`. Their live SignalR session is auto-joined to `team-{teamId}`.
4. **Day-to-Day Operations (`/member`, `/teams/:teamId/tasks`):**
   - **View & Filter Tasks:** Browse tasks in teams they belong to, filter by status/priority/assignee (including "My Tasks"), search by text, and inspect full task details in `TaskDetailModal`.
   - **Update Own Task Status:** Can change status (`ToDo` → `InProgress` → `Done`, etc.) **only for tasks assigned to them**, with instant **optimistic UI** and automatic rollback if the server rejects the request (e.g., `409` stale `RowVersion` or `403`).
   - **Restrictions:** Cannot create, edit, reassign, or delete tasks; cannot access `/admin`, `/teams`, `/super-admin`, or `/trash`.
5. **Password Reset / Recovery:** Can self-reset via `/forgot-password` OTP or receive a temporary password from their owning `Admin` / `SuperAdmin`.
6. **Removal / Safe Deactivation:** Same cleanup as TeamLead — memberships removed, open (non-`Done`) tasks unassigned, `Done` history preserved, `SecurityStamp` rotated, cache evicted, and SignalR sockets aborted immediately.

---

## Feature Explanations

### Authentication & Forced Password Change
- Password validation enforces rules defined in `PasswordRules.cs`.
- Newly created or admin-reset accounts always start with `MustChangePassword = true`.
- `MustChangePasswordFilter` blocks every non-auth endpoint with `403 Forbidden` (`PASSWORD_CHANGE_REQUIRED`) until the user completes `/change-password`.
- Changing a password rotates `SecurityStamp`, clears `MustChangePassword`, and re-issues the auth cookie.

### Forgot Password (OTP Email Flow)
- **Step 1 (`POST /api/auth/forgot-password`):** Accepts email, generates a hashed OTP stored in `PasswordResetOtps`, and queues an email via `OtpEmailQueue` → `OtpEmailWorker` → `BrevoEmailSender`. Returns a generic response to prevent account enumeration.
- **Step 2 (`POST /api/auth/verify-reset-otp`):** Validates OTP and returns a short-lived reset token.
- **Step 3 (`POST /api/auth/reset-password`):** Sets the new password, rotates `SecurityStamp`, signs out the current session if authenticated, and clears `MustChangePassword`.
- All three endpoints are rate-limited (`auth-reset`).

### Admin Management & Orphaned Team Reassignment
- Available exclusively to `SuperAdmin` at `/super-admin`.
- Displays each Admin's status, `teamCount`, and `activeUserCount`.
- **Reassign Team (`POST /api/super-admin/teams/{teamId}/reassign`):** Moves a team and **all** of its tasks (active and soft-deleted) to another active Admin. Clears team memberships, unassigns open tasks, preserves `Done` history, evicts non-SuperAdmin SignalR connections from the team group, and adds the new Admin's connections.

### Team & Roster Management
- Accessible to `Admin` (`/admin`) and `SuperAdmin` (`/teams`).
- Supports creating teams, creating `Standard` users (showing generated temporary credentials once), resetting user passwords, deactivating users, adding/removing team members, and assigning/demoting the team's single `TeamLead`.

### Task CRUD, Filtering, Sorting & Covering Index
- Tasks include `Title`, `Description`, `Status` (`ToDo`, `InProgress`, `Done`), `Priority` (`Low`, `Medium`, `High`), `AssigneeId`, `DueDate`, `CreatedBy`, timestamps, status attribution, and `RowVersion`.
- `GET /api/teams/{teamId}/tasks` supports filtering by `status`, `priority`, `assigneeId`, free-text `search`, sorting (`dueDate`, `status`, `updatedAt`, etc.), pagination (`page`, `pageSize`), and live `statusCounts`.
- Backed by SQL Server filtered covering index **`IX_Tasks_Team_Status_DueDate`** on `(AdminId, TeamId, Status, DueDate) INCLUDE (Title, Priority, AssigneeId, RowVersion) WHERE [DeletedAt] IS NULL` to enable Index Seeks without Key Lookups or Sorts.

### Assignee-Only Status Updates & Optimistic UI
- Status updates use a dedicated endpoint: `PATCH /api/teams/{teamId}/tasks/{taskId}/status`.
- `PUT /api/teams/{teamId}/tasks/{taskId}` **never** modifies `status`.
- Authorization policy `TaskAssigneeOnly` ensures only `task.AssigneeId == currentUserId` can change status — not even an `Admin`, `SuperAdmin`, or `TeamLead` can override another person's task status.
- The frontend updates the table immediately (optimistically) and updates status counts, rolling back safely on error without overwriting newer `SignalR` updates (checked via `rowVersion`). Overlapping errors are tracked per `taskId` so an earlier success for task A never hides a newer failure for task B.

### Task Details & Status Attribution
- Clicking any task opens `TaskDetailModal` showing full description, priority, assignee, due date, creator, timestamps, and **Last Status Change** (`<email> changed <old> → <new> at <time>`).
- Automatically updates in real time while open, and warns clearly if the task disappears from the current filtered list.

### Real-Time Sync (`/hubs/tasks`)
- On connection, `TaskHub` automatically joins the user to every authorized `team-{teamId}` group.
- Emits exactly three locked events:
  - `TaskCreated(TaskDto)` — invalidates `team-tasks` and `task-trash`.
  - `TaskUpdated(TaskDto)` — patches matching rows in TanStack Query cache (only if `rowVersion` is newer).
  - `TaskDeleted({ taskId, teamId })` — removes the row from active task caches and invalidates `task-trash`.
- Reconnecting invalidates `teams`, `team-tasks`, `task-trash`, `team-assignees`, and `currentUser` so no missed event stays stale.

### Soft Delete, Trash & Restore
- **Delete (`DELETE /api/teams/{teamId}/tasks/{taskId}`):**
  - Allowed for `TeamLead`, `Admin`, and `SuperAdmin`.
  - Deleting a **`Done`** task is blocked with **`409 Conflict`**.
  - Deleting a non-`Done` task sets `DeletedAt`, `DeletedById`, and `UpdatedAt`, hiding it from normal queries and broadcasting `TaskDeleted`.
- **Trash (`GET /api/teams/{teamId}/tasks/trash` at `/trash`):**
  - Accessible only to `Admin` (own silo) and `SuperAdmin`.
  - Uses `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` while keeping the `"Admin"` filter active.
  - Displays former assignee (with an `Inactive!` badge if the assignee is no longer active), who deleted it, and when.
- **Restore (`POST /api/teams/{teamId}/tasks/{taskId}/restore`):**
  - Clears `DeletedAt` / `DeletedById` inside a `READ COMMITTED` transaction locking the team row.
  - Re-validates the former assignee via `ValidAssigneePool.IsValidAssigneeAsync`; if ineligible/inactive/removed, restores the task as **Unassigned** and notifies the user in the UI.
  - Broadcasts `TaskCreated` under per-team lock after verifying team ownership still matches.

### Safe Deactivation (Users & Admins)
- **User Deactivation (`PATCH /api/users/{userId}/deactivate`):**
  - Runs in a `READ COMMITTED` transaction locking `Users WITH (UPDLOCK, HOLDLOCK)`.
  - Self-deactivation returns `400 Bad Request` before role-specific checks (including when an Admin or SuperAdmin targets their own account).
  - Returns `404` for other cross-silo users, Admins, or SuperAdmin targets when called by an Admin (preventing ID/role enumeration), and `409 Conflict` when targeting another SuperAdmin account.
  - Removes memberships, unassigns open tasks, preserves `Done` history, rotates `SecurityStamp`, evicts cache, aborts SignalR sockets, and broadcasts `TaskUpdated` per affected team under lock.
- **Admin Deactivation (`PATCH /api/super-admin/admins/{adminId}/deactivate`):**
  - Blocked with `409 Conflict` while `teamCount > 0` or `activeUserCount > 0`.
  - Once empty, disables account, rotates `SecurityStamp`, evicts cache, and aborts SignalR sockets.

---

## Permission Matrix

| Action | SuperAdmin | Admin (own silo) | TeamLead | Member |
| :--- | :---: | :---: | :---: | :---: |
| Create / Reset / Deactivate Admin | Yes | No | No | No |
| Reassign team across Admins | Yes | No | No | No |
| Create / Reset / Deactivate Standard user | Yes | Yes | No | No |
| Create team & manage roster / Lead | Yes | Yes | No | No |
| View teams & tasks (scoped) | All silos | Own silo | Joined teams | Joined teams |
| Create / Edit / Reassign task | Yes | Yes | Own team | No |
| Soft-delete non-`Done` task | Yes | Yes | Own team | No |
| Delete `Done` task | `409` | `409` | `409` | No (`403`) |
| View Trash & Restore deleted tasks | All silos | Own silo | No (`403`) | No (`403`) |
| Update task status | Assignee only | Assignee only | Assignee only | Assignee only |
| Assign task to owning Admin | Yes | Yes | No (`422`) | No |

---

## API Reference

### Auth (`/api/auth`)

| Method | Route | Policy | Purpose |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/auth/antiforgery` | Anonymous | Fetch CSRF token (`X-CSRF-TOKEN`) |
| `POST` | `/api/auth/login` | Anonymous (rate-limited) | Authenticate and set session cookie |
| `POST` | `/api/auth/logout` | Authenticated (allow during forced pwd change) | Sign out and abort SignalR connections |
| `GET` | `/api/auth/me` | Authenticated (allow during forced pwd change) | Get current user DTO and `defaultRoute` |
| `POST` | `/api/auth/change-password` | Authenticated (allow during forced pwd change) | Change password & clear `MustChangePassword` |
| `POST` | `/api/auth/forgot-password` | Anonymous (rate-limited) | Queue OTP reset email |
| `POST` | `/api/auth/verify-reset-otp` | Anonymous (rate-limited) | Exchange OTP for reset token |
| `POST` | `/api/auth/reset-password` | Anonymous (rate-limited) | Reset password using token |

### SuperAdmin (`/api/super-admin`) — `SuperAdminOnly`

| Method | Route | Purpose |
| :--- | :--- | :--- |
| `GET` | `/api/super-admin/admins` | List all Admins with team & active user counts |
| `POST` | `/api/super-admin/admins` | Create an Admin account |
| `POST` | `/api/super-admin/teams/{teamId}/reassign` | Move a team and its tasks to another active Admin |
| `PATCH` | `/api/super-admin/admins/{adminId}/deactivate` | Deactivate an empty Admin account |

### Users (`/api/users`) — `AdminOrSuperAdmin`

| Method | Route | Purpose |
| :--- | :--- | :--- |
| `GET` | `/api/users?adminId=` | List Standard users (scoped by Admin) |
| `POST` | `/api/users` | Create a Standard user with temporary password |
| `POST` | `/api/users/{userId}/reset-password` | Issue temporary password (`MustChangePassword = true`) |
| `PATCH` | `/api/users/{userId}/deactivate` | Safely deactivate user, unassign open tasks, revoke session |

### Teams (`/api/teams`)

| Method | Route | Policy | Purpose |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/teams?adminId=` | Authenticated | List accessible teams |
| `POST` | `/api/teams` | `AdminOrSuperAdmin` | Create a team |
| `GET` | `/api/teams/{teamId}/assignees?forFilter=` | `TeamParticipant` | List valid assignees (`forFilter=true` includes owning Admin) |
| `GET` | `/api/teams/{teamId}/members` | `AdminOrSuperAdmin` | List team members and roles |
| `PUT` | `/api/teams/{teamId}/members/{userId}` | `AdminOrSuperAdmin` | Add member or update role (`TeamLead` / `Member`) |
| `DELETE` | `/api/teams/{teamId}/members/{userId}` | `AdminOrSuperAdmin` | Remove member from team |

### Tasks (`/api/teams/{teamId}/tasks`)

| Method | Route | Policy | Purpose |
| :--- | :--- | :--- | :--- |
| `GET` | `/api/teams/{teamId}/tasks` | `TeamParticipant` | Filter, search, sort, paginate tasks + `statusCounts` |
| `POST` | `/api/teams/{teamId}/tasks` | `TeamLeadOrHigher` | Create a task (`201 Created`) |
| `PUT` | `/api/teams/{teamId}/tasks/{taskId}` | `TeamLeadOrHigher` | Update task fields (never `status`) |
| `PATCH` | `/api/teams/{teamId}/tasks/{taskId}/status` | `TaskAssigneeOnly` | Update status only (`RowVersion` checked) |
| `DELETE` | `/api/teams/{teamId}/tasks/{taskId}` | `TeamLeadOrHigher` | Soft-delete non-`Done` task (`204`; `409` if `Done`) |
| `GET` | `/api/teams/{teamId}/tasks/trash` | `AdminOrSuperAdmin` | List soft-deleted tasks in team |
| `POST` | `/api/teams/{teamId}/tasks/{taskId}/restore` | `AdminOrSuperAdmin` | Restore soft-deleted task |

### SignalR Hub

- Endpoint: **`/hubs/tasks`**
- Events: `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, `TaskDeleted({ taskId, teamId })`

---

## Frontend Routes

| Path | Allowed Roles | Component |
| :--- | :--- | :--- |
| `/login` | Unauthenticated | `LoginPage` |
| `/forgot-password` | Any (redirects away if already logged in cleanly) | `ForgotPasswordPage` |
| `/change-password` | Authenticated with `mustChangePassword = true` | `ChangePasswordPage` |
| `/super-admin` | `SuperAdmin` | `AdminManagementPage` |
| `/admin` | `Admin` | `TeamManagementPage` |
| `/teams` | `Admin`, `SuperAdmin` | `TeamManagementPage` |
| `/trash` | `Admin`, `SuperAdmin` | `TrashPage` |
| `/teams/:teamId/tasks` | Authorized team participants (`SuperAdmin`, owning `Admin`, members) | `TaskTablePage` |
| `/team-lead` | `Standard` with `isTeamLead = true` | `TaskTablePage` |
| `/member` | `Standard` with `isTeamLead = false` | `TaskTablePage` |

---

## Database & Security Invariants

- **Never call bare `.IgnoreQueryFilters()`** — Trash/Restore/Reassign use `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` so the `"Admin"` filter remains active.
- **Cross-silo resources always return `404`**, never `403` or `409`.
- **Single `SuperAdmin`** enforced by SQL Server filtered unique index `UX_Users_SingleSuperAdmin`.
- **One `TeamLead` per team** enforced by SQL Server filtered unique index `UX_TeamMemberships_OneLeadPerTeam`.
- **Enums stored as `nvarchar(32)` strings** in SQL Server and serialized as strings in JSON.
- **Primary keys generated with `Guid.CreateVersion7()`**.
- **Timestamps stored/returned as UTC `DateTimeOffset`**.
- **Zero secrets in repo or logs** — never commit `.env`, `appsettings.Development.json`, connection strings, passwords, CSRF tokens, OTPs, or Brevo API keys.

---

## Local Setup & Running

### Prerequisites

- **.NET 10 SDK**
- **Node.js** (with `npm`)
- **SQL Server** (local instance accessible at `localhost`)

### 1. Configure Local Secrets (Gitignored)

- **Backend (`src/TMS.Api/appsettings.Development.json`):** Copy from `src/TMS.Api/appsettings.Example.json` and set:
  - `ConnectionStrings:DefaultConnection`
  - `Cors:AllowedOrigin` (e.g., `https://localhost:5173`)
  - `Seed:SuperAdminEmail` and `Seed:SuperAdminPassword`
- **Email OTP (`src/TMS.Api/.env` — Development only):**
  - `Brevo_Api_Key` (or `Brevo__ApiKey`)
  - `Brevo__SenderEmail`
  - `Brevo__SenderName`
- **Frontend (`src/TMS.Web/.env.local`):** Copy from `src/TMS.Web/.env.example` and configure the API base URL.

### 2. Apply Database Migrations

```powershell
dotnet ef database update --project src/TMS.Api
```

### 3. Run Backend API

```powershell
dotnet run --project src/TMS.Api
```

### 4. Run Frontend App

```powershell
cd src/TMS.Web
npm install
npm run dev
```

---

## Testing & Verification

### Backend (xUnit + Local SQL Server `TMS_Test`)

```powershell
dotnet build TMS.slnx --nologo
dotnet test TMS.slnx --nologo --no-build --verbosity minimal
```

### Frontend (TypeScript + Vitest + RTL + MSW + Vite Build)

```powershell
cd src/TMS.Web
npx tsc --noEmit
npm run test -- --run
npm run build
```

For full coding standards, branch guidelines, and design rules, see [`AGENTS.md`](AGENTS.md) and [`Documents/project_rules.md`](Documents/project_rules.md).

---

## Development Approach & Key Learnings

### Development Approach

- **Plan before coding:** Designed the requirements, architecture, database schema, role hierarchy, and UI wireframes up front inside [`Documents/`](Documents/) before writing application code.
- **Phased, AI-assisted delivery:** Used an AI coding agent in structured phases (planning, design review, implementation, automated testing, and documentation) with explicit acceptance gates (`GATES.md`), while making all final technical decisions and validating AI-generated output with builds, real SQL Server tests, frontend tests, and live browser checks.
- **Beginner-friendly codebase:** Enforced simple, readable code across both backend and frontend with no unnecessary abstractions or over-engineering.

### Key Learnings

- **How Cookies & CSRF Work:** Learned how `HttpOnly`, `Secure`authentication cookies protect session tokens from JavaScript access, why browsers require `credentials: "include"` on cross-origin requests, why CSRF tokens (`X-CSRF-TOKEN`) must be refreshed after login/logout because ASP.NET Core binds them to the user identity, and how `SecurityStamp` enables instant server-side session revocation with `IMemoryCache`.
- **How SignalR Works:** Learned how real-time WebSocket communication works in ASP.NET Core using `Hub`, authorized team groups (`team-{teamId}`), server-side connection tracking (`ConnectionTracker`), automatic reconnect with cache reconciliation, and how to safely combine SignalR events with TanStack Query optimistic updates using SQL Server `RowVersion` so stale events never overwrite newer data.
- **How Vertical Slice Architecture (VSA) Works:** Learned how organizing backend code by feature/use case (thin `[ApiController]` + focused `*Handler.cs` per action in `Features/`) instead of heavy layered abstractions keeps each feature easy to read, test, modify, and review independently without cross-slice coupling.

# Architecture Decisions, Folder Structure & API Contract

This document locks the system architecture, Vertical Slice Architecture (VSA) with **ASP.NET Core REST API Controllers**, authentication/authorization rules, and the exact REST + SignalR contract so the separate **React Frontend** and **ASP.NET Core Backend** projects can be built in parallel without guesswork.

---

## 1. System Architecture Diagram

```mermaid
flowchart TB
    subgraph Client ["Frontend (Separate Project: React 19 + Vite)"]
        UI[shadcn/ui + TanStack Table v9]
        TQ[TanStack Query v5 Cache + Optimistic UI]
        SRClient[SignalR Client]
        UI <--> TQ
        SRClient -->|Patch Cache| TQ
    end

    subgraph Server ["Backend (Separate Project: ASP.NET Core .NET 10 LTS)"]
        CORS[CORS + Antiforgery Middleware]
        Auth[Cookie Auth + SecurityStamp Validator]
        Cache[(IMemoryCache: SecurityStamps)]
        API[REST API Controllers - Vertical Slices]
        Hub[SignalR Hub: /hubs/tasks]
        Tracker[ConnectionTracker: UserId -> ConnIds]
        EF[EF Core 10 + Named Query Filters]

        CORS --> Auth
        Auth <--> Cache
        Auth --> API
        Auth --> Hub
        Hub <--> Tracker
        API --> EF
        API -->|Broadcast team-{id}| Hub
        API -->|Abort on Deactivate| Tracker
    end

    DB[(SQL Server Express/Dev)]

    TQ <-->|REST + HttpOnly Cookie + X-CSRF-TOKEN| CORS
    SRClient <-->|WebSockets + HttpOnly Cookie| Hub
    EF <-->|LINQ / RowVersion / Filtered Indexes| DB
```

---

## 2. Architecture Decision Records (ADRs)

### ADR-0001: Enforce Strict Admin-Scoped Data Isolation
Each **Admin** owns their private **Teams**, **Users**, and **Tasks** rather than sharing an org-wide pool. Enforced via EF Core Named Query Filters on `AdminId`, accepting that **Super Admin** intervention is required to reassign orphaned **Teams** if an **Admin** leaves.

### ADR-0002: Use React, TanStack Query/Table, and SignalR over HTMX and SSE
Optimistic status rollbacks and live sync without disrupting active table filters require client-side cache state, and strict Team/Admin isolation relies on SignalR's built-in group broadcasting (`team-{teamId}`).

### ADR-0003: Use SQL Server Express on a Single Server Without Redis
For a side project under 500 concurrent users, SQL Server (Developer/Express) + in-memory SignalR avoids extra infrastructure, accepting the 10GB Express cap.

### ADR-0004: Use Custom `User` Entity with Cookie Auth & `SecurityStamp` over Identity
A minimal custom `User` entity (9 columns) with `AddCookie()`, `PasswordHasher<User>`, and `IMemoryCache`-backed `SecurityStamp` avoids 7 default Identity tables while keeping instant session revocation across HTTP and SignalR.

### ADR-0005: Soft-Delete Tasks with EF Core 10 Named Query Filters
We soft-delete non-`Done` Tasks (`DeletedAt`, `DeletedById`) with Admin/SuperAdmin-only Restore, blocking deletion of `Done` Tasks (`409`). Using separate EF Core 10 Named Query Filters (`"Admin"` and `"SoftDelete"`) prevents cross-Admin leaks when querying Trash.

---

## 3. Authentication, Authorization & Cross-Origin Rules

### 3.1 Separate Frontend & Backend (CORS + Cookies + CSRF)
- **CORS:** Explicitly whitelist the frontend origin and call `.AllowCredentials()`.
- **Cookie Settings (`AddCookie`):** `HttpOnly = true`, `SecurePolicy = Always`, `SameSite = Lax`, 8-hour sliding expiration.
- **CSRF / Antiforgery:** Explicitly configure `AddAntiforgery()` with `HeaderName = "X-CSRF-TOKEN"`, `Cookie.HttpOnly = true`, `Cookie.SecurePolicy = CookieSecurePolicy.Always`, and `Cookie.SameSite = SameSiteMode.Lax` *(overrides ASP.NET Core's `SameSite=Strict` default)*. `GET /api/auth/antiforgery` returns `requestToken` in JSON body (`{ "token": "..." }`) with `Cache-Control: no-store`. Frontend sends `X-CSRF-TOKEN` on every `POST`, `PUT`, `PATCH`, and `DELETE` with `credentials: "include"`, deduplicates concurrent fetches via shared `csrfPromise`, and **must clear/refetch (`refreshCsrfToken()`) after Login and Logout** (identity-bound CSRF tokens fail `400` post-login). Enforced via global `AutoValidateAntiforgeryTokenAttribute` + `AntiforgeryProblemDetailsFilter` (`400 application/problem+json`).
- **Forced Password Change:** While `MustChangePassword == true`, `MustChangePasswordFilter` blocks all endpoints (`403 Forbidden`, code `PASSWORD_CHANGE_REQUIRED`) except `GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout`, and anonymous auth endpoints (`antiforgery`, `login`, `forgot-password`, `verify-reset-otp`, `reset-password`), and `TaskHub.OnConnectedAsync` rejects SignalR connections.
- **Self-Service Password Reset (Brevo Email OTP):** 3-step CSRF-enforced, rate-limited (`429`) flow backed by `PasswordResetOtps` and `IEmailSender` / `BrevoEmailSender` (`POST https://api.brevo.com/v3/smtp/email` via plain `HttpClient`; secrets in backend `dotnet user-secrets` / env vars `Brevo:ApiKey`, `Brevo:SenderEmail`, `Brevo:SenderName`).

### 3.2 Instant Session Revocation (`SecurityStamp`)
- `OnValidatePrincipal` checks cookie `security_stamp` against `IMemoryCache` (fallback to SQL Server).
- Deactivation or password reset rotates `SecurityStamp`, evicts cache, and calls `ConnectionTracker.AbortUserConnections(userId)`.
- Self-service `POST /api/auth/change-password` rotates `SecurityStamp`, updates cache, and **re-issues the auth cookie via `HttpContext.SignInAsync(...)`** so the caller stays logged in.

### 3.3 Authorization Policies Matrix (Superset Hierarchy)

| Policy Name | Requirement | Applied To |
|---|---|---|
| `SuperAdminOnly` | `Role == SuperAdmin` | Admin CRUD, Orphaned Team reassignment |
| `AdminOrSuperAdmin` | `Role == SuperAdmin` **OR** `Role == Admin` (own scope) | Team CRUD, User CRUD, Member/Lead assignment, **Task Trash & Restore** |
| `TeamLeadOrHigher` | `Role == SuperAdmin` **OR** (`Role == Admin` & owns Team) **OR** `TeamMembership.Role == TeamLead` | Create, Edit, Reassign, Soft-Delete Tasks |
| `TeamParticipant` | `Role == SuperAdmin` **OR** (`Role == Admin` & owns Team) **OR** any `TeamMembership` in `{teamId}` | View/Filter Tasks, Join SignalR `team-{teamId}` |
| `TaskAssigneeOnly` | `TeamParticipant` **AND** `Task.AssigneeId == CurrentUserId` (strict across **all** roles) | `PATCH /api/teams/{teamId}/tasks/{taskId}/status` |

---

## 4. Vertical Slice Architecture (VSA) with Controllers & Folder Structure

Each feature area has a thin `[ApiController]` (`ControllerBase`) that handles HTTP routing, `[Authorize(Policy = "...")]`, and model binding, delegating business logic directly to self-contained VSA handler classes (no MediatR, no Repository pattern).

### 4.1 Backend Folder Structure (`src/TMS.Api/`)

```text
src/TMS.Api/
├── Program.cs
├── Common/
│   ├── Auth/          # ICurrentUser.cs, CurrentUser.cs, AuthClaims.cs, UserRouteHelper.cs, PasswordRules.cs, AllowDuringPasswordChangeAttribute.cs, SecurityStampValidator.cs, Policies.cs, TeamAccessHelper.cs, ValidAssigneePool.cs, MustChangePasswordFilter.cs
│   ├── Email/         # IEmailSender.cs, BrevoEmailSender.cs
│   ├── Data/          # AppDbContext.cs, DesignTimeDbContextFactory.cs, SuperAdminSeeder.cs, Entities/ (Enums.cs, User.cs, PasswordResetOtp.cs, Team.cs, TeamMembership.cs, TaskItem.cs), Migrations/
│   ├── Realtime/      # TaskHub.cs, ConnectionTracker.cs
│   └── Errors/        # Result.cs, ApiControllerBase.cs, GlobalExceptionHandler.cs, AntiforgeryProblemDetailsFilter.cs
├── DTOs/              # Shared top-level Request/Response DTOs grouped by feature
│   ├── Auth/
│   ├── SuperAdmin/
│   ├── Users/
│   ├── Teams/
│   └── Tasks/
└── Features/          # Thin [ApiController] + VSA *Handler.cs files
    ├── Auth/          # AuthController.cs + LoginHandler.cs, GetMeHandler.cs, ChangePasswordHandler.cs, ForgotPasswordHandler.cs, VerifyResetOtpHandler.cs, ResetPasswordHandler.cs (logout inline SignOutAsync)
    ├── SuperAdmin/    # SuperAdminController.cs + GetAdminsHandler.cs, CreateAdminHandler.cs, DeactivateAdminHandler.cs, ReassignOrphanedTeamHandler.cs
    ├── Users/         # UsersController.cs + GetUsersHandler.cs, CreateUserHandler.cs, DeactivateUserHandler.cs, AdminResetPasswordHandler.cs
    ├── Teams/         # TeamsController.cs + GetTeamsHandler.cs, CreateTeamHandler.cs, GetTeamMembersHandler.cs, GetTeamAssigneesHandler.cs, UpsertTeamMemberHandler.cs, RemoveTeamMemberHandler.cs
    └── Tasks/         # TasksController.cs + GetTeamTasksHandler.cs, CreateTaskHandler.cs, UpdateTaskHandler.cs, UpdateTaskStatusHandler.cs,
                       # DeleteTaskHandler.cs, GetTaskTrashHandler.cs, RestoreTaskHandler.cs
```

### 4.2 Frontend Folder Structure (`src/TMS.Web/`)

```text
src/TMS.Web/src/
├── main.tsx, App.tsx
├── types/api.ts
├── lib/               # apiClient.ts, adminFilter.ts, generatePassword.ts, signalr.ts
├── components/        # DashboardLayout.tsx, SidebarNav.tsx, CredentialsCard.tsx, TempPasswordField.tsx, ResetPasswordModal.tsx
├── components/ui/     # shadcn/ui primitives (button, badge, dialog, input, select, table)
└── features/
    ├── auth/          # LoginPage.tsx, ForgotPasswordPage.tsx, ChangePasswordPage.tsx, AuthGuard.tsx, useCurrentUser.ts
    ├── super-admin/   # AdminManagementPage.tsx, ReassignTeamModal.tsx
    ├── teams/         # TeamManagementPage.tsx, MemberRoleSelector.tsx
    └── tasks/         # TaskTablePage.tsx, TaskFiltersBar.tsx, StatusDropdown.tsx, TaskFormModal.tsx, TrashPage.tsx, useTeamTasks.ts
```

---

## 5. Locked REST API Contract

### 5.1 JSON Serialization (Strings Everywhere)
Configure `JsonStringEnumConverter` globally on both Controllers and SignalR in `Program.cs` so every enum serializes and deserializes as a string (`"SuperAdmin"`, `"Admin"`, `"Standard"`, `"Member"`, `"TeamLead"`, `"ToDo"`, `"InProgress"`, `"Done"`, `"Low"`, `"Medium"`, `"High"`):

```csharp
builder.Services.AddControllersWithViews()
    .AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddSignalR()
    .AddJsonProtocol(o => o.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
```

### 5.2 Standard Error Codes (`application/problem+json`)
- `400 Bad Request`: Malformed JSON, invalid enum string, missing CSRF token, invalid current password, self-deactivation, or SuperAdmin omitting `adminId`.
- `401 Unauthorized`: Invalid credentials, inactive user, or revoked `SecurityStamp`.
- `403 Forbidden`: Policy failed (`TaskAssigneeOnly`, `AdminOrSuperAdmin`, etc.) or `PASSWORD_CHANGE_REQUIRED`.
- `404 Not Found`: Missing resource or belongs to another Admin's scope.
- `409 Conflict`: Stale `RowVersion`, duplicate Email/Team name, 2nd TeamLead (including SQL Server `2601`/`2627` unique-index `DbUpdateException` mapped in `GlobalExceptionHandler`), deleting a `Done` task, deactivating an Admin who still owns Teams or active Standard Users, or deactivating the single Super Admin.
- `422 Unprocessable Entity`: Invalid `AssigneeId` (outside Valid Assignee Pool), inactive target `adminId`, or `newPassword == currentPassword`.

### 5.3 Auth Endpoints (`AuthController`)
- `GET /api/auth/antiforgery` *(Anonymous, `Cache-Control: no-store`)* → `200 { "token": "..." }` *(returns `tokens.RequestToken`)*
- `POST /api/auth/login` *(Anonymous)* → `200 { "id", "email", "role": "SuperAdmin" | "Admin" | "Standard", "adminId", "mustChangePassword", "isTeamLead", "defaultRoute" }`
- `POST /api/auth/logout` *(Authenticated)* → `204`
- `GET /api/auth/me` *(Authenticated)* → `200 { "id", "email", "role", "adminId", "mustChangePassword", "isTeamLead", "defaultRoute" }`
- `POST /api/auth/change-password` *(Authenticated)* → Request: `{ "currentPassword", "newPassword" }` → `204` *(rotates `SecurityStamp` and re-issues auth cookie via `SignInAsync`)*
- `POST /api/auth/forgot-password` *(Anonymous, CSRF + rate limit)* → Request: `{ "email" }` → `200 { "message": "If an account exists for that email, a verification code has been sent." }` *(sends 6-digit OTP via Brevo for active users only)*
- `POST /api/auth/verify-reset-otp` *(Anonymous, CSRF + rate limit)* → Request: `{ "email", "otp" }` → `200 { "resetToken": "..." }` *(or `400`; invalidates after 5 failed attempts)*
- `POST /api/auth/reset-password` *(Anonymous, CSRF + rate limit)* → Request: `{ "email", "resetToken", "newPassword" }` → `204` *(clears `MustChangePassword`, rotates `SecurityStamp`, evicts cache)*

### 5.4 Super Admin Endpoints (`SuperAdminController` — `SuperAdminOnly`)
- `GET /api/super-admin/admins` → `200 [{ "id", "email", "isActive", "teamCount", "activeUserCount", "createdAt" }]`
- `POST /api/super-admin/admins` → Request: `{ "email", "password" }` → `201`
- `PATCH /api/super-admin/admins/{adminId}/deactivate` → `204` *(or `409` if `teamCount > 0` or `activeUserCount > 0`; Super Admin must reassign Teams and deactivate active Standard Users first)*
- `POST /api/super-admin/teams/{teamId}/reassign` → Request: `{ "targetAdminId" }` → `200 { "teamId", "newAdminId", "tasksReassigned" }` *(atomically updates `Teams.AdminId` + active & soft-deleted `Tasks.AdminId`, deletes all `TeamMemberships` for that Team, and clears `AssigneeId = null` on all open tasks)*

### 5.5 User & Team Endpoints (`UsersController`, `TeamsController`)
- `GET /api/users?adminId={guid}` *(AdminOrSuperAdmin)* → `200`
- `POST /api/users` *(AdminOrSuperAdmin)* → Request: `{ "email", "password", "adminId?" }` → `201`
- `PATCH /api/users/{userId}/deactivate` *(AdminOrSuperAdmin)* → `204` *(unassigns open tasks, drops all memberships, kills SignalR; `409` for single Super Admin)*
- `POST /api/users/{userId}/reset-password` *(AdminOrSuperAdmin)* → Request: `{ "newPassword" }` → `204` *(sets `MustChangePassword = true`)*
- `GET /api/teams` *(Authenticated)* → `200`
- `POST /api/teams` *(AdminOrSuperAdmin)* → Request: `{ "name", "adminId?" }` → `201`
- `GET /api/teams/{teamId}/members` *(AdminOrSuperAdmin)* → `200 [TeamMemberDto]` *(ordered `TeamLead` first, then `Email`)*
- `GET /api/teams/{teamId}/assignees?forFilter={bool}` *(TeamParticipant)* → `200 [AssigneeOptionDto]` *(never includes `SuperAdmin`. Default `forFilter=false`: active team members for `Standard` callers, plus owning active `Admin` for `Admin`/`SuperAdmin` callers. `forFilter=true`: active team members plus owning active `Admin` for all team participants. Ordered `TeamLead → Member → Admin`, then `Email`)*
- `PUT /api/teams/{teamId}/members/{userId}` *(AdminOrSuperAdmin)* → Request: `{ "role": "Member" | "TeamLead" }` → `200`
- `DELETE /api/teams/{teamId}/members/{userId}` *(AdminOrSuperAdmin)* → `204` *(deletes membership + unassigns user's open tasks in `{teamId}` + broadcasts `TaskUpdated`)*

### 5.6 Task Endpoints (`TasksController`)
- `GET /api/teams/{teamId}/tasks` *(TeamParticipant)* → Query: `status`, `priority`, `assigneeId`, `search`, `sortBy`, `sortDir`, `page`, `pageSize` → `200 { "items": [TaskDto], "totalCount", "page", "pageSize", "statusCounts": { "toDo", "inProgress", "done" } }` *(each `TaskDto` includes nullable `LastStatusChangedById`, `lastStatusChangedByEmail`, `lastStatusChangedFrom`, `lastStatusChangedAt`)*
- `POST /api/teams/{teamId}/tasks` *(TeamLeadOrHigher)* → Request: `{ "title", "description?", "priority": "Low" | "Medium" | "High", "assigneeId?", "dueDate?" }` → `201 TaskDto` + SignalR `TaskCreated`
- `PUT /api/teams/{teamId}/tasks/{taskId}` *(TeamLeadOrHigher)* → Request: `{ "title", "description?", "priority", "assigneeId?", "dueDate?", "rowVersion" }` → `200 TaskDto` + SignalR `TaskUpdated`
- `PATCH /api/teams/{teamId}/tasks/{taskId}/status` *(TaskAssigneeOnly)* → Request: `{ "status": "ToDo" | "InProgress" | "Done", "rowVersion" }` → `200 TaskDto` + SignalR `TaskUpdated`
- `DELETE /api/teams/{teamId}/tasks/{taskId}` *(TeamLeadOrHigher)* → `204` *(soft delete; `409` if `Done`)* + SignalR `TaskDeleted`
- `GET /api/teams/{teamId}/tasks/trash` *(AdminOrSuperAdmin)* → `200 [DeletedTaskDto]`
- `POST /api/teams/{teamId}/tasks/{taskId}/restore` *(AdminOrSuperAdmin)* → `200 TaskDto` + SignalR `TaskCreated`

---

## 6. SignalR Real-Time Contract (`/hubs/tasks`)
- Server rejects connections if `MustChangePassword == true`, and auto-joins authorized connections to `team-{teamId}` groups in `OnConnectedAsync`.
- Events: `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, `TaskDeleted({ taskId, teamId })` — all enum fields serialized as strings.

---

## 7. What to Avoid During Development
- **Avoid numeric enums in JSON or SQL:** Register `JsonStringEnumConverter` on both `AddControllers()` and `AddSignalR()`, and map enums to `nvarchar(32)` in EF Core.
- **Avoid fat controllers:** Keep controller actions thin—inject the specific VSA handler class via `[FromServices]` or constructor DI.
- **Avoid cross-slice coupling:** Slices share only `AppDbContext`, entities, and `Common/` helpers.
- **Avoid calling `.IgnoreQueryFilters()` without `["SoftDelete"]` on Trash endpoints:** Always keep `"Admin"` active.
- **Avoid leaving `TeamMemberships` or open task assignees on Team transfer or Member removal:** Clear them atomically in the same transaction.
- **Avoid allowing `status` updates inside `PUT /tasks/{taskId}`:** Keep `status` strictly in `PATCH /status`.
- **Avoid returning `403` for cross-Admin resources:** Return `404 Not Found` to prevent ID enumeration.
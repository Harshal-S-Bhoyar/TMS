# Task Management System — Project Context

Multi-team task management app with a four-tier superset role hierarchy, strict Admin-level data isolation, assignee-only status updates, soft-delete/restore, optimistic UI, and real-time SignalR sync.

## Universal Language

- **Super Admin**: Top-level authority governing **Admins**, overseeing all **Admin** scopes, and holding all **Admin**, **Team Lead**, and **Member** capabilities across the system. *(Avoid: Owner, root)*
- **Admin**: Isolated authority owning private **Teams**, **Users**, and **Tasks**, holding all **Team Lead** and **Member** capabilities within their scope. *(Avoid: Manager, tenant, superuser)*
- **Team**: Group of users under one **Admin** sharing **Tasks**. *(Avoid: Workspace, group)*
- **Team Lead**: Sole task authority (`0..1`) for a single **Team**; creates, edits, assigns, reassigns, and soft-deletes **Tasks**; no user-account control or trash restore. *(Avoid: Lead, supervisor)*
- **Member**: Views all **Team** **Tasks** read-only; updates **Status** on **assigned Tasks only**. *(Avoid: Worker, employee)*
- **Task**: Unit of work inside a **Team**, optionally assigned to one eligible user, tracked through **Statuses** (`ToDo`, `InProgress`, `Done`). *(Avoid: Ticket, issue)*
- **Status**: Lifecycle stage (`ToDo`, `InProgress`, `Done`). *(Avoid: State)*

## Key Domain Rules

- **Superset Hierarchy:** **Super Admin** ⊃ **Admin** ⊃ **Team Lead** ⊃ **Member** — *except* **Status** updates.
- **Strict Assignee-Only Status:** Across every role, only `Task.AssigneeId == CurrentUserId` can update **Status**. If an assignee is absent, a **Team Lead**, **Admin**, or **Super Admin** (in scope) reassigns the **Task** first.
- **Valid Assignee Pool (Role-Scoped):** Active members of the **Team** (`TeamMemberships`) for `Standard` callers (`TeamLead` and `Member`); **Admin** and **Super Admin** callers may also assign the team's active owning **Admin**. **Super Admin** is never assignable (`422`) or listed in `/assignees` (`?forFilter=true` adds the owning **Admin** to filter dropdowns for all team participants). Users from other teams or other **Admin** scopes are blocked (`422`).
- **Super Admin Explicit Target Admin:** When a **Super Admin** creates a **Team** or non-admin **User**, they must pass an active target `adminId`. When an **Admin** creates them, `AdminId` is auto-stamped from their session.
- **Forced First-Login Password Change:** New or admin-reset users have `MustChangePassword = true`. A backend authorization filter (`MustChangePasswordFilter`) blocks all endpoints (`403 PASSWORD_CHANGE_REQUIRED`) except `/auth/me`, `/auth/change-password`, `/auth/logout`, and anonymous auth endpoints (`/auth/antiforgery`, `/auth/login`, `/auth/forgot-password`, `/auth/verify-reset-otp`, `/auth/reset-password`), and blocks SignalR connections until changed. `POST /api/auth/change-password` rotates `SecurityStamp`, updates `IMemoryCache`, and re-issues the auth cookie via `HttpContext.SignInAsync(...)` so the user stays logged in.
- **Self-Service Password Reset (Brevo Email OTP):** Users can reset a forgotten password themselves via a 3-step, CSRF-enforced, rate-limited flow (`/api/auth/forgot-password` → `/api/auth/verify-reset-otp` → `/api/auth/reset-password`) backed by `PasswordResetOtps` (PBKDF2-hashed 6-digit OTP, 10-min expiry, max 5 attempts, 60s cooldown, single-use SHA-256 `resetToken` with 5-min expiry) and **Brevo HTTP API** (`Brevo:ApiKey` in backend `dotnet user-secrets` / env vars; never email-only without OTP verification). Resetting rotates `SecurityStamp`, evicts cache, and clears `MustChangePassword`. Admin/Super Admin reset remains available.
- **Team Member Removal:** Removing a user from a **Team** (`DELETE /api/teams/{teamId}/members/{userId}`) atomically deletes their `TeamMembership` row and unassigns their open (`Status != Done`, `DeletedAt == null`) **Tasks** in that **Team** (preserving `Done` history), broadcasting `TaskUpdated`.
- **Soft Delete & Restore:** **Team Lead**, **Admin**, and **Super Admin** can soft-delete non-`Done` **Tasks** (`Done` is blocked `409`). Only **Admin** and **Super Admin** can view Trash and restore (auto-clearing invalid `AssigneeId`).
- **Orphaned Team Reassignment:** Updating `Teams.AdminId` must atomically update `Tasks.AdminId` on **both active and soft-deleted** Tasks (via `.IgnoreQueryFilters(["SoftDelete"])`), delete all `TeamMemberships` for that Team (preventing cross-Admin user leaks), and clear `AssigneeId = null` on **all** open (`Status != Done`) Tasks (preserving `Done` history). The new **Admin** staffs the Team fresh.
- **Safe Deactivation:**
  - **Member / Team Lead:** Unassigns open **Tasks** (keeps `Done`), removes all `TeamMemberships` (frees lead slot & keeps rosters clean), rotates `SecurityStamp`, and aborts SignalR.
  - **Admin:** Blocked (`409`) if the Admin owns **any Teams OR any active Standard Users** (Super Admin must reassign all Teams and deactivate all active Standard Users first).
  - **Super Admin:** Single account enforced in SQL Server via `UX_Users_SingleSuperAdmin` (`WHERE [Role] = 'SuperAdmin'`); cannot be deactivated.
- **Strings Everywhere for Enums:** All enums (`SystemRole`, `TeamRole`, `WorkStatus`, `TaskPriority`) are stored as `nvarchar(32)` in SQL Server (`.HasConversion<string>().HasMaxLength(32)`, filtered index `WHERE [Role] = 'TeamLead'`) and serialized as strings in REST and SignalR (`JsonStringEnumConverter`).

## Core Stack (Locked)

- **Frontend**: React 19 + TS (Vite), TanStack Query v5, TanStack Table v9, shadcn/ui.
- **Backend**: ASP.NET Core (.NET 10 LTS) REST API with Controllers (`[ApiController]`), Vertical Slice Architecture (no MediatR, no Repository pattern), SignalR (in-memory).
- **Auth**: Custom 9-col `User` + `AddCookie()` + `PasswordHasher<User>` + `ICurrentUser` + `IMemoryCache` `SecurityStamp` (no ASP.NET Core Identity).
- **Database**: SQL Server (Developer/Express), EF Core 10 Named Query Filters (`"Admin"`, `"SoftDelete"`), `RowVersion` concurrency, `nvarchar(32)` string enums.

---

## Staged File Manifest (Reading Order for Feature Development)

When starting any new feature, follow these stages in order so you always check the right document before writing code:

| Stage | File | Purpose & What to Check | Next File to Check |
|---|---|---|---|
| **Stage 0: Orient** | `project_context.md` *(this file)* | Verify canonical terms, core domain rules, and locked stack. | `Documents/development_plan.md` |
| **Stage 1: Sequence** | `Documents/development_plan.md` | Identify which development phase the feature belongs to and its exit gate. | `Documents/feature_specifications.md` |
| **Stage 2: Behavior** | `Documents/feature_specifications.md` | Read the exact feature's Happy Path, Business Rules, Edge Cases, **Must NOT do**, and Acceptance Criteria. | `Documents/data_models_and_er_diagrams.md` |
| **Stage 3: Data** | `Documents/data_models_and_er_diagrams.md` | Check table columns, FK delete rules, filtered indexes, and EF Core 10 Named Query Filters. | `Documents/architecture_decisions_and_folder_structure.md` |
| **Stage 4: Contract** | `Documents/architecture_decisions_and_folder_structure.md` | Lock exact REST route, auth policy, request/response JSON, error codes, SignalR event, and VSA file path. | `Documents/ui_wireframes.md` |
| **Stage 5: UI** | `Documents/ui_wireframes.md` | Check screen layout, role-visible buttons, modals, and live-sync/loading states before building React views. | `Documents/user_flows_and_user_stories.md` |
| **Stage 6: Verify** | `Documents/user_flows_and_user_stories.md` & `Documents/prd_and_brd.md` | Cross-check end-to-end sequence diagrams, RBAC matrix, and non-functional constraints. | `Documents/tech_stack_specification.md` *(if adding libs)* |

---

## Top Guardrails (What to Avoid)

- Never use `Guid.NewGuid()` PKs (use `Guid.CreateVersion7()`).
- Never store or serialize enums as integers (use `nvarchar(32)` + `JsonStringEnumConverter`).
- Never hard-delete users or tasks (use `IsActive = false` for users; `DeletedAt` for tasks).
- Never call `.IgnoreQueryFilters()` without `["SoftDelete"]` on Trash queries (keeps `"Admin"` isolation active).
- Never leave old `TeamMemberships` or open task assignees attached when transferring a Team between Admins or removing a Member from a Team.
- Never rotate `SecurityStamp` in `change-password` without re-issuing the auth cookie via `SignInAsync`.
- Never allow non-assignees to mutate **Status** directly (force reassignment first).
- Never trust client `AdminId`/role for non-SuperAdmins; enforce via `ICurrentUser`, Named Query Filters, and server policies.
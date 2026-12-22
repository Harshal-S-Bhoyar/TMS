# Development Plan (`docs/07-DEVELOPMENT-PLAN.md`)

This phased plan sequences the build of the **Multi-Team Task Management System** so the separate **ASP.NET Core REST API (Controllers)** (`src/TMS.Api`) and **React Frontend** (`src/TMS.Web`) can progress cleanly without rework or blocked dependencies.

## Stage-by-Stage Execution Order

### Phase 0: Project Scaffolding & Core Infrastructure (Days 1–2)

**Goal:** Bootable Controller-based Web API + React SPA talking over CORS with SQL Server migrations applied.

* **Backend:**
  1. Create `.NET 10` ASP.NET Core Web API project with Controllers (`builder.Services.AddControllersWithViews()` + `app.MapControllers()`, required because `AutoValidateAntiforgeryTokenAuthorizationFilter` is internal in ASP.NET Core 10).
  2. Configure `JsonStringEnumConverter` globally on both `AddControllersWithViews()` and `AddSignalR().AddJsonProtocol(...)` so every enum serializes as a string.
  3. Configure SQL Server connection, `AppDbContext`, entities (`User`, `Team`, `TeamMembership`, `TaskItem`), Fluent API **string enums** (`.HasConversion<string>().HasMaxLength(32)`), filtered indexes (`WHERE [Role] = 'TeamLead'` and `WHERE DeletedAt IS NULL`), and EF Core 10 Named Query Filters (`"Admin"`, `"SoftDelete"`).
  4. Generate & apply initial EF Core migration; seed 1 initial `SuperAdmin` account (dev-only seeder).
  5. Configure CORS (`.AllowCredentials()` for `https://localhost:5173`), `Result`/`Result<T>` for expected business errors (`400`/`404`/`409`/`422`), `GlobalExceptionHandler` strictly for `DbUpdateConcurrencyException` (`409`), unique-index `DbUpdateException` (SQL Server `2601`/`2627` → `409`, prevents `500` on `UX_TeamMemberships_OneLeadPerTeam`/email races), and unhandled errors (`500`), global `AutoValidateAntiforgeryTokenAttribute`, explicit `AddAntiforgery` (`Cookie.SameSite = SameSiteMode.Lax` — overrides ASP.NET Core `SameSite=Strict` default; `Cookie.HttpOnly = true`; `Cookie.SecurePolicy = CookieSecurePolicy.Always`; `HeaderName = "X-CSRF-TOKEN"`), and `AntiforgeryProblemDetailsFilter` (`400 application/problem+json`).

* **Frontend:**
  1. Scaffold React 19 + TypeScript (Vite with `@vitejs/plugin-basic-ssl` on `https://localhost:5173`; localhost ports share same-site; run `dotnet dev-certs https --trust` for the API cert) + Tailwind CSS v4 (`@tailwindcss/vite`) + Brand Kit tokens/fonts (defer individual shadcn/ui primitives like `Dialog`/`Select`/`Table` until Phases 1–3).
  2. Install TanStack Query v5, TanStack Table v9, and `@microsoft/signalr@10.0.11` (valid npm version matching `.NET 10 LTS`).
  3. Build `apiClient.ts` (`credentials: "include"`, automatic `X-CSRF-TOKEN` attachment with shared in-flight `csrfPromise`; must clear cached CSRF token and refetch after Login/Logout because ASP.NET Core binds the token to user identity — a pre-login token fails `400` post-login).

* **Exit Gate:** `GET /api/auth/antiforgery` succeeds from `Origin: https://localhost:5173` returning `requestToken` in the JSON body (`{ "token": "..." }`) with zero CORS errors and `Set-Cookie` (`Secure; HttpOnly; SameSite=Lax`, explicitly configured to override ASP.NET Core's `Strict` default), `AntiforgeryFilterTests` verifies `400 application/problem+json` on missing token and `200` with valid cookie + `X-CSRF-TOKEN` (live browser cookie-auth `POST` exercised in Phase 1 Login/Logout), and SQL Server stores all enums as `nvarchar(32)` strings.

### Phase 1: Custom Auth, Forced Password Change, Revocation & Brevo Email OTP Reset (Days 3–4)

**Goal:** Secure HttpOnly cookie sessions with instant `SecurityStamp` invalidation, server-enforced password change, and 3-step Brevo Email OTP self-service password reset.

* **Backend:**
  1. Implement `AddCookie()`, `PasswordHasher<User>`, `ICurrentUser` (`CurrentUser.cs`), `AuthClaims`, `PasswordRules`, `AllowDuringPasswordChangeAttribute`, `ApiControllerBase`, and `SecurityStampValidator` (`IMemoryCache`, 5m sliding / 15m absolute TTL, `lock (_epochLock)`).
  2. Add `PasswordResetOtp` entity + `AddPasswordResetOtps` migration, `IEmailSender` / `BrevoEmailSender` (`HttpClient` calling `POST https://api.brevo.com/v3/smtp/email` with `Brevo:ApiKey` in `dotnet user-secrets`), and built-in `AddRateLimiter()`.
  3. Build `AuthController.cs` + VSA handlers: `LoginHandler.cs`, `GetMeHandler.cs`, `ChangePasswordHandler.cs` (rotates `SecurityStamp`, updates `IMemoryCache`, **re-issues the auth cookie via `HttpContext.SignInAsync(...)`**), `ForgotPasswordHandler.cs`, `VerifyResetOtpHandler.cs`, and `ResetPasswordHandler.cs` (`logout` inline `SignOutAsync`).
  4. Register `MustChangePasswordFilter` (`Order = 2000`, after `new AutoValidateAntiforgeryTokenAttribute()` at `Order = 1000`) to block non-auth controller actions (`403 PASSWORD_CHANGE_REQUIRED`) while allowing `me`, `change-password`, `logout`, and anonymous auth/OTP endpoints (SignalR blocking added in Phase 4).

* **Frontend:**
  1. Build `LoginPage` (with `"Forgot password?"` link), `ForgotPasswordPage` (3-step Email → 6-digit OTP → New Password + Confirm), and `ChangePasswordPage`.
  2. Add `AuthGuard` router wrapper (`react-router-dom`) enforcing the Route × State matrix.

* **Exit Gate:** Seeded `SuperAdmin` logs in, is blocked server-side (`403 PASSWORD_CHANGE_REQUIRED`) from `/api/teams` probe until changing password, stays logged in (refreshed cookie) on `/`, and can complete the 3-step Brevo Email OTP password reset end-to-end.

### Phase 2: Governance, Admin Users & Team Management (Days 5–7)

**Goal:** Full 4-tier hierarchy operational with strict Admin data isolation.

* **Backend:**
  1. Register authorization policies (`SuperAdminOnly`, `AdminOrSuperAdmin`).
  2. Build `SuperAdminController.cs` + handlers: `GetAdminsHandler.cs`, `CreateAdminHandler.cs`, `ReassignOrphanedTeamHandler.cs` (in one transaction: updates `Teams.AdminId` + **both active and soft-deleted** `Tasks.AdminId` via `.IgnoreQueryFilters(["SoftDelete"])`, deletes all `TeamMemberships` for that Team, and clears `AssigneeId = null` on all open tasks).
  3. Build `UsersController.cs` + handlers: `GetUsersHandler.cs`, `CreateUserHandler.cs` (explicit `adminId` for SuperAdmin; auto-stamp for Admin), `ResetPasswordHandler.cs`.
  4. Build `TeamsController.cs` + handlers: `GetTeamsHandler.cs`, `CreateTeamHandler.cs`, `UpsertTeamMemberHandler.cs` (catch `409` on 2nd TeamLead), `RemoveTeamMemberHandler.cs` (in one transaction: deletes `TeamMembership` AND unassigns the user's open `Status != Done` tasks in that Team, broadcasting `TaskUpdated`).

* **Frontend:**
  1. Build `AdminManagementPage` (Super Admin) and `ReassignTeamModal`.
  2. Build `TeamManagementPage` (split-pane Teams + Members/Lead selector) and `CreateUserModal` (displays temp credentials to copy).

* **Exit Gate:** Admin A cannot see Admin B's teams/users (`404`); assigning a 2nd Team Lead returns `409 Conflict`; removing a member from a Team unassigns their open tasks in that Team; transferring a Team clears all old `TeamMemberships` and open task assignees.

### Phase 3: Task CRUD, Reassignment & Concurrency (Days 8–10)

**Goal:** Complete task lifecycle with `RowVersion` protection and Valid Assignee Pool enforcement.

* **Backend:**
  1. Register `TeamParticipant`, `TeamLeadOrHigher`, and `TaskAssigneeOnly` policies.
  2. Build shared `ValidAssigneePool` helper (Team roster + owning Admin + active SuperAdmin).
  3. Build `TasksController.cs` + handlers: `GetTeamTasksHandler.cs` (filter/sort/paginate), `CreateTaskHandler.cs`, `UpdateTaskHandler.cs` (handles details + reassignment; blocks `status`), `UpdateTaskStatusHandler.cs` (strict `TaskAssigneeOnly`).

* **Frontend:**
  1. Build Unified Task Hub (`TaskTablePage.tsx`) with status counters, filter bar, `"My Tasks"` toggle, and role-adaptive sidebar.
  2. Build `TaskFormModal.tsx` (Create / Edit / Reassign) and `StatusDropdown.tsx` (enabled only when `assigneeId === currentUser.id`).

* **Exit Gate:** Concurrent `PUT`/`PATCH` with stale `rowVersion` returns `409 Conflict`; Team Lead cannot `PATCH /status` on Bob's task (`403`).

### Phase 4: Optimistic UI & SignalR Live Sync (Days 11–12)

**Goal:** Zero-latency status updates with automatic rollback and live multi-user sync.

* **Backend:**
  1. Implement `TaskHub.cs` (`/hubs/tasks`) with server-side `team-{teamId}` group joining in `OnConnectedAsync` (rejecting users with `MustChangePassword == true`).
  2. Implement thread-safe `ConnectionTracker.cs` (`UserId -> HashSet<ConnectionId>`).
  3. Wire `IHubContext<TaskHub>` broadcasts (`TaskCreated`, `TaskUpdated`, `TaskDeleted`) into all Task write handlers (and `RemoveTeamMemberHandler`).

* **Frontend:**
  1. Wire TanStack Query `onMutate` / `onError` optimistic rollback + toast notifications in `StatusDropdown.tsx`.
  2. Build `signalr.ts` to patch TanStack Query cache in-place on incoming events without resetting table filters.
  3. Add `● Live` / `○ Reconnecting` indicator to top bar.

* **Exit Gate:** User A flips Status → User B sees the row update live in < 500ms with active filters untouched; simulated `409` rolls back cleanly.

### Phase 5: Soft Delete, Trash/Restore & Safe Deactivation (Days 13–14)

**Goal:** Safe data lifecycle with zero orphaned teams or ghost assignees.

* **Backend:**
  1. Add `DeleteTaskHandler.cs` (soft delete; block `Done` with `409`) to `TasksController`.
  2. Add `GetTaskTrashHandler.cs` (`.IgnoreQueryFilters(["SoftDelete"])`) and `RestoreTaskHandler.cs` (`AdminOrSuperAdmin`; auto-clear invalid `AssigneeId`) to `TasksController`.
  3. Add `DeactivateUserHandler.cs` and `DeactivateAdminHandler.cs`:
     - Block Admin deactivation (`409`) if owning any Teams **or** any active Standard Users (Super Admin must reassign Teams and deactivate active Standard Users first).
     - Block self-deactivation and last active Super Admin deactivation (`409`). If deactivating a Super Admin (>1 active), unassign their open tasks (`Status != Done`, `DeletedAt == null`) across all Teams.
     - Unassign open tasks (`Status != Done`) + drop **all** `TeamMemberships` rows for deactivated Members and Team Leads (preserving `Done` history).
     - Rotate `SecurityStamp` + evict cache + `Abort()` SignalR connections.

* **Frontend:**
  1. Add Soft-Delete confirmation modal (disable Delete on `Done` tasks).
  2. Build `TrashPage.tsx` (Admin/Super Admin only) with Restore action.
  3. Wire Deactivate actions with confirmation dialogs and error toasts.

* **Exit Gate:** Deactivating a Team Lead or Member immediately disconnects their WebSocket, removes their `TeamMemberships`, unassigns their `ToDo`/`InProgress` tasks, preserves `Done` tasks, and frees the Team Lead slot. Deactivating a Super Admin (>1 active) unassigns their open tasks across all Teams.

### Phase 6: Hardening & Verification (Day 15)

* Run end-to-end checklist against every acceptance criterion in `feature.md`.
* Verify SQL Server query plans use `IX_Tasks_Team_Status_DueDate` (covering index, no key lookups).
* Verify all `4xx` responses return valid RFC 9457 `ProblemDetails` and never leak `PasswordHash` or cross-Admin IDs.

## What to Avoid During Development

* **Avoid fat controllers:** Keep `[ApiController]` classes thin by delegating each action to its dedicated VSA handler.
* **Avoid building Frontend before locking Phase 0/1 Auth:** Cookie + CORS + CSRF misconfigurations are much harder to debug once 20 endpoints exist.
* **Avoid wiring SignalR before REST CRUD works:** Verify REST endpoints and `RowVersion` conflicts first, then layer SignalR cache patching on top.
* **Avoid skipping the `SuperAdmin` seeder:** Hardcoding a Super Admin ID in code creates lockout risk; seed a standard `Role = SuperAdmin` row instead.
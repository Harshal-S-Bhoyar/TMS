# PROJECT_RULES.md — TMS Monorepo

Single source of truth for **human developers** and **AI coding assistants** working on TMS (`src/TMS.Api/` and `src/TMS.Web/`).

> **Core Philosophy:** Code must be **beginner-friendly and immediately readable**. A developer should be able to open any file, read it top-to-bottom, and understand what it does without decoding clever abstractions, magic libraries, or complex styling.

---

## 1. Repository & Folder Layout

Keep the monorepo structure strict. Do not invent new top-level folders or move files out of their designated homes.

```text
/
├── PROJECT_RULES.md
├── docs/                          # Architecture, PRD, Data Models, Dev Plan (.md)
├── src/
│   ├── TMS.Api/                   # ASP.NET Core (.NET 10 LTS) REST API
│   │   ├── Program.cs
│   │   ├── Common/
│   │   │   ├── Auth/              # ICurrentUser.cs, CurrentUser.cs, AuthClaims.cs, UserRouteHelper.cs, SecurityStampValidator.cs, Policies.cs, ValidAssigneePool.cs, AllowDuringPasswordChangeAttribute.cs, MustChangePasswordFilter.cs, PasswordRules.cs
│   │   │   ├── Data/
│   │   │   │   ├── AppDbContext.cs
│   │   │   │   ├── DesignTimeDbContextFactory.cs
│   │   │   │   ├── SuperAdminSeeder.cs
│   │   │   │   ├── Entities/      # Enums.cs, User.cs, Team.cs, TeamMembership.cs, TaskItem.cs, PasswordResetOtp.cs
│   │   │   │   └── Migrations/
│   │   │   ├── Email/             # IEmailSender.cs, BrevoEmailSender.cs, OtpEmailQueue.cs, OtpEmailWorker.cs
│   │   │   ├── Errors/            # Result.cs, ApiControllerBase.cs, GlobalExceptionHandler.cs, AntiforgeryProblemDetailsFilter.cs
│   │   │   └── Realtime/          # TaskHub.cs, ConnectionTracker.cs
│   │   ├── DTOs/                  # Shared top-level DTOs grouped by feature
│   │   │   ├── Auth/
│   │   │   ├── SuperAdmin/
│   │   │   ├── Users/
│   │   │   ├── Teams/
│   │   │   └── Tasks/
│   │   └── Features/              # Thin [ApiController] + VSA *Handler.cs files (incl. Users/AdminResetPasswordHandler.cs, Teams/GetTeamMembersHandler.cs)
│   │       ├── Auth/
│   │       ├── SuperAdmin/
│   │       ├── Users/
│   │       ├── Teams/
│   │       └── Tasks/
│   └── TMS.Web/                   # React 19 + TypeScript (Vite)
│       └── src/
│           ├── main.tsx, App.tsx
│           ├── types/api.ts       # Plain TypeScript interfaces mirroring backend DTOs
│           ├── lib/               # apiClient.ts, generatePassword.ts, signalr.ts
│           ├── components/        # DashboardLayout.tsx, CredentialsCard.tsx, TempPasswordField.tsx, ResetPasswordModal.tsx
│           ├── components/ui/     # Plain shadcn/ui primitives (button, badge, dialog, input, select, table)
│           ├── features/          # auth/, super-admin/, teams/, tasks/
│           └── __tests__/         # Mirrored test tree (Vitest + RTL + MSW)
└── tests/
    └── TMS.Api.Tests/             # xUnit tests running against local SQL Server (TMS_Test)
```

---

## 2. Non-Negotiable Architecture & Security Invariants

Never break these rules. Every backend handler, query, and frontend screen must respect them.

* **Strict Admin Scope Isolation:** Every Admin owns an isolated scope of Teams, Users, and Tasks.
* **Return `404`, Never `403`, for Cross-Silo Resources:** If a resource belongs to another Admin silo, return `404 Not Found` to prevent ID enumeration.
* **Named Query Filters (`"Admin"` and `"SoftDelete"`):**
  * **NEVER** call bare `.IgnoreQueryFilters()`.
  * On Trash and Restore endpoints, call **only** `.IgnoreQueryFilters(["SoftDelete"])` so `"Admin"` remains active.
* **Strict Assignee-Only Status Updates:** Only `Task.AssigneeId == CurrentUserId` (combined with `TeamParticipant`) may change a task's status via `PATCH /api/teams/{teamId}/tasks/{taskId}/status`.
  * **NEVER** allow `status` updates inside `PUT /api/teams/{teamId}/tasks/{taskId}`.
* **Soft-Delete & Done Protection:**
  * Deleting a `Done` task must return `409 Conflict`.
  * Deleting non-`Done` tasks sets `DeletedAt` and `DeletedById`. Only Admin (own silo) or SuperAdmin may view Trash or Restore.
* **Single SuperAdmin:** SQL Server enforces at most one `SuperAdmin` row via filtered unique index `UX_Users_SingleSuperAdmin` (`WHERE [Role] = 'SuperAdmin'`).
* **Valid Assignee Pool (Role-Scoped):** `SuperAdmin` users are never assignable (`422`) or returned by `GET /api/teams/{teamId}/assignees`. Default assignees allow active members of that team for `Standard` callers (`TeamLead` and `Member`), and add the team's active owning `Admin` for `Admin` and `SuperAdmin` callers. `?forFilter=true` returns active members and the owning `Admin` for all team participants. Any other `AssigneeId` returns `422 Unprocessable Entity`.
* **Safe User Deactivation:** Deactivating a user must unassign their open tasks, remove team memberships, rotate `SecurityStamp`, evict `IMemoryCache`, and call `ConnectionTracker.AbortUserConnections(userId)`.
* **Safe Admin Deactivation:** Block with `409 Conflict` if `teamCount > 0` or `activeUserCount > 0`. SuperAdmin must reassign orphaned teams and deactivate active Standard Users first.
* **Forced Password Change:** While `MustChangePassword == true`, all non-auth endpoints return `403 Forbidden` (`PASSWORD_CHANGE_REQUIRED`).
* **CORS, Cookies & CSRF:**
  * CORS whitelists the exact frontend origin with `.AllowCredentials()`.
  * Cookie settings: `HttpOnly = true`, `SecurePolicy = Always`, `SameSite = Lax`, 8-hour sliding expiration.
  * Every `POST`, `PUT`, `PATCH`, and `DELETE` requires `X-CSRF-TOKEN` (fetched from `GET /api/auth/antiforgery` with explicit `Cookie.SameSite = SameSiteMode.Lax` overriding ASP.NET Core's `Strict` default; clear and refetch via `refreshCsrfToken()` after Login and Logout) and `credentials: "include"`.
* **Real-Time Broadcasts (`/hubs/tasks`):** Auto-join authorized `team-{teamId}` groups in `OnConnectedAsync`. Emit only the locked events: `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, `TaskDeleted({ taskId, teamId })`.

---

## 3. Backend Rules — ASP.NET Core (.NET 10) & EF Core 10

### 3.1 Beginner-Friendly C# Style
* **DO** use explicit constructors and `private readonly` fields prefixed with `_` (e.g., `private readonly AppDbContext _db;`).
* **DO NOT** use primary constructors on controllers, handlers, or services.
* **DO** wrap every `if`, `else`, `for`, `foreach`, and `while` body in `{ }` braces—even single-line statements.
* **DO** use early `return` statements to keep nesting flat (max 2 levels of indentation inside a method).
* **DO NOT** write nested or chained ternary operators (`a ? b : c ? d : e`). Use plain `if`/`else`.
* **DO** write explicit variable types everywhere unless the right-hand side visibly spells out the type:
  * **Allowed:** `var task = new TaskItem();`
  * **Required:** `TaskItem? task = await _db.Tasks.FirstOrDefaultAsync(..., ct);`
* **DO NOT** write long chained LINQ pipelines or multi-line expression-bodied methods (`=>`). Break complex queries into clearly named intermediate variables.
* **DO** store and return all timestamps in UTC using `DateTimeOffset` (`DateTimeOffset.UtcNow`).

### 3.2 Naming Conventions

| Item | Convention | Example |
| :--- | :--- | :--- |
| Controllers | `<PluralFeature>Controller.cs` | `TasksController.cs`, `UsersController.cs` |
| VSA Handlers | `<Verb><Noun>Handler.cs` | `CreateTaskHandler.cs`, `RestoreTaskHandler.cs` |
| Handler Method | Always `HandleAsync` | `Task<Result<TaskDto>> HandleAsync(..., CancellationToken ct)` |
| Request DTOs | `<Verb><Noun>Request.cs` in `DTOs/<Feature>/` | `DTOs/Tasks/CreateTaskRequest.cs` |
| Response DTOs | `<Noun>Dto.cs` in `DTOs/<Feature>/` | `DTOs/Tasks/TaskDto.cs`, `DTOs/Tasks/DeletedTaskDto.cs` |
| Entities | Singular PascalCase in `Common/Data/Entities/` | `User.cs`, `Team.cs`, `TeamMembership.cs`, `TaskItem.cs` |
| Private Fields | `_camelCase` | `_db`, `_logger`, `_hubContext` |
| Local Variables / Params | `camelCase` | `teamId`, `currentUserId` |

### 3.3 Vertical Slice Architecture (VSA) Anatomy
* **Thin Controllers Only:** Controllers handle routing, `[Authorize(Policy = "...")]`, model binding, and calling `ToActionResult(result)`. Zero business logic or `AppDbContext` calls inside controllers.
* **Per-Action Handler Injection:** Inject the single required handler directly into each controller action using `[FromServices]`:
  ```csharp
  [HttpPost]
  [Authorize(Policy = Policies.TeamLeadOrHigher)]
  public async Task<IActionResult> CreateTask(
      Guid teamId,
      [FromBody] CreateTaskRequest request,
      [FromServices] CreateTaskHandler handler,
      CancellationToken ct)
  {
      Result<TaskDto> result = await handler.HandleAsync(teamId, request, ct);
      return ToActionResult(result, StatusCodes.Status201Created);
  }
  ```
* **No Cross-Slice Coupling:** Handlers must not call other handlers. Slices share only `AppDbContext`, `Common/` helpers, `Entities/`, and `DTOs/`.
* **No MediatR & No Repository Pattern:** Inject `AppDbContext` directly into handlers.
* **Pass `CancellationToken ct`:** Every `HandleAsync` method accepts `CancellationToken ct` and passes it to all EF Core and SignalR async calls.

### 3.4 Error Handling & Validation
* **Expected Business Errors (`Result<T>`):** Handlers return `Result<T>` (in `Common/Errors/Result.cs`) for all expected outcomes (`400`, `404`, `409`, `422`).
  * **DO NOT** throw exceptions for normal business rule failures.
* **Unexpected Failures (`GlobalExceptionHandler`):** Reserve `GlobalExceptionHandler` strictly for unhandled `500` errors, `DbUpdateConcurrencyException` (mapped to `409 Conflict` `ProblemDetails`), direct `SqlException` and unique-index `DbUpdateException` (SQL Server `2601`/`2627` mapped to `409 Conflict`), and SQL Server `1205` deadlocks (mapped to `409 Conflict`).
* **Input Validation (No FluentValidation):**
  * Put basic shape rules (`[Required]`, `[MaxLength]`, `[EmailAddress]`) on Request DTOs in `DTOs/` so `[ApiController]` automatically returns `400 ProblemDetails`.
  * Write explicit, readable `if` checks inside Handlers returning `Result.Fail(422, ...)` or `Result.Fail(409, ...)` for domain and database rules.
* **Manual Mapping Only:** Map entities to DTOs manually using `new TaskDto { ... }` inside LINQ `.Select(...)` or a simple private helper method. **DO NOT** install AutoMapper or Mapster.

### 3.5 EF Core 10, SQL Server & Enums
* **Schema Configuration Location:** Keep all Fluent API mappings (keys, max lengths, relationships, filtered unique indexes, `RowVersion`, Named Query Filters) directly inside `AppDbContext.OnModelCreating`.
* **Enums as Strings Everywhere:** Store all enums (`SystemRole`, `WorkStatus`, `TaskPriority`, `TeamRole`) as `nvarchar(32)` in SQL Server (via `.HasConversion<string>().HasMaxLength(32)`) and serialize them as strings in JSON (e.g., `"TeamLead"`, `"InProgress"`).
* **Primary Keys:** Always generate new entity IDs with `Guid.CreateVersion7()`.
* **Read Queries:** Always use `.AsNoTracking()` on read-only queries and project directly into DTOs with `.Select(...)`. **NEVER** return EF Core entity classes from controllers.

---

## 4. Frontend Rules — React 19, TypeScript & Vite

### 4.1 Beginner-Friendly React & TypeScript Style
* **Named Function Components Only:** Always declare components as `export function TaskTablePage(...)`.
  * **DO NOT** use `React.FC` or `const MyComponent = () => ...` for components.
  * **DO NOT** use default exports (except `App.tsx` if required by Vite entry).
* **Reusable Components:** Build role routes over shared reusable components (`DashboardLayout`, `TeamManagementPage`, `StandardWorkspace`, `ResetPasswordModal`). Do not recreate a dashboard per role.
* **Plain TypeScript Interfaces:** Define all props and API payloads in `src/types/api.ts` (or top of the component file for local props) using plain `interface`.
  * **DO NOT** use `any`.
  * **DO NOT** use complex nested utility generics (e.g., `Omit<Pick<Record<...>, ...>>`). Write clear, explicit interfaces instead.
* **Flat JSX with Early Returns:** Handle `isLoading`, `error`, and empty states with simple `if (...) return (...)` blocks at the top of the component. **DO NOT** write chained ternaries inside JSX.
* **Component Size Ceiling:** Keep components under ~150 lines. Split obvious sections (like modals, rows, or toolbars) into separate components in the same feature folder.

### 4.2 Naming Conventions

| Item | Convention | Example |
| :--- | :--- | :--- |
| Components / Pages | `PascalCase.tsx` | `TaskTablePage.tsx`, `TaskFormModal.tsx` |
| Custom Hooks | `use<Name>.ts` | `useCurrentUser.ts`, `useTeamTasks.ts` |
| Library / Utility Files | `camelCase.ts` | `apiClient.ts`, `signalr.ts` |
| Feature Folders | `kebab-case` | `features/super-admin/`, `features/tasks/` |
| Test Files | Mirrored in `src/__tests__/` as `*.test.tsx` / `*.test.ts` | `src/__tests__/features/tasks/TaskTablePage.test.tsx` |

### 4.3 Brand Kit & Plain Styling Ceiling
* **Brand Kit (Mandatory):** Always use `Documents/TMS_brand_kit.html` for all frontend development (seed/tonal/status colors, `Space Grotesk` + `Inter` typography, card/chip/pill-button shapes, 4 dp grid, and `Material Symbols Rounded` icons).
* **DO** use `shadcn/ui` primitives (`Button`, `Input`, `Dialog`, `Select`, `Table`, `Badge`) styled with the `Documents/TMS_brand_kit.html` tokens and basic Tailwind layout/spacing classes (`flex`, `items-center`, `justify-between`, `gap-4`, `p-4`, `text-sm`, `border`, `rounded`).
* **DO NOT** add Framer Motion, custom CSS keyframe animations, complex CSS grids, custom SVG illustrations, or deeply nested `className` ternaries.

### 4.4 API Client, State & Forms
* **Single `fetch` Wrapper (`src/lib/apiClient.ts`):**
  * All HTTP calls must go through `apiClient.ts`. **NEVER** call raw `fetch` directly inside React components.
  * **DO NOT** install `axios`.
  * `apiClient.ts` automatically sends `credentials: "include"`, attaches `X-CSRF-TOKEN` on `POST`/`PUT`/`PATCH`/`DELETE`, parses `ProblemDetails`, and redirects on `401` or `403 PASSWORD_CHANGE_REQUIRED`.
* **State Management:**
  * Use **TanStack Query v5** for all server state, caching, and optimistic status rollbacks.
  * Use plain React `useState` for local UI state (open modals, filter inputs, form fields).
  * **DO NOT** install Redux, Zustand, Jotai, or create unnecessary React Context providers.
* **Forms (Plain `useState` Only):**
  * Build forms with plain `useState`, simple `if` validation in `handleSubmit`, and render server `ProblemDetails` error messages cleanly.
  * **DO NOT** install `react-hook-form`, `formik`, or `zod`.

---

## 5. Logging, Comments & Code Hygiene

### 5.1 Logging
* **Backend:** Always use `ILogger<T>` with structured message templates:
  * **DO:** `_logger.LogInformation("Task {TaskId} created in team {TeamId}", task.Id, teamId);`
  * **DO NOT** use `Console.WriteLine` or `$""` string interpolation inside log calls.
* **Frontend:** **DO NOT** commit `console.log` statements. Only `console.error` is allowed inside `apiClient.ts` and `signalr.ts` error handlers.
* **Zero Secrets in Logs:** Never log passwords, password hashes, `SecurityStamp`, cookies, CSRF tokens, `Brevo:ApiKey`, plaintext OTPs, or reset tokens.

### 5.2 Comments ("Why, Not What")
* **DO NOT** write obvious comments that restate the code (e.g., `// Loop through tasks`).
* **DO** write a brief one-line signpost comment above non-obvious business invariants:
  * `// Keep "Admin" filter active; only bypass "SoftDelete" when reading Trash`
  * `// Strict rule: only the current assignee can update task status`
* **DO NOT** leave commented-out dead code in committed files. Delete it—Git tracks history.

---

## 6. Testing Rules (Full-Stack Automated)

All tests must follow strict **Arrange / Act / Assert** structure with clear names (`Method_Scenario_ExpectedResult`).

### 6.1 Backend (`tests/TMS.Api.Tests/` — xUnit)
* Run integration and handler tests against a dedicated local SQL Server database (`TMS_Test`) with real EF Core migrations applied.
* **DO NOT** substitute SQLite In-Memory—tests must verify real SQL Server `RowVersion` concurrency tokens, `nvarchar(32)` enums, Named Query Filters, and the filtered unique index enforcing 1 `TeamLead` per team.
* Every security and domain invariant must have automated test coverage:
  * Cross-silo isolation returns `404` (including on Trash/Restore endpoints).
  * `TaskAssigneeOnly` blocks non-assignees (even Admin/SuperAdmin/TeamLead) with `403`.
  * Deleting a `Done` task returns `409`; soft-deleting non-`Done` tasks hides them from normal queries.
  * Safe deactivation unassigns open tasks, drops memberships, and invalidates `SecurityStamp`.
  * Stale `RowVersion` returns `409 Conflict`.

### 6.2 Frontend (`src/TMS.Web/src/__tests__/` — Vitest + RTL + MSW)
* Mirror the `src/` folder structure inside `src/__tests__/`.
* Every React page and custom hook must have a corresponding test file.
* Use **MSW (`msw`)** to intercept HTTP API requests cleanly—test real component rendering, optimistic status updates/rollbacks, `ProblemDetails` error display, and `401`/`403` redirects without mocking internal implementation details.

---

## 7. Git, Secrets & EF Migrations

* **Secrets & Local Config:**
  * **NEVER** commit real connection strings, seed SuperAdmin passwords, Brevo API keys (`Brevo:ApiKey`, `Brevo:SenderEmail`), or `.env` files.
  * For local **Development** only: `Brevo_Api_Key` / `Brevo__SenderEmail` / `Brevo__SenderName` load from gitignored `src/TMS.Api/.env` (allowlisted `LoadDevBrevoEnvFile` in `Program.cs`, never overriding existing env vars/config) and `Seed:SuperAdminEmail` / `Seed:SuperAdminPassword` load from gitignored `src/TMS.Api/appsettings.Development.json`. Production uses process environment variables (`Brevo__ApiKey`, etc.). Never put Brevo keys in `src/TMS.Web/.env*`.
  * Store frontend local URLs in gitignored `.env.local`.
  * Keep safe `appsettings.Example.json` and `.env.example` templates committed.
* **EF Core Migrations:**
  * Use descriptive PascalCase names (e.g., `InitialSchema`, `AddTaskSoftDeleteFields`).
  * **NEVER** manually edit an already-applied migration.
  * Keep migration commits separate from unrelated code refactoring.
* **Branches & Commits:**
  * Work on short-lived feature branches (e.g., `task-trash`, `fix-auth`).
  * Use short, plain-English commit messages (e.g., `"Add task trash"`, `"Fix auth"`, `"Update task status"`)—do **not** use `feat(scope):` prefixes.

---

## 8. AI Assistant Guardrails & Definition of Done

Any AI assistant working in this repository **must** follow these rules:

1. **Plan Before Multi-File Edits:** Whenever a task touches **3 or more files**, display a brief list of files to be created/modified and wait for confirmation before writing code.
2. **No Unapproved Packages:** Never install new NuGet or npm packages (e.g., MediatR, AutoMapper, FluentValidation, Axios, Zod, Zustand, Redux, Framer Motion) without explicit user approval.
3. **Respect Locked Contracts:** Never alter locked API routes, HTTP status codes, SignalR event names, enum strings, or database schema rules without explicit approval.
4. **Stay Scoped:** Never refactor or reformat unrelated files outside the requested vertical slice or bug fix.
5. **Ask, Don't Guess:** If a requirement conflicts with `docs/` or `PROJECT_RULES.md`, stop and ask before implementing.
6. **Definition of Done (Verify Before Claiming Complete):** Before marking any task done, verify the relevant checks pass with zero errors and confirm no Section 2 invariants were broken:
   * Backend: `dotnet build` and `dotnet test`
   * Frontend: `npx tsc --noEmit`, `npm run test`, and `npm run build`
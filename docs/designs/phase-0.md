# TMS Phase 0 Design Spec — Project Scaffolding & Core Infrastructure

## 1. Grounding & Current State
- Greenfield repository: `code-review-graph` reports zero TMS application code (`src/` and `tests/` do not exist yet).
- Verified local tooling: `.NET 10.0.302`, `dotnet-ef 10.0.9` (global), `Node v24.14.1`, `npm 11.21.3`, SQL Server default instance (`MSSQLSERVER` on `localhost`), `openspec` CLI.
- Baseline documents synced with Phase 0: [project_context.md](../../project_context.md), [project_rules.md](../../Documents/project_rules.md), [data_models_and_er_diagrams.md](../../Documents/data_models_and_er_diagrams.md), [architecture_decisions_and_folder_structure.md](../../Documents/architecture_decisions_and_folder_structure.md), [development_plan.md](../../Documents/development_plan.md), [GATES.md](../../GATES.md).

## 2. Locked Design Decisions

### 2.1 Dev Origin & Cookie Topology (`B1` — Resolved)
- **Selected: Option B — Both HTTPS.** Vite runs on `https://localhost:5173` (via `@vitejs/plugin-basic-ssl`; `localhost` ports are same-site); API runs on `https://localhost:7001` (HTTPS-only `launchSettings.json` profile so HTTP redirects never break CORS `OPTIONS` preflight; run `dotnet dev-certs https --trust` for the API cert).
- Why not `http://localhost:5173`: mixed scheme (`http://` → `https://`) is cross-site under Schemeful Same-Site, so browsers drop `SameSite=Lax` cookies on `POST`/`PUT`/`PATCH`/`DELETE`.
- Why not Vite `server.proxy`: proxy hides cross-port CORS failures during local browser development.
- Option B preserves `HttpOnly = true`, `SecurePolicy = CookieSecurePolicy.Always`, `SameSite = SameSiteMode.Lax`, and cross-port CORS verification (`https://localhost:5173` → `https://localhost:7001`).

### 2.2 Named Query Filter Placement (`B2`)
- `"Admin"` filter applies to **`Team` and `TaskItem` only** (NOT `User` or `TeamMembership`).
  - Prevents `.Include(t => t.Assignee)` from returning `null` when a `SuperAdmin` holds a task viewed by an `Admin` or `Standard` user.
  - Eliminates needing `.IgnoreQueryFilters()` on auth, `SecurityStamp`, and `SuperAdminSeeder` queries (`project_rules.md` §2 forbids bare `.IgnoreQueryFilters()`).
  - Phase 2–4 handlers MUST explicitly scope all direct `Users` and `TeamMemberships` queries by `AdminId` or `Team`.
- Filter expressions use `const` names on `AppDbContext` (`AdminFilter = "Admin"`, `SoftDeleteFilter = "SoftDelete"`):
  - `"Admin"`:
    ```csharp
    x => _currentUser.IsAuthenticated &&
         (_currentUser.Role == SystemRole.SuperAdmin ||
          (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId))
    ```
    *(fail-closed: unauthenticated callers get 0 rows instead of bypassing via role or matching `null == null`)*
  - `"SoftDelete"` (on `TaskItem`): `x.DeletedAt == null`

### 2.3 Design-Time EF & Startup Seeding (`B4`)
- Add `src/TMS.Api/Common/Data/DesignTimeDbContextFactory.cs` (passing a private stub `ICurrentUser` returning unauthenticated/`null` to `AppDbContext(options, currentUser)`) so `dotnet ef migrations add` / `script` work without executing `Program.cs` startup seeding or failing on runtime-only config (`Cors:AllowedOrigin`, `Seed:*`).
- In `Program.cs`, add `public partial class Program { }` at the bottom for `WebApplicationFactory<Program>`, and guard migrations and seeding with `if (app.Environment.IsDevelopment())` only: run `await db.Database.MigrateAsync()` then `await SuperAdminSeeder.SeedAsync(db, app.Configuration, logger)`.
- `SuperAdminSeeder` checks `string.IsNullOrWhiteSpace(email) || string.IsNullOrWhiteSpace(password)` (logs `Warning` and returns without throwing if unset), checks `await db.Users.AnyAsync(u => u.Role == SystemRole.SuperAdmin, ct)` (no `.IgnoreQueryFilters()`), normalizes email with `.Trim().ToLowerInvariant()`, hashes password with `PasswordHasher<User>` (available via `Microsoft.AspNetCore.App`; verify during build), sets `MustChangePassword = true`, and never logs passwords.

## 3. Exact Interfaces & Contracts

### 3.1 `ICurrentUser` & `CurrentUser` (2 files: `ICurrentUser.cs`, `CurrentUser.cs`)
```csharp
public interface ICurrentUser
{
    Guid? UserId { get; }
    Guid? AdminId { get; }
    SystemRole? Role { get; }
    bool IsAuthenticated { get; }
}
```
- DI registration: `builder.Services.AddHttpContextAccessor();` and `builder.Services.AddScoped<ICurrentUser, CurrentUser>();`.
- Claim types (locked for Phase 1): `ClaimTypes.NameIdentifier` (`UserId`), `ClaimTypes.Role` (`Role`), `"admin_id"` (`AdminId`).
- Resolution rules:
  - `HttpContext == null` or unauthenticated: all nullable properties return `null`, `IsAuthenticated == false`.
  - `Role == SystemRole.Admin`: `AdminId` returns `UserId` (`Users.AdminId` is `null` in SQL Server).
  - `Role == SystemRole.Standard`: parses `"admin_id"`; if missing or invalid GUID, returns `null` (fail-closed, 0 rows returned by `"Admin"` filter).
  - `Role == SystemRole.SuperAdmin`: `AdminId` is `null` (bypassed by `Role == SystemRole.SuperAdmin` clause).

### 3.2 `Result` & `Result<T>` (`src/TMS.Api/Common/Errors/Result.cs`)
- `Result`: `bool IsSuccess`, `int StatusCode`, `string? Error`, static `Ok(int statusCode = 200)` and `Fail(int statusCode, string error)`.
- `Result<T> : Result`: `T? Value`, static `Ok(T value, int statusCode = 200)` and `public new static Result<T> Fail(int statusCode, string error)`.
- Note: `BaseApiController` / `ToActionResult(result)` is deferred to Phase 1 (only `AuthController.GetAntiforgery` exists in Phase 0).

### 3.3 `GlobalExceptionHandler` & `AntiforgeryProblemDetailsFilter`
- `src/TMS.Api/Common/Errors/GlobalExceptionHandler.cs` (`IExceptionHandler`):
  - `DbUpdateConcurrencyException` → `409 Conflict`, `application/problem+json` (`title: "Concurrency conflict"`, `detail: "The record was modified by another request. Reload and retry."`, `status: 409`).
  - Unique-index `DbUpdateException` (`SqlException.Number` is `2601` or `2627`) → `409 Conflict`, `application/problem+json` (`title: "Duplicate record conflict"`, `detail: "A record with the same unique value already exists."`, `status: 409`). Prevents `500` on `UX_TeamMemberships_OneLeadPerTeam` / email / team-name race conditions.
  - Any other unhandled exception → `500 Internal Server Error`, `application/problem+json` (`title: "An unexpected error occurred"`, `status: 500`, **no stack trace or exception message** in response).
- `src/TMS.Api/Common/Errors/AntiforgeryProblemDetailsFilter.cs` (`IAlwaysRunResultFilter`):
  - Converts `IAntiforgeryValidationFailedResult` into `400 Bad Request`, `application/problem+json` (`title: "Invalid or missing CSRF token"`, `status: 400`).

### 3.4 `Program.cs` Middleware & Services Order
1. `AddControllersWithViews()` with `JsonStringEnumConverter`, global `AutoValidateAntiforgeryTokenAttribute`, and `AntiforgeryProblemDetailsFilter` *(required because `AutoValidateAntiforgeryTokenAuthorizationFilter` is internal and registered by `AddControllersWithViews()`).*
2. `AddSignalR().AddJsonProtocol(...)` with `JsonStringEnumConverter`.
3. `AddDbContext<AppDbContext>(...)` using `ConnectionStrings:DefaultConnection`.
4. `AddHttpContextAccessor()` and `AddScoped<ICurrentUser, CurrentUser>()`.
5. `AddAntiforgery(...)`: `HeaderName = "X-CSRF-TOKEN"`, `Cookie.HttpOnly = true`, `Cookie.SecurePolicy = CookieSecurePolicy.Always`, `Cookie.SameSite = SameSiteMode.Lax` *(explicitly set because ASP.NET Core defaults antiforgery cookie to `SameSite=Strict`)*.
6. `AddCors(...)`: fail-fast throw if `Cors:AllowedOrigin` is missing/whitespace (only when `!EF.IsDesignTime`, though `DesignTimeDbContextFactory` also bypasses `Program.cs`); use `options.AddDefaultPolicy(p => p.WithOrigins(allowedOrigin).AllowAnyHeader().AllowAnyMethod().AllowCredentials())` so parameterless `UseCors()` applies it.
7. `AddExceptionHandler<GlobalExceptionHandler>()` and `AddProblemDetails()`.
8. Middleware order: `UseExceptionHandler()` → `UseRouting()` → `UseCors()` → `UseAuthorization()` → `UseAntiforgery()` → `MapControllers()` *(note: `UseAuthentication()` added in Phase 1 before `UseAuthorization()`; HTTPS-only `launchSettings.json` URL avoids HTTP→HTTPS redirect breaking CORS `OPTIONS` preflight)*.

### 3.5 `AuthController` (`GET /api/auth/antiforgery` only)
- Route: `[Route("api/auth")]`, `[HttpGet("antiforgery")]`, `[AllowAnonymous]`, `[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]`.
- Calls `IAntiforgery.GetAndStoreTokens(HttpContext)` and returns `200 OK` with `AntiforgeryTokenDto { Token = tokens.RequestToken ?? string.Empty }` (serialized as `{ "token": "..." }`).

### 3.6 `apiClient.ts` (`src/TMS.Web/src/lib/apiClient.ts`)
- Base URL env var: `VITE_API_URL` (defined in `.env.example` / `.env.local` as `https://localhost:7001`).
- Exports:
  ```ts
  export interface ApiError {
    status: number;
    title: string;
    detail?: string;
    code?: string;
  }

  export interface ApiRequestOptions extends Omit<RequestInit, "body"> {
    body?: unknown;
  }

  export async function refreshCsrfToken(): Promise<string>;
  export async function apiRequest<T>(path: string, options?: ApiRequestOptions): Promise<T>;
  ```
- Behavior:
  - Always sends `credentials: "include"`.
  - Auto-serializes non-`FormData` object bodies as JSON with `Content-Type: application/json`.
  - For `POST`, `PUT`, `PATCH`, `DELETE`: caches CSRF token in memory; uses a shared in-flight `csrfPromise` so concurrent mutating calls issue only one `GET /api/auth/antiforgery` request (prevents cookie overwrite race). Attaches `X-CSRF-TOKEN`.
  - `refreshCsrfToken()` clears cached token and fetches a fresh one (**must be called after Login and Logout** because ASP.NET Core binds the CSRF token to user identity; a pre-login token fails `400` post-login).
  - Parses RFC 9457 `ProblemDetails` JSON (`status`, `title`, `detail`, `code`) and throws `ApiError`.
  - Redirect handling without a router in Phase 0: checks `401` (navigates to `/login` only if not already there via optional callback or `window.location.assign`) and `403` where `error.code === "PASSWORD_CHANGE_REQUIRED"` (navigates to `/change-password`). Exported callback setter or simple `if` guard keeps Phase 0 testable in Vitest without breaking `window.location`.

### 3.7 EF Core 10 Schema (`AppDbContext.cs`)
Full schema matches [data_models_and_er_diagrams.md](../../Documents/data_models_and_er_diagrams.md) §1–§4:
- Table names: `Users`, `Teams`, `TeamMemberships`, explicit `.ToTable("Tasks")` for `TaskItem`.
- Primary keys: `.ValueGeneratedNever()` on `User.Id`, `Team.Id`, `TaskItem.Id` (`Guid.CreateVersion7()`); composite PK `.HasKey(x => new { x.TeamId, x.UserId })` on `TeamMembership`.
- `SecurityStamp`: `Guid.NewGuid()` (not `CreateVersion7()`).
- Boolean defaults: C# property initializers (`= true;`) — avoid EF `.HasDefaultValue(true)`.
- Column max lengths: `Users.Email` (`256`), `Users.PasswordHash` (`512`), `Teams.Name` (`100`), `Tasks.Title` (`200`), `Tasks.Description` (`2000`, nullable).
- String enums (`.HasConversion<string>().HasMaxLength(32)`): `User.Role`, `TeamMembership.Role`, `TaskItem.Status`, `TaskItem.Priority`.
- Timestamps: `DateTimeOffset` (UTC via `DateTimeOffset.UtcNow`).
- Concurrency: `.IsRowVersion()` on `TaskItem.RowVersion`.
- All 9 FK delete behaviors: `DeleteBehavior.Cascade` ONLY on `Team -> TeamMemberships`; `DeleteBehavior.Restrict` on the other 8 FKs (`User.Admin`, `Team.Admin`, `TaskItem.Admin`, `TeamMembership.User`, `TaskItem.Team`, `TaskItem.Assignee`, `TaskItem.CreatedBy`, `TaskItem.DeletedBy`).
- All 7 indexes (see [data_models_and_er_diagrams.md](../../Documents/data_models_and_er_diagrams.md) §4 for exact `INCLUDE` columns): `UX_Users_Email`, `IX_Users_AdminId_IsActive`, `UX_Teams_AdminId_Name`, `UX_TeamMemberships_OneLeadPerTeam` (`WHERE [Role] = 'TeamLead'`), `IX_TeamMemberships_UserId` (`INCLUDE ([Role])`), `IX_Tasks_Team_Status_DueDate` (`WHERE DeletedAt IS NULL`), `IX_Tasks_Assignee_Status` (`WHERE AssigneeId IS NOT NULL AND DeletedAt IS NULL`).

## 4. Pinned Dependencies & Brand Kit Notes
- **Backend NuGet (`TMS.Api`):** `Microsoft.EntityFrameworkCore.SqlServer` (`10.*`), `Microsoft.EntityFrameworkCore.Design` (`10.*`, `PrivateAssets="all"`). Skip `Microsoft.EntityFrameworkCore.Tools` (`dotnet-ef 10.0.9` already global).
- **Backend Test NuGet (`TMS.Api.Tests`):** `xunit`, `xunit.runner.visualstudio`, `Microsoft.NET.Test.Sdk`, `Microsoft.AspNetCore.Mvc.Testing` (`10.*`, for antiforgery filter `POST` test without adding fake production routes).
- **Frontend npm (`src/TMS.Web`):**
  - Runtime: `@tanstack/react-query@5.108.9`, `@tanstack/react-table@9.3.3` *(note for Phase 3: v9 replaces `useReactTable` with `useTable` + `tableFeatures`, `table.store.state`, `sortFn`, `createColumnHelper<TFeatures, TData>()`)*, `@microsoft/signalr@10.0.11` (valid npm version matching `.NET 10 LTS`).
  - Dev: `tailwindcss@4.3.5`, `@tailwindcss/vite`, `@vitejs/plugin-basic-ssl`, `vitest`, `@testing-library/react`, `@testing-library/jest-dom`, `jsdom`, `msw@2` (avoid `msw@3` breaking changes).
  - `cn()` helper in `src/TMS.Web/src/lib/utils.ts`: zero-dep 1-line `classes.filter(Boolean).join(" ")` (no `clsx` or `tailwind-merge`).
- **Brand Kit (`Documents/TMS_brand_kit.html`):** Port `--md-sys-color-*`, typography (`Space Grotesk`, `Inter`, `Material Symbols Rounded`), shapes, and **only the 3 locked TMS status tokens** (`todo`, `inprogress`, `done`) + locked priorities (`Low`, `Medium`, `High`). Do NOT import `InReview`, `Blocked`, or `Urgent`/`Normal`.
- **Config templates:**
  - `src/TMS.Api/appsettings.Example.json` includes placeholder keys: `ConnectionStrings:DefaultConnection`, `Cors:AllowedOrigin`, `Seed:SuperAdminEmail`, `Seed:SuperAdminPassword`.
  - `src/TMS.Web/.env.example` includes `VITE_API_URL=https://localhost:7001`.

## 5. File-by-File Inventory
| Path | Purpose |
|---|---|
| `TMS.slnx` | Root .NET 10 solution linking `TMS.Api` and `TMS.Api.Tests` |
| `.gitignore` | Excludes `appsettings.Development.json`, `.env.local`, `bin/`, `obj/`, `node_modules/`, `dist/` |
| `src/TMS.Api/TMS.Api.csproj` | Web API project (`net10.0`) + EF Core 10 packages |
| `src/TMS.Api/Program.cs` | DI, JSON string enums, CORS, antiforgery, exception handler, dev migrate/seed |
| `src/TMS.Api/Properties/launchSettings.json` | HTTPS-only `https://localhost:7001`, `ASPNETCORE_ENVIRONMENT=Development` |
| `src/TMS.Api/appsettings.json` | Safe base config (`ConnectionStrings:DefaultConnection`, `Cors:AllowedOrigin`) |
| `src/TMS.Api/appsettings.Example.json` | Template with all 4 keys using placeholder values |
| `src/TMS.Api/Common/Auth/ICurrentUser.cs` | Read-only nullable `ICurrentUser` interface |
| `src/TMS.Api/Common/Auth/CurrentUser.cs` | Claims-backed `CurrentUser` with fail-closed `AdminId` |
| `src/TMS.Api/Common/Errors/Result.cs` | `Result` and `Result<T>` |
| `src/TMS.Api/Common/Errors/GlobalExceptionHandler.cs` | `409` concurrency & SQL `2601`/`2627` unique-index + `500` generic `ProblemDetails` |
| `src/TMS.Api/Common/Errors/AntiforgeryProblemDetailsFilter.cs` | `IAlwaysRunResultFilter` returning `400 application/problem+json` |
| `src/TMS.Api/Common/Data/Entities/Enums.cs` | `SystemRole`, `TeamRole`, `WorkStatus`, `TaskPriority` |
| `src/TMS.Api/Common/Data/Entities/{User,Team,TeamMembership,TaskItem}.cs` | EF Core entities |
| `src/TMS.Api/Common/Data/AppDbContext.cs` | Fluent API schema, 9 FKs, 7 indexes, Named Query Filters |
| `src/TMS.Api/Common/Data/DesignTimeDbContextFactory.cs` | Safe `dotnet ef` design-time context factory |
| `src/TMS.Api/Common/Data/SuperAdminSeeder.cs` | Dev-only idempotent seeder (no `.IgnoreQueryFilters()`) |
| `src/TMS.Api/Common/Data/Migrations/*_InitialSchema.cs` | Initial SQL Server migration |
| `src/TMS.Api/DTOs/Auth/AntiforgeryTokenDto.cs` | `{ string Token }` DTO |
| `src/TMS.Api/Features/Auth/AuthController.cs` | `GET /api/auth/antiforgery` only |
| `tests/TMS.Api.Tests/TMS.Api.Tests.csproj` | xUnit project referencing `TMS.Api` + `Mvc.Testing` |
| `tests/TMS.Api.Tests/FakeCurrentUser.cs` | Mutable test `ICurrentUser` |
| `tests/TMS.Api.Tests/SchemaAndFilterTests.cs` | Real `TMS_Test` schema/index/FK/filter tests (fresh DB reset/cleanup per run) |
| `tests/TMS.Api.Tests/AntiforgeryFilterTests.cs` | `WebApplicationFactory<Program>` test (`UseEnvironment("Testing")`, `ClientOptions.BaseAddress = https://localhost`, `.AddApplicationPart` for test-only `POST` controller) verifying `400` ProblemDetails & valid `POST` with `X-CSRF-TOKEN` |
| `src/TMS.Web/vite.config.ts` | `@tailwindcss/vite` + `@vitejs/plugin-basic-ssl` (`https://localhost:5173`) |
| `src/TMS.Web/vitest.config.ts` | `jsdom` environment + setup file |
| `src/TMS.Web/.env.example` | `VITE_API_URL=https://localhost:7001` |
| `src/TMS.Web/index.html` | Google Fonts (`Space Grotesk`, `Inter`, `Material Symbols Rounded`) |
| `src/TMS.Web/src/index.css` | Tailwind v4 `@import "tailwindcss";` + Brand Kit `@theme`/CSS vars |
| `src/TMS.Web/src/lib/utils.ts` | Zero-dep `cn()` helper |
| `src/TMS.Web/src/types/api.ts` | Plain TS interfaces mirroring DTOs/enums |
| `src/TMS.Web/src/lib/apiClient.ts` | `apiRequest<T>`, `ApiError`, `refreshCsrfToken()`, shared `csrfPromise` |
| `src/TMS.Web/src/App.tsx` | TMS brand header + antiforgery endpoint connectivity status |
| `src/TMS.Web/src/__tests__/setup.ts` | `@testing-library/jest-dom` setup |
| `src/TMS.Web/src/__tests__/lib/apiClient.test.ts` | Vitest + RTL + MSW v2 smoke test |

## 6. Gate-to-Task & Spec Traceability
| Gate | Tasks (`openspec/changes/phase-0/tasks.md`) | Spec Requirement (`core-infrastructure/spec.md`) |
|---|---|---|
| G1 | 1.1, 2.1, 2.2, 2.3, 3.1, 3.2 | Database Schema & String Enum Persistence; Serialization, Antiforgery & CORS Contract |
| G2 | 2.4, 3.3 | Database Schema & String Enum Persistence; Named Query Filter Isolation; Serialization, Antiforgery & CORS Contract |
| G3 | 4.1, 4.2, 4.3 | Frontend API Client |
| G4 | 4.4 | Frontend API Client |
| G5 | 4.5 | Brand Kit Foundation |
| G6 | 3.2, 3.3, 3.5, 5.1 | Serialization, Antiforgery & CORS Contract |
| G7 | 2.3, 3.2, 3.4, 5.2 | Database Schema & String Enum Persistence; Dev-Only Idempotent SuperAdmin Seeding |
| G8 | 1.2, 4.1, 5.3 | Secret Hygiene & Templates |

## 7. Rollback Plan
- Drop local databases `TMS` and `TMS_Test` on `localhost`.
- Remove generated directories/files: `src/`, `tests/`, `TMS.slnx`.
- Revert `.gitignore` edits back to prior state (`.code-review-graph/` only).

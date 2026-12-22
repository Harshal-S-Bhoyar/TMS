# core-infrastructure Specification

## Purpose

Defines the Phase 0 core infrastructure for TMS: SQL Server schema and string-enum persistence, fail-closed Named Query Filter isolation, ASP.NET Core serialization/antiforgery/CORS contract, dev-only SuperAdmin seeding, Brand Kit tokens, frontend API client, and secret hygiene.

## Requirements

### Requirement: Database Schema & String Enum Persistence
The system SHALL persist `User`, `Team`, `TeamMembership`, and `TaskItem` (explicit table `Tasks`) in SQL Server using `Guid.CreateVersion7()` PKs (`ValueGeneratedNever`), `Guid.NewGuid()` for `SecurityStamp`, `DateTimeOffset` UTC timestamps, `RowVersion` concurrency token on `TaskItem`, composite PK `(TeamId, UserId)` on `TeamMembership`, exact max lengths (`Users.Email` 256, `Users.PasswordHash` 512, `Teams.Name` 100, `Tasks.Title` 200, `Tasks.Description` 2000), C# `= true;` boolean initializers, and `nvarchar(32)` string storage for `SystemRole`, `TeamRole`, `WorkStatus`, and `TaskPriority` enums.

#### Scenario: String enum columns and all 7 indexes exist
- **WHEN** `InitialSchema` is applied to `TMS_Test` via `MigrateAsync()`
- **THEN** all 4 enum columns SHALL be `nvarchar(32)`, all 7 documented indexes SHALL exist (`UX_Users_Email`, `IX_Users_AdminId_IsActive`, `UX_Teams_AdminId_Name`, `UX_TeamMemberships_OneLeadPerTeam`, `IX_TeamMemberships_UserId`, `IX_Tasks_Team_Status_DueDate`, `IX_Tasks_Assignee_Status`), and inserting a second `TeamLead` in the same `Team` SHALL fail due to `UX_TeamMemberships_OneLeadPerTeam`.

#### Scenario: FK delete behaviors prevent multiple cascade paths
- **WHEN** `InitialSchema` is applied to SQL Server
- **THEN** `Team -> TeamMemberships` SHALL use `DeleteBehavior.Cascade`, and the other 8 foreign keys SHALL use `DeleteBehavior.Restrict`.

### Requirement: Named Query Filter Isolation
`AppDbContext` SHALL define `const` Named Query Filters `"Admin"` (on `Team` and `TaskItem` only, NOT `User` or `TeamMembership`) and `"SoftDelete"` (on `TaskItem`) using a constructor-injected `ICurrentUser` field (`Scoped` lifetime, `ClaimTypes.NameIdentifier`, `ClaimTypes.Role`, `"admin_id"`).

#### Scenario: Unauthenticated callers return zero rows
- **WHEN** `ICurrentUser` has `IsAuthenticated == false` (even if `Role` or `AdminId` were non-null) OR a `Standard` user has a missing/invalid `"admin_id"` claim
- **THEN** querying `Teams` or `Tasks` SHALL return zero rows (`_currentUser.IsAuthenticated && (_currentUser.Role == SystemRole.SuperAdmin || (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId))`).

#### Scenario: Separate DbContext instances isolate Admin A from Admin B
- **WHEN** two separate `AppDbContext` instances query `Teams` and `Tasks` using `FakeCurrentUser` for Admin A and then Admin B
- **THEN** Admin A SHALL see only Admin A's rows and Admin B SHALL see only Admin B's rows (no cached filter value leak).

#### Scenario: `SoftDelete` bypass keeps Admin isolation active
- **WHEN** querying soft-deleted tasks with `.IgnoreQueryFilters(["SoftDelete"])`
- **THEN** soft-deleted tasks owned by the current Admin SHALL be visible while other Admins' deleted tasks remain excluded.

### Requirement: Serialization, Antiforgery & CORS Contract
The API SHALL register `JsonStringEnumConverter` on both `AddControllersWithViews()` and `AddSignalR().AddJsonProtocol(...)`, configure `AddAntiforgery` with `HeaderName = "X-CSRF-TOKEN"`, `HttpOnly = true`, `SecurePolicy = Always`, and explicit `Cookie.SameSite = SameSiteMode.Lax` (overriding ASP.NET Core's `SameSite=Strict` default), return `requestToken` in JSON body, enforce global `AutoValidateAntiforgeryTokenAttribute` with `AntiforgeryProblemDetailsFilter` returning `400 application/problem+json` on validation failure, map `DbUpdateConcurrencyException` and unique-index `DbUpdateException` (SQL `2601`/`2627`) to `409 application/problem+json` in `GlobalExceptionHandler`, and allow credentials only for `Cors:AllowedOrigin` (`https://localhost:5173`).

#### Scenario: Enum JSON serialization uses strings on Controllers and SignalR
- **WHEN** checking DI service registration in `Program.cs`
- **THEN** both `AddControllersWithViews()` and `AddSignalR().AddJsonProtocol(...)` SHALL include `JsonStringEnumConverter`.

#### Scenario: Antiforgery endpoint serves token with cookie and CORS headers
- **WHEN** `GET https://localhost:7001/api/auth/antiforgery` is called with `Origin: https://localhost:5173`
- **THEN** the response SHALL return HTTP `200`, JSON `{ "token": "..." }`, `Cache-Control: no-store`, `Access-Control-Allow-Origin: https://localhost:5173`, `Access-Control-Allow-Credentials: true`, and `Set-Cookie` containing `Secure`, `HttpOnly`, and `SameSite=Lax`.

#### Scenario: Missing or invalid CSRF token returns 400 ProblemDetails
- **WHEN** a `POST` hits an MVC controller action (verified via test-only controller in `TMS.Api.Tests`) without a valid matching `X-CSRF-TOKEN` header and antiforgery cookie
- **THEN** the response SHALL return HTTP `400` with `Content-Type: application/problem+json`.

### Requirement: Dev-Only Idempotent SuperAdmin Seeding
In `Development` only, startup seeding SHALL run after `MigrateAsync()` without calling `.IgnoreQueryFilters()`, using `Seed:SuperAdminEmail` and `Seed:SuperAdminPassword` from gitignored `src/TMS.Api/appsettings.Development.json`.

#### Scenario: Valid credentials seed 1 SuperAdmin
- **WHEN** `ASPNETCORE_ENVIRONMENT=Development`, both config values are non-whitespace, and no `SuperAdmin` row exists
- **THEN** startup SHALL insert 1 `User` with `Role = SuperAdmin`, normalized lowercase email, `PasswordHasher<User>` hash, `MustChangePassword = true`, and never log the password.

#### Scenario: Null, empty, or whitespace credentials skip without throwing
- **WHEN** `Seed:SuperAdminEmail` or `Seed:SuperAdminPassword` is null, empty, or whitespace in `Development`
- **THEN** startup SHALL log a `Warning` and create 0 rows without throwing.

#### Scenario: Existing SuperAdmin makes seeding idempotent
- **WHEN** a `SuperAdmin` row already exists in `Users`
- **THEN** startup SHALL skip inserting a second `SuperAdmin` row.

#### Scenario: Non-Development environments skip seeding
- **WHEN** `ASPNETCORE_ENVIRONMENT` is not `Development`
- **THEN** neither automatic `MigrateAsync()` nor `SuperAdminSeeder` SHALL execute.

### Requirement: Brand Kit Foundation
`src/TMS.Web` SHALL load `Space Grotesk`, `Inter`, and `Material Symbols Rounded` in `index.html`, define Brand Kit CSS custom properties from `Documents/TMS_brand_kit.html` in `src/index.css` using Tailwind CSS v4 (`@import "tailwindcss";` + `@theme`), and include only the 3 locked TMS status tokens (`todo`, `inprogress`, `done`).

#### Scenario: Brand Kit tokens and fonts are present in source and build
- **WHEN** `src/TMS.Web` runs `npm run build`
- **THEN** the build SHALL exit with 0 errors and `index.html` / `src/index.css` SHALL include `Space Grotesk`, `Inter`, `Material Symbols Rounded`, and `--md-sys-color-primary`.

### Requirement: Frontend API Client
All HTTP calls in `src/TMS.Web` SHALL go through `apiRequest<T>` in `src/TMS.Web/src/lib/apiClient.ts` using `import.meta.env.VITE_API_URL`, `credentials: "include"`, a shared in-flight `csrfPromise` to deduplicate concurrent `GET /api/auth/antiforgery` calls, `X-CSRF-TOKEN` on `POST`/`PUT`/`PATCH`/`DELETE`, `refreshCsrfToken()` (exported for Phase 1 login/logout), `ProblemDetails` parsing into `ApiError`, and `401` / `403 PASSWORD_CHANGE_REQUIRED` redirect handling.

#### Scenario: Mutating request attaches CSRF token and credentials
- **WHEN** `apiRequest` executes a `POST` request with no cached token (or two concurrent `POST` requests)
- **THEN** it SHALL call `GET /api/auth/antiforgery` once via shared `csrfPromise`, send `credentials: "include"`, and include `X-CSRF-TOKEN`.

#### Scenario: ProblemDetails and auth redirects handled
- **WHEN** an endpoint returns `400`/`409` `application/problem+json`, `401`, or `403` with `code: "PASSWORD_CHANGE_REQUIRED"`
- **THEN** `apiRequest` SHALL throw a typed `ApiError` containing `status`, `title`, `detail`, and `code`, and invoke the `/login` (`401`) or `/change-password` (`403 PASSWORD_CHANGE_REQUIRED`) redirect handler.

#### Scenario: Unique-index violation maps to 409 ProblemDetails
- **WHEN** a `DbUpdateException` wrapping SQL Server error `2601` or `2627` (e.g., `UX_TeamMemberships_OneLeadPerTeam` or `UX_Users_Email` race) reaches `GlobalExceptionHandler`
- **THEN** the response SHALL return HTTP `409` with `Content-Type: application/problem+json` instead of `500`.

#### Scenario: `refreshCsrfToken()` clears and refetches token
- **WHEN** `refreshCsrfToken()` is called (mandatory after Login and Logout so identity-bound CSRF tokens do not fail `400`)
- **THEN** it SHALL clear the cached token, fetch a fresh token from `GET /api/auth/antiforgery`, and return it.

### Requirement: Secret Hygiene & Templates
`.gitignore` SHALL exclude `src/TMS.Api/appsettings.Development.json` (or `appsettings.Development.json`), `.env.local`, `bin/`, `obj/`, `node_modules/`, and `dist/`. Safe templates `src/TMS.Api/appsettings.Example.json` (all 4 keys) and `src/TMS.Web/.env.example` (`VITE_API_URL`) SHALL be committed with placeholder values only.

#### Scenario: Excluded paths and placeholder templates verified
- **WHEN** inspecting `.gitignore`, `src/TMS.Api/appsettings.Example.json`, and `src/TMS.Web/.env.example`
- **THEN** all 6 ignore patterns SHALL be present and templates SHALL contain only placeholder values (zero real DB credentials or passwords).

# Design

## Context
See [proposal.md](./proposal.md) for motivation and [docs/designs/phase-0.md](../../../docs/designs/phase-0.md) for exact interfaces, File-by-File Inventory, middleware order, and traceability. Local environment: `.NET 10.0.302`, `dotnet-ef 10.0.9`, `Node v24.14.1`, `npm 11.21.3`, SQL Server `MSSQLSERVER` on `localhost`.

## Goals / Non-Goals

### Goals
- Bootable `src/TMS.Api` (.NET 10 Controllers) and `src/TMS.Web` (React 19 + Vite HTTPS) connected to local SQL Server `TMS` / `TMS_Test`.
- Locked naming applied from Phase 0 (`"Admin"`, `ICurrentUser`, `SystemRole`, `WorkStatus`, `DateTimeOffset`, `PASSWORD_CHANGE_REQUIRED`, top-level `DTOs/`, `Common/Errors/Result.cs`).
- Automated tests verifying full SQL Server schema/filter invariants (`TMS_Test`), antiforgery `POST` `ProblemDetails` handling (`WebApplicationFactory`), and `apiClient.ts` CSRF/credentials behavior (`msw@2`).

### Non-Goals
- Login, logout, `/me`, password change, `MustChangePasswordFilter`, `SecurityStampValidator`, or `BaseApiController`/`ToActionResult` (Phase 1).
- Teams/Users/Tasks CRUD endpoints or SignalR Hub implementation (Phases 2–4).
- Individual shadcn/ui primitives (`Dialog`, `Select`, `Table`) until Phases 1–3 need them.
- Fake production `POST` endpoint solely for Phase 0 antiforgery testing (covered by a test-only controller in `TMS.Api.Tests`).

## Decisions
- **Dev origin (Option B, `B1`):** Vite runs on `https://localhost:5173` (`@vitejs/plugin-basic-ssl`; `localhost` ports are same-site) and API runs HTTPS-only on `https://localhost:7001` (run `dotnet dev-certs https --trust` for the API cert). Preserves `HttpOnly`, `SecurePolicy = Always`, explicit `SameSite = Lax`, and real cross-port CORS verification without Schemeful Same-Site cookie drops.
- **Named Query Filters (`B2`):** `AppDbContext` defines `const string AdminFilter = "Admin"` (on `Team` and `TaskItem` only — NOT `User` or `TeamMembership`) and `const string SoftDeleteFilter = "SoftDelete"` (on `TaskItem`). `"Admin"` checks `_currentUser.IsAuthenticated && (_currentUser.Role == SystemRole.SuperAdmin || (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId))` so unauthenticated callers return 0 rows. `SuperAdminSeeder` uses NO `.IgnoreQueryFilters()`.
- **`ICurrentUser` split into 2 files (`N10`):** `ICurrentUser.cs` and `CurrentUser.cs` under `src/TMS.Api/Common/Auth/`, registered as `Scoped` with `AddHttpContextAccessor()`. Claims: `ClaimTypes.NameIdentifier`, `ClaimTypes.Role`, `"admin_id"`. `AdminId` returns `UserId` for `Admin`, `null` (fail-closed) for `Standard` with missing/invalid claim.
- **`DesignTimeDbContextFactory` (`B4`):** Added before `InitialSchema` so `dotnet ef` never triggers `Program.cs` startup seeding or runtime-only config validation. Dev startup runs `MigrateAsync()` then `SuperAdminSeeder.SeedAsync()` only when `app.Environment.IsDevelopment()`.
- **Full EF Core 10 SQL Server mappings (`M5`, `N12`):** Explicit `.ToTable("Tasks")`, `.ValueGeneratedNever()` on `Guid.CreateVersion7()` PKs, `Guid.NewGuid()` for `SecurityStamp`, C# `= true;` initializers (no `.HasDefaultValue(true)`), exact max lengths (`Users.Email` 256, `PasswordHash` 512, `Teams.Name` 100, `Tasks.Title` 200, `Description` 2000), composite PK `TeamMembership(TeamId, UserId)`, `.HasConversion<string>().HasMaxLength(32)` on all 4 enums, `.IsRowVersion()` on `TaskItem.RowVersion`, `DeleteBehavior.Cascade` ONLY on `Team -> TeamMemberships` (`Restrict` on the other 8 FKs), and all 7 documented indexes.
- **Antiforgery & Exception Handling (`M8`):** Explicit `AddAntiforgery()` (`HeaderName = "X-CSRF-TOKEN"`, `HttpOnly = true`, `SecurePolicy = Always`, `Cookie.SameSite = SameSiteMode.Lax` overriding ASP.NET Core's `Strict` default), `[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]` on `GET /api/auth/antiforgery` returning `requestToken` in JSON body (`{ "token": "..." }`), `AntiforgeryProblemDetailsFilter` returning `400 application/problem+json`, and `GlobalExceptionHandler` strictly for `DbUpdateConcurrencyException` (`409`), unique-index `DbUpdateException` (SQL `2601`/`2627` → `409`), and unhandled exceptions (`500`, no stack trace).
- **Frontend packages (`M10`, `M11`):** Pin `@microsoft/signalr@10.0.11` (aligned with `.NET 10 LTS` instead of `11.0.0`), `msw@2` (avoid `3.0.13` breaking changes), Tailwind v4 (`4.3.5` + `@tailwindcss/vite`), `jsdom` + `@testing-library/jest-dom`, `@vitejs/plugin-basic-ssl`, and zero-dep `cn()` helper in `src/TMS.Web/src/lib/utils.ts`.
- **Brand Kit scope (`N11`):** Port `--md-sys-color-*`, fonts (`Space Grotesk`, `Inter`, `Material Symbols Rounded`), shapes, and only the 3 locked TMS status tokens (`todo`, `inprogress`, `done`).
- **Root solution format (`M2`):** Native .NET 10 `TMS.slnx` at repository root.

## Risks / Trade-offs
- **Self-signed Vite dev cert (`@vitejs/plugin-basic-ssl`)** → Browser shows one-time local cert warning on `https://localhost:5173`; accept once in local dev (does not affect API cert trusted via `dotnet dev-certs https --trust`).
- **`@tanstack/react-table@9.3.3` breaking API vs v8 docs** → Phase 3 must use `useTable` + `tableFeatures`, `table.store.state`, `sortFn`, and `createColumnHelper<TFeatures, TData>()`.
- **No `"Admin"` filter on `User` or `TeamMembership`** → Phase 2–4 handlers MUST explicitly scope direct `Users` / `TeamMemberships` queries by `AdminId` or `Team`.
- **Covering index `IX_Tasks_Team_Status_DueDate` omits `Description`, `CreatedAt`, `UpdatedAt`, `CreatedById`** → Phase 3 either trims list projection or updates `INCLUDE` columns.
- **CSRF token binds to authenticated identity** → `apiClient.ts` must clear cached token and call `refreshCsrfToken()` after Login and Logout (pre-login token fails `400` post-login).

## Migration & Rollback Plan
- **Forward:** Generate `InitialSchema` via `dotnet ef migrations add InitialSchema` (uses `DesignTimeDbContextFactory`); apply to `TMS` on `Development` startup (`MigrateAsync()`) and to `TMS_Test` inside `SchemaAndFilterTests` (`MigrateAsync()`).
- **Rollback:** Drop local `TMS` and `TMS_Test` databases, delete `src/`, `tests/`, and `TMS.slnx`, and revert `.gitignore` to `.code-review-graph/`.

## Open Questions
<!-- None — all Phase 0 review blockers (B1–B4) and package choices (M10) are resolved. -->

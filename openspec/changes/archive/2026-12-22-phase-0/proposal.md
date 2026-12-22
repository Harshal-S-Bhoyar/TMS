# Proposal

## Why

TMS is greenfield with locked specs and zero runnable code. Phase 0 scaffolds the bootable .NET 10 Controller-based REST API, SQL Server schema with isolation and concurrency constraints, React 19 + Vite frontend with Brand Kit CSS tokens, and initial automated test harnesses so Phase 1 (Auth) and later slices build on tested infrastructure.

## What Changes

- Scaffold `TMS.slnx` at repo root, `src/TMS.Api` (.NET 10 Web API with Controllers, `JsonStringEnumConverter` on Controllers + SignalR, `AddAntiforgery` for `X-CSRF-TOKEN`, `AntiforgeryProblemDetailsFilter`, CORS for `https://localhost:5173`, `GlobalExceptionHandler`, `Result`/`Result<T>`, `ICurrentUser.cs` + `CurrentUser.cs`).
- Create `AppDbContext`, `DesignTimeDbContextFactory`, entities (`User`, `Team`, `TeamMembership`, `TaskItem`), string enums (`SystemRole`, `TeamRole`, `WorkStatus`, `TaskPriority`), all 7 indexes, all 9 FK rules, EF Core 10 Named Query Filters (`"Admin"` on `Team`/`TaskItem`, `"SoftDelete"` on `TaskItem`), `InitialSchema` migration, and dev-only `SuperAdminSeeder` (no `.IgnoreQueryFilters()`).
- Expose `GET /api/auth/antiforgery` on `AuthController` (only production endpoint in Phase 0).
- Scaffold `tests/TMS.Api.Tests` (xUnit + `Microsoft.AspNetCore.Mvc.Testing` against local SQL Server `TMS_Test`).
- Scaffold `src/TMS.Web` (React 19, TypeScript, Vite with `@vitejs/plugin-basic-ssl` on `https://localhost:5173`, Tailwind CSS v4 + `@tailwindcss/vite`, Brand Kit tokens/fonts, `@tanstack/react-query@5.108.9`, `@tanstack/react-table@9.3.3`, `@microsoft/signalr@10.0.11`, zero-dep `cn()`, `apiClient.ts`, `types/api.ts`, Vitest + RTL + `jsdom` + `msw@2`).
- Update `.gitignore` and add safe config templates (`src/TMS.Api/appsettings.Example.json`, `src/TMS.Web/.env.example`).

## Capabilities

### New Capabilities
- `core-infrastructure`: Bootable API/SPA foundation, SQL Server schema with Named Query Filters and `nvarchar(32)` string enums, HTTPS-only dev antiforgery/CORS contract, dev-only `SuperAdmin` seeding, Brand Kit tokens/fonts, `apiClient.ts`, and initial test harnesses.

### Modified Capabilities
<!-- None — greenfield repository -->

## Impact

- New files under `TMS.slnx`, `src/TMS.Api/`, `src/TMS.Web/`, `tests/TMS.Api.Tests/`, and updated `.gitignore`.
- Local SQL Server (`localhost`) databases created/migrated: `TMS` (dev) and `TMS_Test` (xUnit).
- Approved packages:
  - Backend: `Microsoft.EntityFrameworkCore.SqlServer` (`10.*`), `Microsoft.EntityFrameworkCore.Design` (`10.*`, `PrivateAssets="all"`), `Microsoft.AspNetCore.Mvc.Testing` (`10.*`, tests only).
  - Frontend runtime: `@tanstack/react-query@5.108.9`, `@tanstack/react-table@9.3.3`, `@microsoft/signalr@10.0.11`.
  - Frontend dev: `tailwindcss@4.3.5`, `@tailwindcss/vite`, `@vitejs/plugin-basic-ssl`, `vitest`, `@testing-library/react`, `@testing-library/jest-dom`, `jsdom`, `msw@2`.
- All Phase 0 plan-review blockers (`B1`–`B4`) are resolved; see `docs/reviews/phase-0-plan-review.md` and `docs/designs/phase-0.md`.

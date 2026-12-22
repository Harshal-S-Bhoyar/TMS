# Proposal

## Why

Phase 0 and Phase 1 deliver the SQL Server schema, cookie auth, `SecurityStamp` revocation, forced password change, and Brevo Email OTP reset, but no governance APIs or management UIs exist yet. Phase 2 delivers the 4-tier hierarchy with strict Admin scope isolation, team and member management, orphaned team reassignment, manual password resets, and backend-computed role-based dashboard routes over shared reusable UI components.

## What Changes

- Register `SuperAdminOnly` and `AdminOrSuperAdmin` authorization policies in `Program.cs`, and configure `JsonStringEnumConverter(null, allowIntegerValues: false)` so numeric enum payloads fail with `400`.
- Update `GlobalExceptionHandler` to walk from `exception` itself for direct `SqlException` (`2601`/`2627`) and map SQL Server `1205` deadlocks to `409 Conflict`.
- Add `UserRouteHelper` and add `isTeamLead` + `defaultRoute` (`/super-admin`, `/admin`, `/team-lead`, `/member`) to `UserDto` on `POST /api/auth/login` and `GET /api/auth/me`, decoupling `AuthSessionResult` and reordering `ChangePasswordHandler` writes to `PasswordResetOtps -> Users`.
- Add `SuperAdminController`, `UsersController`, and `TeamsController` (11 scoped VSA handlers) with `READ COMMITTED` `.AsNoTracking()` row locking (`SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK)`), nullable `[Required]` DTO value types, tracked `SaveChangesAsync()` upsert on `TeamMemberships`, and lock order `Teams -> TeamMemberships -> Tasks`.
- Update `tests/TMS.Api.Tests/AuthIntegrationTests.cs` (see itemized list in `docs/designs/phase-2.md` §1.2), add `GlobalExceptionHandler` `2601`/`2627`/`1205` unit tests in `AntiforgeryFilterTests.cs`, and add `GovernanceIntegrationTests.cs`.
- Install `@radix-ui/react-dialog` and `@radix-ui/react-select` in `src/TMS.Web`, add Brand-Kit-styled `shadcn/ui` primitives, shared reusable components, governance features, jsdom polyfills in `setup.ts`, `generatePassword.test.ts`, and standalone hook/page tests.
- Sync `Documents/project_rules.md`, `Documents/feature_specifications.md` (incl. stale lines 14, 74, 172), and `Documents/architecture_decisions_and_folder_structure.md`.

## Capabilities

### New Capabilities
- `governance`: Admin/User/Team CRUD, team roster management (`0..1` `TeamLead`), orphaned team reassignment, manual password reset, direct `SqlException`/deadlock `409` handling, strict cross-Admin `404` isolation, and role-based UI routing over shared reusable components.

### Modified Capabilities
- `authentication`: Delta spec in `specs/authentication/spec.md` (`UserDto.{isTeamLead, defaultRoute}`, decoupled `AuthSessionResult`, `ChangePasswordHandler` lock order, `ChangePasswordPage` direct redirect with refetch-failure fallback, and safe `AuthGuard` fallback).

## Impact

- Modified/added files under `src/TMS.Api/`, `src/TMS.Web/`, `tests/TMS.Api.Tests/`, and `Documents/`.
- Zero EF Core migrations or new NuGet packages.
- 2 new npm packages in `src/TMS.Web/package.json`: `@radix-ui/react-dialog`, `@radix-ui/react-select`.
- Out of scope: `DeactivateUser`/`DeactivateAdmin` (Phase 5), SignalR `/hubs/tasks` & `TaskUpdated` / `AbortUserConnections` (Phase 4/5), `TasksController` & `features/tasks/` (Phase 3).
- Full design and concurrency rules: [docs/designs/phase-2.md](../../../docs/designs/phase-2.md).

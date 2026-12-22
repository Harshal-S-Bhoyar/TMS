# TMS Phase 0 Plan Review Report

**Blockers:** 4 (`B1`–`B4`; 1 needs user decision) | **Majors:** 14 (`M1`–`M14`) | **Nits:** 12 (`N1`–`N12`)
**Deduplicated from:** 51 raw findings (9B / 29M / 13N) across 4 parallel reviewers
**Sources:** `C` = `egm-comprehension`, `S` = `egm-structural`, `St` = `egm-style`, `A` = `code-architect`

## Blockers

| ID | Sources | Files | Issue | Concrete Fix | Needs User Decision? |
| --- | --- | --- | --- | --- | --- |
| **B1** | `[C/S/St/A]` | `GATES.md` L5, L35; `phase-0.md` §2.1 L11–L18; `proposal.md` L29; `design.md` L27, L36; `spec.md` L31–L32; `tasks.md` L18–L19, L32 | Unresolved `[BLOCKING]` dev origin & Schemeful Same-Site contradiction (`http://localhost:5173` vs `https://localhost:5173` vs `server.proxy`). Contradicts `GATES.md`, hedges `spec.md`, lacks a pre-implementation decision gate in `tasks.md`, and yields a false-green `G6` (tests only `GET`, never cookie-auth `POST`). | Pick one dev-origin option and propagate it across all 6 docs; keep `SameSite=Lax`. Add a pre-implementation decision gate at the top of `tasks.md`. Update `G6` to verify a cookie-authenticated `POST` with `X-CSRF-TOKEN` (not only `GET`). If Option B (`https://localhost:5173`) is chosen, request approval for `@vitejs/plugin-basic-ssl`. | **Yes** (Option B vs Option C + `@vitejs/plugin-basic-ssl` if Option B) |
| **B2** | `[C/A]` | `project_rules.md` §2; `design.md`; `tasks.md` (3.4); `SuperAdminSeeder` | `SuperAdminSeeder` calls bare `.IgnoreQueryFilters()`, violating `project_rules.md` §2 ("NEVER call bare `.IgnoreQueryFilters()`"). Unnecessary because `User` has no query filter under Option A. | Remove bare `.IgnoreQueryFilters()` from `SuperAdminSeeder`. Explicitly document that `Users` and `TeamMemberships` have NO `"Admin"` filter in Phase 0 and must be explicitly scoped in Phases 2–4. | No |
| **B3** | `[S]` | `tasks.md` (2.1, 2.2); `ICurrentUser.cs`; `Enums.cs` | `tasks.md` 2.1 creates `ICurrentUser.cs` (references `SystemRole`) and runs `dotnet build` before 2.2 creates `Enums.cs`. | Create `Enums.cs` in 2.1 (or before `ICurrentUser.cs`), then run `dotnet build` after both files exist. | No |
| **B4** | `[S/A]` | `tasks.md` (2.3, 3.2, 3.4); `Program.cs`; `AppDbContext`; `DesignTimeDbContextFactory` | (1) `tasks.md` 2.3 runs `dotnet ef migrations add` before `Program.cs` registers `AppDbContext` (no `DesignTimeDbContextFactory`). (2) Top-level startup seeder / fail-fast config breaks `dotnet ef` without `DesignTimeDbContextFactory`. (3) `tasks.md` 3.2 omits `AddDbContext`, `AddHttpContextAccessor`, `AddScoped<ICurrentUser, CurrentUser>`, `AddExceptionHandler`, `AddProblemDetails`, `UseExceptionHandler`, `UseCors`, `UseAntiforgery`. (4) No `appsettings.json` task or dev `TMS` migrate step before 3.4. | Add `DesignTimeDbContextFactory` (or guard runtime-only seeder/config via `IHostedService` / `if (!EF.IsDesignTime)`) before 2.3. Explicitly add all missing DI/middleware registrations in 3.2. Add `appsettings.json` / `appsettings.Example.json` creation and dev `TMS` migration step before 3.4. | No |

## Majors

| ID | Sources | Files | Issue | Concrete Fix |
| --- | --- | --- | --- | --- |
| **M1** | `[C/S/St/A]` | `GATES.md` (G3, G5, G6–G8) | `G3` uses bash `&&` (syntax error in Windows PowerShell 5.1). `G5` claims "Brand Kit CSS tokens and fonts" but only runs `npm run build`. `G6`–`G8` lack runnable `CHECK`/`EXPECT`: `G6` cites C# `SecurePolicy = Always` instead of HTTP `Secure`, `HttpOnly`, `SameSite=Lax` (and skips cookie-auth `POST`, see `B1`); `G7` bundles 3 assertions; `G8` is vague on banned packages. | Fix `G3` to PowerShell: `npx tsc --noEmit; if ($LASTEXITCODE -eq 0) { 'TYPECHECK_VERIFIED' }`. Add concrete CSS/font verification to `G5`. Add runnable `CHECK`/`EXPECT` for `G6`–`G8`; assert HTTP `Set-Cookie` attributes (`Secure`, `HttpOnly`, `SameSite=Lax`) + cookie-auth `POST` in `G6`; split `G7` into discrete assertions; enumerate banned packages in `G8`. |
| **M2** | `[C/S/St]` | `GATES.md` (`OWNS:`, G1); `tasks.md` (1.1); `phase-0.md` L54 | Solution file naming drifts (`TMS.slnx` vs `.sln` vs "root solution file"). `TMS.slnx` is missing from `GATES.md` `OWNS:`. `G1` builds the test `.csproj` instead of `TMS.slnx`, and `tasks.md` 1.1 omits `<ProjectReference>` entries. | Standardize on `TMS.slnx` at repo root across all docs, add it to `GATES.md` `OWNS:`, point `G1` at `TMS.slnx`, and list explicit `<ProjectReference>` entries in `tasks.md` 1.1. |
| **M3** | `[S/St]` | `phase-0.md` §5; `tasks.md` (1.2, 3.1, 3.2, 3.3, 3.4, 4.1, 4.2, 4.3, 4.5, 5.1, 5.2) | Gate/task traceability and ordering mismatches: `phase-0.md` §5 maps `1.2` to `G1` (`tasks.md` tags only `[G8]`); `tasks.md` Sec 3 heading omits `G1` (`3.1` is `[G1]`); `phase-0.md` §5 omits `3.2` from `G7`. `1.2` writes `src/TMS.Web/.env.example` before `4.1` scaffolds Vite (non-empty dir risk). `3.3` starts dev API before `3.4` implements `SuperAdminSeeder` & dev `TMS` migration, omits `Origin` header for CORS check, and overlaps `5.1` (`3.4` overlaps `5.2`). `4.2` runs `npm run build [G5]` before `4.3` creates `App.tsx`/`apiClient.ts`/`types/api.ts`, duplicating `4.5`. | Align gate tags across `phase-0.md` §5 and `tasks.md` headings. Move `.env.example` creation after `4.1`. Sequence `3.4` (migrate + seed) before `3.3` (smoke test), add `Origin` header to CORS test, and deduplicate `3.3`/`5.1` and `3.4`/`5.2`. Move `npm run build [G5]` to after `4.3` and remove duplicate verification in `4.5`. |
| **M4** | `[S/St]` | `spec.md` (incl. L52) | Missing scenarios & ambiguities: omits `Cascade` on `Team -> TeamMemberships`, combines unauth + cross-Admin scenarios, omits `400` antiforgery, `SameSite=Lax`, and `JsonStringEnumConverter`. Seeder "If missing" is ambiguous and lacks happy-path, existing-SuperAdmin idempotency, and non-Development skip scenarios. Bundles Brand Kit + `apiClient.ts` without Brand Kit, `ProblemDetails`, `401`, `403`, or `refreshCsrfToken()` scenarios. Omits `bin/obj/node_modules/dist` from `.gitignore`. Vague `WHEN` at L52. | Split unauth and cross-Admin scenarios; add `Cascade`, `400` antiforgery, `SameSite=Lax`, `JsonStringEnumConverter`, seeder happy-path/idempotency/non-Dev, and separate Brand Kit + `apiClient.ts` (`ProblemDetails`/`401`/`403`/`refreshCsrfToken()`) scenarios. List `bin/`, `obj/`, `node_modules/`, `dist/` in `.gitignore` and rewrite L52 `WHEN` with concrete trigger. |
| **M5** | `[C/St/A]` | `design.md`; `tasks.md` (2.2, 2.4); `GATES.md` (G2) | Incomplete EF schema and `TMS_Test` verification: specifies only 2 of 7 indexes; omits column lengths (`Users.Email` 256, `PasswordHash` 512, `Teams.Name` 100, `Tasks.Title` 200, `Description` 2000), `.ToTable("Tasks")`, composite PK `TeamMembership(TeamId, UserId)`, `DateTimeOffset`, all 9 FK delete behaviors (`Restrict` on 8, `Cascade` on `Team -> TeamMemberships`), remaining 5 of 7 indexes, and `const` filter names. Missing `TMS_Test` isolation/cleanup strategy. `G2` omits unauth `AdminId == null`, `.IgnoreQueryFilters(["SoftDelete"])`, and 2 separate `AppDbContext` instances (`Admin A` vs `Admin B` vs `null`) to confirm EF doesn't cache first user's filter values. | Document full schema (lengths, `.ToTable("Tasks")`, composite PK, `DateTimeOffset`, 9 FK delete rules, all 7 indexes, `const` filter names). Define `TMS_Test` reset/isolation strategy. Extend `G2` to test `AdminId == null`, `.IgnoreQueryFilters(["SoftDelete"])`, and 2 separate `AppDbContext` instances (`Admin A`, `Admin B`, `null`). |
| **M6** | `[C/A]` | `ICurrentUser.cs`; `CurrentUser.cs`; `Program.cs` | Unspecified `ICurrentUser` claim types (`ClaimTypes.NameIdentifier`, `ClaimTypes.Role`, `"admin_id"`) and DI lifetime (`Scoped` + `AddHttpContextAccessor()`). `CurrentUser.AdminId` fail-closed behavior undefined. | Specify exact claim types, register `AddHttpContextAccessor()` + `AddScoped<ICurrentUser, CurrentUser>()`, and specify fail-closed `AdminId` (`null` for `Standard` when `admin_id` claim is missing or malformed). |
| **M7** | `[C/A]` | `appsettings.Example.json`; `launchSettings.json`; `SuperAdminSeeder` | Missing config keys, `launchSettings.json` `ASPNETCORE_ENVIRONMENT: "Development"`, manual vs auto dev migration order, and seeder input/logging guards. | List all 4 keys in `appsettings.Example.json`: `ConnectionStrings:DefaultConnection`, `Cors:AllowedOrigin`, `Seed:SuperAdminEmail`, `Seed:SuperAdminPassword`. Set `ASPNETCORE_ENVIRONMENT: "Development"` in `launchSettings.json`. Clarify manual vs auto dev migration order. In `SuperAdminSeeder`, check `string.IsNullOrWhiteSpace(...)` and never log password. |
| **M8** | `[C/A]` | `Result.cs`; `GlobalExceptionHandler.cs`; `AntiforgeryProblemDetailsFilter`; `Program.cs`; `launchSettings.json` | Missing contracts: `Result`/`Result<T>` (`Error` type, `Ok()` status, `new` hiding on `Fail`), `ToActionResult` location, `IAlwaysRunResultFilter` file path, exact `ProblemDetails` shapes (`400`/`409`/`500` hiding stack traces). Antiforgery endpoint lacks `[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]`. `Program.cs` omits `AddExceptionHandler<GlobalExceptionHandler>`, `AddProblemDetails`, `UseExceptionHandler`, exact middleware order, `AllowAnyHeader().AllowAnyMethod()`, fail-fast `Cors:AllowedOrigin`. `launchSettings.json` HTTP redirect must not break CORS `OPTIONS` preflight. | Specify `Result`/`Result<T>`, `ToActionResult`, `IAlwaysRunResultFilter` path, and `400`/`409`/`500` `ProblemDetails` shapes. Add `[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]` to antiforgery action. Lock `Program.cs` registration + middleware order + `AllowAnyHeader().AllowAnyMethod()` + fail-fast `Cors:AllowedOrigin`; verify HTTP redirect does not break `OPTIONS` preflight. |
| **M9** | `[C/A]` | `src/TMS.Web/src/lib/apiClient.ts`; `.env.example` | Missing `apiClient.ts` contracts (`ApiError` fields, `ApiRequestOptions`, `refreshCsrfToken()` signature/behavior, `PASSWORD_CHANGE_REQUIRED` JSON field, redirect mechanism without router, exact env var name `VITE_API_URL`) and no shared in-flight `csrfPromise` (concurrent `POST` race). | Define `ApiError`, `ApiRequestOptions`, `refreshCsrfToken()`, exact `PASSWORD_CHANGE_REQUIRED` JSON field, non-router redirect callback/navigation, and single env var name (`VITE_API_URL`). Deduplicate concurrent antiforgery fetches via a shared in-flight `csrfPromise`. |
| **M10** | `[C/S/A]` | `proposal.md`; `design.md`; `package.json`; `TMS.Api.csproj` | Verified package/tooling traps & unapproved deps: (1) `msw@latest` is `3.0.13` (v3 breaking changes: `server.listen()` throws if called twice, `onUnhandledFrame`, TS `>=5.9`) — pin `msw@2`. (2) `tailwindcss@latest` is `4.3.5` (CSS-first `@import "tailwindcss";` + `@theme` + `@tailwindcss/vite`, no `tailwind.config.js`); plan leaves v3 vs v4 unspecified. (3) `vite@8.4.5`, `vitest@5.1.2` (`@types/node ^22 \|\| >=24`; local Node `v24.14.1`); omits DOM env (`jsdom`/`happy-dom` + `@testing-library/jest-dom`). (4) `@microsoft/signalr@10.0.11` exists and matches `.NET 10 LTS` — pin `10.0.11` instead of `11.0.0`. (5) `@tanstack/react-table@9.3.3` breaking API (`useTable` + `tableFeatures`, `table.store.state`, `sortFn`, `createColumnHelper<TFeatures, TData>()`). (6) `cn()` deps (`clsx`/`tailwind-merge`) unapproved; `@vitejs/plugin-basic-ssl` unapproved (if Option B). (7) `PasswordHasher<User>` availability (`Microsoft.AspNetCore.App` vs `Microsoft.Extensions.Identity.Core`) unchecked. | Pin exact compatible versions (`msw@2`, `@microsoft/signalr@10.0.11`, explicit Tailwind v4 + `@tailwindcss/vite`, `@types/node` matching Node `v24.14.1`, note `@tanstack/react-table@9.3.3` API for later phases). Use 1-line `.filter(Boolean).join(" ")` for `cn()` or request approval for `clsx`/`tailwind-merge`. Explicitly decide DOM test env and `@vitejs/plugin-basic-ssl`. Verify `PasswordHasher<User>` package reference before `dotnet build`. |
| **M11** | `[C/St/A]` | `phase-0.md` L75; `proposal.md`; `design.md` | SignalR v11 compatibility caveat is scattered across docs, uses weak "npm-version-checked only" wording, and `phase-0.md` L75 cites itself circularly ("per locked Phase 0 plan"). | Replace with a single decision in `design.md` pinning `@microsoft/signalr@10.0.11` to match `.NET 10 LTS` (see `M10`), and remove circular "per locked Phase 0 plan" phrasing. |
| **M12** | `[C/A]` | `data_models_and_er_diagrams.md` §3; `architecture_decisions_and_folder_structure.md` §4.1; `development_plan.md` L16, L19 | Baseline docs contradict Phase 0: `data_models_and_er_diagrams.md` §3 uses `IsSuperAdmin` and puts `"Admin"` only on `TaskItem` (vs Phase 0 `Role` + `"Admin"` on `Team` + `TaskItem`); `architecture_decisions_and_folder_structure.md` §4.1 omits `DTOs/` & `Result.cs`; `development_plan.md` L16 puts `409/422/400` in `GlobalExceptionHandler` & L19 requires shadcn/ui in Phase 0. | Update those baseline doc sections or add an explicit "Superseded by Phase 0" note so implementers don't follow stale contracts. |
| **M13** | `[S]` | `proposal.md`; `design.md`; `spec.md`; `tasks.md`; `phase-0.md` | Missing File-by-File Inventory. Unnamed files: `IAlwaysRunResultFilter`, `appsettings.json`, `vite.config.ts`, `vitest.config.ts`, `setup.ts`, `utils.ts`. `cn()` appears in `phase-0.md` only, absent from `proposal.md`/`design.md`/`tasks.md`/`spec.md`. | Add a single File-by-File Inventory table naming exact paths for all files, and remove or specify `cn()` consistently across all docs. |
| **M14** | `[S]` | `design.md` / `tasks.md` | Missing Rollback plan beyond dropping databases. | Add brief rollback steps covering scaffolded projects, `TMS.slnx`, migrations, config files, and `.gitignore`. |

## Nits

| ID | Sources | Files | Issue | Fix |
| --- | --- | --- | --- | --- |
| **N1** | `[St]` | All Phase 0 docs | Filler/promotional phrasing. | Replace with plain, concrete technical wording. |
| **N2** | `[C/St]` | Phase 0 docs | Undefined `Q4 baseline` and internal workflow labels (`egm-brainstorm`, `design-an-interface`, `b-plan-review`, `hostile review`). | Define or delete internal labels so docs read standalone. |
| **N3** | `[St]` | Phase 0 docs; `GATES.md` | Minor drift: `MustChangePassword = 1` vs `true`, "Trash filter", `apiClient` vs `apiRequest<T>`, `refreshCsrfToken()` unused until Phase 1, "beginner-friendly rules" listed without checkable criteria, 90-word `GATES.md` Scope sentence, "constructor-injected `ICurrentUser`", inconsistent full relative paths. | Standardize terminology, shorten `GATES.md` Scope sentence, mark `refreshCsrfToken()` as scaffolded for Phase 1, make rule checks explicit. |
| **N4** | `[S/St]` | `proposal.md`; `design.md` | Asymmetric version pinning (npm pinned vs NuGet/dev deps unpinned). | Pin NuGet and dev dependency versions alongside npm versions. |
| **N5** | `[S/St]` | `phase-0.md` L54 | `TMS.slnx` shown misplaced under `src/TMS.Api/` (see `M2`). | Place `TMS.slnx` at repository root. |
| **N6** | `[S/St]` | `GATES.md` (`G6`) | Mixes C# `SecurePolicy = Always` into HTTP assertion (see `M1`). | Assert HTTP response header attributes (`Secure`, `HttpOnly`, `SameSite=Lax`). |
| **N7** | `[S]` | `design.md` | Uses bold `**Goals:**` / `**Non-Goals:**` instead of `###` headings. | Convert to `### Goals` / `### Non-Goals`. |
| **N8** | `[S]` | `phase-0.md` §5; `tasks.md` (2.4, 3.4, 5.2); `GATES.md` (`G2`) | `phase-0.md` §5 lacks Spec Requirement column; `tasks.md` 2.4 omits `MigrateAsync()`; `G2` `--no-build` implicitly depends on `G1`; minor overlap between `3.4` and `5.2`. | Add Spec Requirement column, mention `MigrateAsync()` in `2.4`, note `G2` depends on `G1` build, deduplicate `3.4`/`5.2`. |
| **N9** | `[C]` | Phase 0 docs | Missing cross-refs/mentions: `INCLUDE` columns link to §4, `GetAndStoreTokens`, `AddJsonProtocol`, `dotnet ef migrations script`, `FakeCurrentUser`, `TMS.slnx` project refs. | Add brief inline cross-references or exact symbol names. |
| **N10** | `[A]` | `project_rules.md` §1; `tasks.md` | Unspecified/ambiguous placements: `Enums.cs`, `SuperAdminSeeder.cs`, `AntiforgeryProblemDetailsFilter.cs`, `ICurrentUser.cs`+`CurrentUser.cs` (vs single file in `project_rules.md` §1), `FakeCurrentUser.cs`, `src/TMS.Web/src/lib/utils.ts`; note deferring `BaseApiController`/`ToActionResult`. | Confirm exact file paths in File-by-File Inventory (`M13`) and align with `project_rules.md` §1. |
| **N11** | `[A]` | `Documents/TMS_brand_kit.html`; `src/TMS.Web/` | Brand Kit defines 5 statuses / `Urgent,Normal,Low`; TMS locks 3 statuses (`ToDo`, `InProgress`, `Done`) / `High,Medium,Low`. | Port only `--md-sys-color-*` + the 3 locked TMS status tokens. |
| **N12** | `[A]` | Entities; `TMS.Api.csproj` | `SecurityStamp` uses `Guid.NewGuid()` (not `CreateVersion7()`); `dotnet-ef 10.0.9` already global (skip `EF.Tools`, keep `Design` with `PrivateAssets="all"`); use C# initializers `= true;` instead of EF `.HasDefaultValue(true)`. | Apply these 3 conventions in `design.md` and `tasks.md`. |

## Traceability

| Consolidated ID | Raw Findings |
| --- | --- |
| **B1** | `St-1`, `S-3`, `C-1`, `A-1` |
| **B2** | `C-2`, `A-2` |
| **B3** | `S-1` |
| **B4** | `S-2`, `A-3` |
| **M1** | `St-3`, `St-4`, `S-8`, `C-10`, `A-4` |
| **M2** | `St-2`, `S-8`, `S-12` (partial), `C-10` (partial), `C-12` (partial) |
| **M3** | `St-5`, `S-4`, `S-5`, `S-6`, `S-7`, `S-17` (partial) |
| **M4** | `St-6`, `S-10` |
| **M5** | `St-7`, `C-9`, `A-6` |
| **M6** | `C-3`, `A-7` (partial) |
| **M7** | `C-6`, `A-7` (partial) |
| **M8** | `C-7`, `A-5` (partial) |
| **M9** | `C-5`, `A-5` (partial) |
| **M10** | `C-8`, `S-9` (partial), `A-8` |
| **M11** | `St-8`, `A-8` (item 4), `C-12` (partial) |
| **M12** | `C-4`, `A-9` |
| **M13** | `S-9` |
| **M14** | `S-11` |
| **N1** | `St-9` |
| **N2** | `C-11` |
| **N3** | `St-10` (partial) |
| **N4** | `S-13`, `St-10` (partial) |
| **N5** | `S-12` (partial) |
| **N6** | `S-14` |
| **N7** | `S-15` |
| **N8** | `S-16`, `S-17` (partial) |
| **N9** | `C-12` (partial) |
| **N10** | `A-10` |
| **N11** | `A-11` |
| **N12** | `A-12` |

## Decisions Needed Before `/b-implement`

1. **Dev Origin & Schemeful Same-Site (`B1`)**: Choose **Option B** (`https://localhost:5173` cross-origin) vs **Option C** (`server.proxy` same-origin). Keep `SameSite=Lax` in either case.
2. **Package & Tooling Approvals (`M10`, `B1`)**:
   - Pin `@microsoft/signalr@10.0.11` (matches `.NET 10 LTS`) instead of `11.0.0`?
   - Pin `msw@2` (avoiding `3.0.13` breaking changes)?
   - Standardize on Tailwind v4 (`4.3.5` + `@tailwindcss/vite`, CSS-first `@theme`) or v3?
   - Use 1-line `.filter(Boolean).join(" ")` for `cn()`, or approve `clsx` + `tailwind-merge`?
   - Approve `@vitejs/plugin-basic-ssl` (needed only if Option B chosen)?
   - Approve `jsdom` + `@testing-library/jest-dom` for Vitest DOM environment?
3. **Baseline Doc Sync (`M12`, `B2`)**: Confirm whether to keep baseline docs untouched (noting supersession in Phase 0 docs) or update `data_models_and_er_diagrams.md` §3, `architecture_decisions_and_folder_structure.md` §4.1, and `development_plan.md` L16/L19.
4. **`CurrentUser` File Layout (`N10`)**: Keep `ICurrentUser` and `CurrentUser` in one file (`Common/Auth/CurrentUser.cs` per `project_rules.md` §1) or split into two files.

# TMS Phase 1 Plan Review Report

**Blockers:** 7 (`B1`–`B7`; 0 need user decision) | **Majors:** 25 (`M1`–`M25`) | **Nits:** 15 (`N1`–`N15`)
**Deduplicated from:** 92 raw findings (9B / 47M / 36N) across 4 parallel reviewers
**Sources:** `C` = `egm-comprehension`, `S` = `egm-structural`, `St` = `egm-style`, `A` = `code-architect`

## Conflicts Resolved

- **`C-8` vs `A-17` (`[EmailAddress]` & whitespace):** `A-17` verified via `dotnet fsi` on .NET 10.0.10 that `EmailAddressAttribute.IsValid("  a@b.com  ")` returns `true` (does **not** reject leading/trailing spaces) and `RequiredAttribute.IsValid("        ")` returns `false` (`400` in model binding). Report uses `A-17`.
- **`C-14` vs `A-16` (`GetMeHandler` `MustChangePassword` source):** `A-16` flagged double-querying `AppDbContext` + `SecurityStampValidator`; `C-14` favored reading `MustChangePassword` from `UserAuthState` (cache first). Report recommends `.AsNoTracking()` for profile fields + `SecurityStampValidator.GetOrLoadAsync` for `MustChangePassword` so `/api/auth/me` never contradicts `MustChangePasswordFilter` (zero extra DB hit when warm).

## Blockers

| ID | Sources | Files | Issue | Concrete Fix | Needs User Decision? |
| --- | --- | --- | --- | --- | --- |
| **B1** | `[C/S]` | `GATES.md:17` (`G3`) | `npx tsc --noEmit && echo TYPECHECK_VERIFIED` fails in Windows PowerShell 5.1 (`&&` invalid syntax). | Replace with `npx tsc --noEmit; if ($LASTEXITCODE -eq 0) { Write-Output 'TYPECHECK_VERIFIED' }` (or `cmd /c ...` if `gate-check.mjs` runs via cmd). | No |
| **B2** | `[C/St]` | `GATES.md` (`G2`, `G4`) | Uncalibrated regex `EXPECT` falsely passes failing runs: `G4` `EXPECT: /Test Files\s+\d+\s+passed/` matches `Test Files 1 failed \| 2 passed`; `G2` `EXPECT: /Passed!/` lacks exit-code/failure guard. | Assert exit code 0, zero `failed` count, and presence of required test file(s)/count. | No |
| **B3** | `[A]` | `src/TMS.Api/Program.cs:13`; `docs/designs/phase-1.md` §2.2, §3.1 | Verified via `dotnet fsi` on .NET 10.0.10: `FilterCollection.Add<AutoValidateAntiforgeryTokenAttribute>()` and `Add<MustChangePasswordFilter>()` wrap in `TypeFilterAttribute` with `Order = 0`, ignoring `IOrderedFilter.Order` (`1000`/`2000`). | Use `options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());` (`Order = 1000`) and `options.Filters.Add<MustChangePasswordFilter>(2000);` (`Order = 2000`). | No |
| **B4** | `[A]` | `docs/designs/phase-1.md` §3.1 | `Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync` cannot bind an instance method on a DI singleton before container build. | Assign an async lambda resolving `GetRequiredService<SecurityStampValidator>()` from `context.HttpContext.RequestServices`. | No |
| **B5** | `[C/S/St/A]` | `docs/designs/phase-1.md:41,46,53,69,82`; `tasks.md:12` | Scoped `LoginHandler` dummy-hash lifetime contradiction (docs say "singleton/handler init", running PBKDF2 per request if placed in scoped constructor). | Store `private static readonly string DummyHash` (computed once) or register a singleton service. | No |
| **B6** | `[S/A]` | `docs/designs/phase-1.md:107`; `tasks.md:17`; `design.md:15` | Test-only `TeamsProbeController` will not be discovered by `WebApplicationFactory<Program>` without explicit application-part registration (note: `AntiforgeryFilterTests.cs:40` already loads full test assembly). | Explicitly call `.AddApplicationPart(typeof(TeamsProbeController).Assembly)` in test host setup. | No |
| **B7** | `[S/A]` | `tests/TMS.Api.Tests/AuthIntegrationTests.cs`; `docs/designs/phase-1.md:107`; `tasks.md:17` | Missing `WebApplicationFactory<Program>` bootstrap & `TMS_Test` isolation spec; `appsettings.json` points to dev `TMS`, and `SchemaAndFilterTests`/`CurrentUserAndSeederTests` run `EnsureDeletedAsync()` on `TMS_Test` under `[Collection("SqlServerDatabase")]`. | Apply `[Collection("SqlServerDatabase")]`, call `UseEnvironment("Testing")`, and override `UseSetting("ConnectionStrings:DefaultConnection", testConnectionString)`. | No |

## Majors

| ID | Sources | Files | Issue | Concrete Fix |
| --- | --- | --- | --- | --- |
| **M1** | `[C/St]` | `docs/designs/phase-1.md:29`; `tasks.md:6` | `SecurityStampValidator.Set` omits `MemoryCacheEntryOptions` (entries live forever if omitted), and `null` caching policy is unspecified. | Extract shared `CreateCacheOptions()` used by both `GetOrLoadAsync` and `Set`; state explicitly whether `null` is cached; document exact `Set(...)` args. |
| **M2** | `[St/A]` | `docs/designs/phase-1.md:19–21` | `Interlocked` `_cacheEpoch` lacks beginner-friendly rationale vs plain `lock`; `Guid.Empty` not rejected; `ClaimsIdentity` omits explicit authentication scheme. | Use `lock (_epochLock)` around epoch read/increment only (never DB queries); reject `Guid.Empty`; pass `CookieAuthenticationDefaults.AuthenticationScheme` to `ClaimsIdentity`. |
| **M3** | `[C/St/A]` | `docs/designs/phase-1.md:28,36,91`; `spec.md:24` | `ValidatePrincipalAsync` behavior on `[AllowAnonymous]` (`login`, `antiforgery`) with stale cookie is unspecified; `SignOutAsync`/`SignInAsync` interaction on `login` unclear; CSRF/middleware placement unconfirmed. | State `[AllowAnonymous]` returns `200` and `ValidatePrincipalAsync` does not short-circuit; clarify `SignOutAsync` + `SignInAsync` on `login` (`SignInAsync` on `login`/`change-password` only); keep CSRF on `POST /api/auth/login` and place `UseAuthentication()` strictly between `UseCors()` and `UseAuthorization()`. |
| **M4** | `[C]` | `docs/designs/phase-1.md:83,94` | `AntiforgeryProblemDetailsFilter` execution order and `EndpointMetadata` vs `IAllowAnonymousFilter` check are unspecified. | Document exact filter order and specify checking `IAllowAnonymous` endpoint metadata (and `AllowDuringPasswordChangeAttribute`). |
| **M5** | `[C/S/A]` | `docs/designs/phase-1.md:50–61,92,113`; `tasks.md:11` | `ChangePasswordRequest.NewPassword` `[MinLength(8)]`/`[MaxLength(128)]` runs before handler steps 1–2 (`401`/`currentPassword 400`) and emits `ValidationProblemDetails` (note `A-17`: `[Required]` already rejects whitespace-only with `400`). | Remove `[MinLength(8)]`/`[MaxLength(128)]` (keep `[Required]` + DoS `[MaxLength(256)]`, validate 8–128 in `PasswordRules.IsValid`) and note `[Required]` rejects whitespace-only in model binding. |
| **M6** | `[C/St/A]` | `docs/designs/phase-1.md:53`; `tasks.md:12`; all Phase 1 docs | Email trimming misconception (`C-8` refuted by `A-17`: `[EmailAddress]` returns `true` for `"  a@b.com  "`); `ToLowerInvariant()`, `StringComparison.Ordinal`, and `whitespace-only -> 400` drift across docs. | Explicitly `.Trim()` and `.ToLowerInvariant()` (do not rely on `[EmailAddress]` to reject spaces); standardize `StringComparison.Ordinal` and `whitespace-only -> 400` across all docs. |
| **M7** | `[C/S/A]` | `docs/designs/phase-1.md:100,104,107`; `tasks.md:12`; `spec.md:24` | `GetMeHandler` signature, `null`/`!IsActive` → `401`, and `MustChangePassword` source (cache vs DB) are underspecified. | Define `HandleAsync(Guid userId, CancellationToken ct)`; query profile fields with `.AsNoTracking()` and read `MustChangePassword` via `SecurityStampValidator.GetOrLoadAsync` (zero extra DB hit when warm, always matches `MustChangePasswordFilter`; note `A-16` single-query trade-off); return `401` if missing or `!IsActive`. |
| **M8** | `[A]` | `docs/designs/phase-1.md`; `project_rules.md` §3.5 | Returning `Result<User>` leaks EF entity (`PasswordHash`, `SecurityStamp`) outside handler. | Return a feature result DTO (`AuthSessionResult` with `UserDto` + `Guid SecurityStamp`). |
| **M9** | `[C/A]` | `docs/designs/phase-1.md:54,56–61` | `LoginHandler` & `ChangePasswordHandler` must load tracked `User` (for `SuccessRehashNeeded`/password update); `ChangePassword` lacks `ICurrentUser` and `SignOutAsync` on `401`; `DbUpdateConcurrencyException` → `409` undocumented. | Specify tracked `User` loads, `ICurrentUser` injection, `SignOutAsync` on `ChangePassword` `401`, and `409` concurrency mapping. |
| **M10** | `[C/S/St/A]` | `docs/designs/phase-1.md`; `Result.cs` | No explicit `ProblemDetails` response shape table (`title`/`detail`/`code`); `Result.cs` has no `Code`; vague `"generic 401"` instead of exact text; `204` response helper unspecified. | Return `NoContent()`/`StatusCode(204)` on `204`, set `ProblemDetails.Title = result.Error`, keep `extensions["code"] = "PASSWORD_CHANGE_REQUIRED"` in `MustChangePasswordFilter`, add an Error Response table, and standardize `"Invalid email or password."`. |
| **M11** | `[S]` | `tasks.md:13`; `PROJECT_RULES.md` §3.3 | `tasks.md:13` does not mandate per-action `[FromServices]` handler injection on `AuthController`. | Add per-action `[FromServices]` explicitly to `tasks.md:13`. |
| **M12** | `[St/A]` | `docs/designs/phase-1.md`; `spec.md` | `IsPersistent = false` omits `Expires`/`Max-Age` from `Set-Cookie` (session cookie); 8-hour sliding expiry lives only inside the encrypted auth ticket. | Assert sliding expiry via `IOptionsMonitor<CookieAuthenticationOptions>` (or decrypted ticket) and document session-cookie semantics. |
| **M13** | `[C/A]` | `src/TMS.Web/src/lib/apiClient.ts:149–155`; `docs/designs/phase-1.md:65–66`; `spec.md:56` | `apiClient.ts` spreads `...options` directly into `fetch()`, leaking `skipAuthRedirect`; unclear if `skipAuthRedirect: true` also skips `unauthorizedHandler()` and `403 PASSWORD_CHANGE_REQUIRED` redirect. | Destructure `skipAuthRedirect`, `body`, `headers`, `method` before `fetch()`; define exact behavior for `401` (skip all three) and `403`. |
| **M14** | `[C/A]` | `docs/designs/phase-1.md:66,118` | `useCurrentUser` omits `401` → `null` vs throw, `staleTime`, and `retry` (`staleTime: 0` triggers immediate `/me` refetch after `LoginPage` `setQueryData`). | Catch `ApiError` `401` → return `null`; rethrow other errors; set `retry: false` and explicit `staleTime`. |
| **M15** | `[C/A]` | `docs/designs/phase-1.md:66,73` | `setUnauthorizedHandler` doesn't choose `setQueryData(null)` vs `removeQueries`; logout sets `null` before `refreshCsrfToken()` (premature `<Navigate>`), runs `cancelQueries` after `POST`, and leaves `401`/failure handling undefined. | Use `skipAuthRedirect: true` + `try/finally`: `cancelQueries` → `POST` → `clear` → `await refreshCsrfToken()` → `setQueryData(["currentUser"], null)` → `navigate("/login")`. |
| **M16** | `[C/S/A]` | `docs/designs/phase-1.md:109,119`; `tasks.md:31`; `spec.md:56–60` | Missing route/state guard matrix; `/change-password` guard is ambiguous/circular and `/login` (already auth) guard is missing. | Add route × state matrix (`loading`, `5xx/network`, `unauth`, `mustChangePassword=true/false` × `/login`, `/change-password`, `/`, `*`); use `AuthGuard` with `allowPasswordChange?: boolean` (and redirect authenticated `/login` users). |
| **M17** | `[S/A]` | `docs/designs/phase-1.md:60–66`; `tasks.md:29,36`; `apiClient.test.ts` | `window.location.pathname` check is bypassed in `defaultRedirect` when `RouterBridge` sets a custom handler and mismatches `MemoryRouter` in tests; `apiClient.test.ts` doesn't reset `unauthorizedHandler`; no reset API for React 19 `<StrictMode>` unmount. | Guard `pathname` inside `403 PASSWORD_CHANGE_REQUIRED` branch; export `resetApiHandlers()` (or accept `null`) for `RouterBridge` cleanup & test `afterEach`; use `pushState` in router tests. |
| **M18** | `[S/A]` | `docs/designs/phase-1.md:119`; `tasks.md:36`; `design.md:13–15` | `AuthFlows.test.tsx` bundles 4 modules vs `PROJECT_RULES.md` §6.2 mirrored test tree. | Split into mirrored test files under `src/__tests__/features/auth/`. |
| **M19** | `[C/S]` | `tasks.md:17–25`; `GATES.md:12`; `spec.md:24–55` | Missing explicit backend test bullets for: `_cacheEpoch`, 5m/15m TTL, `SuccessRehashNeeded`, logout non-rotation, logout while `MustChangePassword=true`, missing DB user, filter fail-closed `401`, `"admin_id"` claims, `AllowRefresh`/`IsPersistent`, check order, and non-trimming. | Add explicit assertion bullets for each item to `tasks.md` 3.1. |
| **M20** | `[S/St]` | `openspec/changes/phase-1/specs/authentication/spec.md:1–60` | Missing `GET /api/auth/me` requirement/scenarios; lines 38 & 47 leak test-only probe controller detail into behavioral spec. | Add `GET /api/auth/me` requirement + failure/edge scenarios; phrase probe routes as "protected non-exempt route". |
| **M21** | `[C/S/St]` | `GATES.md:13,15,25,27,31,39` | Hidden prerequisites (`TMS_Test` bootstrap in `G2`; API/Vite/cert/user-secrets in `G6`); `G5` checks unchanged `src/` not built `dist/`; `G2`/`G4` are ~256/~169-word run-on bullets; `G7` uses uncheckable blanket phrases ("full Task Dashboard", "beginner-friendly rules satisfied"). | Document `G2`/`G6` prerequisites; inspect `dist/` in `G5`; split `G2`/`G4` into concise sub-bullets; replace `G7` blanket phrases with concrete checks. |
| **M22** | `[S]` | `docs/designs/phase-1.md:14` | No rollback/recovery plan (repo is not git-initialized). | Add brief rollback checklist covering added/modified files, packages, and `TMS_Test` state. |
| **M23** | `[St]` | `proposal.md:29`; `docs/designs/phase-1.md:35`; `design.md:9` | Internal jargon ("hostile-review mitigations", `egm-zoom-out`, `YAGNI per ...`) and inaccurate `"1-line SignOutAsync"`. | Replace with plain standalone wording ("edge-case mitigations", factual rationale). |
| **M24** | `[St]` | `spec.md:58` (all 6 docs) | Exact copy for Forgot Password Admin-contact notice is never defined. | Define exact UI copy (`"Forgot your password? Contact your Admin to reset it."`) once and reuse across all docs. |
| **M25** | `[St]` | Cross-doc | Terminology drift (`SecurityStamp`/`security_stamp`, `MustChangePassword`/`mustChangePassword`, `application/problem+json`). | Add a 4-line terminology key and standardize across all docs. |

## Nits

| ID | Sources | Files | Issue | Fix |
| --- | --- | --- | --- | --- |
| **N1** | `[C]` | `docs/designs/phase-1.md:28,91` | Method name drift (`ValidateAsync` vs `ValidatePrincipalAsync`). | Standardize on `ValidatePrincipalAsync`. |
| **N2** | `[C]` | `docs/designs/phase-1.md:36,45,47`; `spec.md:6` | Unspecified claim formats (`ToString()`, `"D"`, reject `Guid.Empty`), `Cookie.Name`, `AllowDuringPasswordChangeAttribute` target constraints, and `NameIdentifier` `Guid.TryParse` guard. | Specify in `docs/designs/phase-1.md`. |
| **N3** | `[C]` | `docs/designs/phase-1.md:48,53–54,56–61,101` | Tracked load/`DbUpdateConcurrencyException`, canonical `ProblemDetails` messages, handler return types, and `ICurrentUser` in `ChangePassword` (see `M9`/`M10`). | Specify inline alongside `M9`/`M10`. |
| **N4** | `[C/St]` | `docs/designs/phase-1.md:72`; `tasks.md:30` | `ChangePasswordPage` client complexity vs confirm-only blocking + error text, `LoginPage` `disabled`/`autoComplete`, and why `change-password` refreshes CSRF. | Clarify in `docs/designs/phase-1.md`. |
| **N5** | `[C/St/A]` | `docs/designs/phase-1.md:67,115`; `apiClient.test.ts` | Nullable reset signature for `RouterBridge` cleanup, sliding renewal (>4h) / `"last auth Set-Cookie header"` wording, and `window.history.replaceState({}, "", "/")` in `apiClient.test.ts` `afterEach`. | Specify exact signature, phrasing, and `afterEach` reset. |
| **N6** | `[S]` | `design.md`; `proposal.md`; `tasks.md` 4.1 | `package-lock.json` omitted from inventory; `CurrentUser.cs` not marked consumed unchanged; `design.md`/`proposal.md` omit `ApiControllerBase.cs`, `GetMeHandler.cs`, test filenames. | Align file inventory across all docs. |
| **N7** | `[S]` | `tasks.md` (headers, 2.3) | Section header gate tags drift from child task tags; no `dotnet build TMS.slnx --nologo` checkpoint at end of 2.3. | Align gate tags and add build checkpoint. |
| **N8** | `[S]` | `proposal.md:29`; `ChangePasswordPage` | `ChangePasswordPage` says "forced/voluntary" but `/` shell has no link; `proposal.md:29` uses plain backtick path to `docs/designs/phase-1.md`. | Label forced-only in Phase 1 and use Markdown link. |
| **N9** | `[S/St]` | `spec.md` | Omits `LoginRequest.Password` `[MaxLength(256)]`, `SuccessRehashNeeded`, singleton/`RequestServices`, `"requests authenticated by the cookie scheme"`, and 15-min absolute cache expiry. | Fold into `spec.md`. |
| **N10** | `[S]` | `docs/designs/phase-1.md`; `GATES.md` (`G7`) | No `ILogger<T>` event/redaction list for `G7`. | Add short logging/redaction note. |
| **N11** | `[St]` | `phase-1.md` §1, :29; `tasks.md:5` | `"UI package"` → `"frontend packages"` (`react-router-dom`); drop unrelated git-repo note from §1 (keep only in rollback section); replace `"acceptable/safer"` with factual ordering effect; drop `"Minimal"` from `ApiControllerBase` and restore `successStatusCode = 200`. | Apply wording edits. |
| **N12** | `[St]` | Cross-doc | Clarify Unicode vs ASCII for `char.IsUpper`/`IsLower`/`IsDigit`; replace `"zero reload/double-redirect"`, `"real 401"`, `"zero self-logout"`, `"minimal authenticated / shell"`; replace `"UserAuthState/DB"` slash with exact call + `Set(...)` args; fix `"Pre-computed dummy hash executes PBKDF2"`; clarify `SignInAsync` runs on `login`/`change-password` only; deduplicate `"(explicitly approved)"`. | Standardize wording. |
| **N13** | `[A]` | `architecture_decisions_and_folder_structure.md:114` | `LogoutHandler.cs` omitted vs baseline doc. | Record explicit deviation (no DB/business logic). |
| **N14** | `[A]` | `GetMeHandler` | Double-query note (`AppDbContext` + `SecurityStampValidator`). | See `M7` recommendation (`GetOrLoadAsync` avoids contradicting `MustChangePasswordFilter` with zero extra DB hit when warm). |
| **N15** | `[A]` | `useCurrentUser` / `LoginPage` | TanStack Query v5 `refetchQueries` doesn't throw unless `throwOnError: true`; `staleTime: 0` triggers immediate `/me` refetch after `setQueryData`. | Document alongside `M14`. |

## Traceability

| Consolidated ID | Raw Findings |
| --- | --- |
| **B1** | `C-1`, `S-1` |
| **B2** | `C-2`, `St-5` (partial), `St-6` (partial) |
| **B3** | `A-1` |
| **B4** | `A-2` |
| **B5** | `C-3`, `S-2`, `St-1`, `A-4` |
| **B6** | `S-3`, `A-20` (partial) |
| **B7** | `S-8`, `A-3` |
| **M1** | `C-4`, `St-21` (partial) |
| **M2** | `St-4`, `A-12` |
| **M3** | `C-6`, `St-23` (partial), `A-20` (partial) |
| **M4** | `C-13` |
| **M5** | `C-7`, `S-4`, `A-17` (note) |
| **M6** | `C-8`, `St-8`, `A-17` |
| **M7** | `C-14`, `S-13`, `A-16` (trade-off note) |
| **M8** | `A-11` |
| **M9** | `C-18` (partial), `C-19` (partial), `A-13` |
| **M10** | `C-19` (partial), `S-10`, `St-7`, `A-14` |
| **M11** | `S-14` |
| **M12** | `St-18` (partial), `A-5` |
| **M13** | `C-9`, `A-6` |
| **M14** | `C-10`, `A-9`, `A-18` (partial) |
| **M15** | `C-12`, `A-10` |
| **M16** | `C-11`, `S-5`, `A-8` |
| **M17** | `S-12`, `A-7` |
| **M18** | `S-6`, `A-19` (partial) |
| **M19** | `C-5`, `S-7` |
| **M20** | `S-9`, `St-11` |
| **M21** | `C-15`, `C-23`, `S-15`, `St-5` (partial), `St-6` (partial), `St-12` |
| **M22** | `S-11` |
| **M23** | `St-2`, `St-3` |
| **M24** | `St-9` |
| **M25** | `St-10` |
| **N1** | `C-16` |
| **N2** | `C-17`, `C-20` |
| **N3** | `C-18`, `C-19` |
| **N4** | `C-21`, `St-20` |
| **N5** | `C-22`, `St-18`, `A-19` (partial) |
| **N6** | `S-16`, `S-17`, `S-20` |
| **N7** | `S-18`, `S-19` |
| **N8** | `S-21`, `S-22` |
| **N9** | `S-23`, `St-25` |
| **N10** | `S-24` |
| **N11** | `St-13`, `St-14`, `St-15`, `St-16` |
| **N12** | `St-17`, `St-19`, `St-21`, `St-22`, `St-23`, `St-24` |
| **N13** | `A-15` |
| **N14** | `A-16` |
| **N15** | `A-18` |

## Resolution Applied

All 7 blockers (`B1`–`B7`) and high-impact majors/nits resolved directly in `docs/designs/phase-1.md`, `GATES.md`, and `openspec/changes/phase-1/*`.

### Design Choices Locked During Resolution
1. **`M5` (`ChangePasswordRequest.NewPassword`):** Remove `[MinLength(8)]` and `[MaxLength(128)]`; keep `[Required]` + DoS `[MaxLength(256)]`, and enforce 8–128 inside `PasswordRules.IsValid` at handler step 3 (so check order `401 -> currentPassword 400 -> PasswordRules 400 -> unchanged 422` holds with uniform `ProblemDetails`; `[Required]` rejects whitespace-only in model binding with `400`).
2. **`M18` (Frontend test layout):** Split `AuthFlows.test.tsx` into mirrored files under `src/TMS.Web/src/__tests__/features/auth/` (`useCurrentUser.test.ts`, `AuthGuard.test.tsx`, `LoginPage.test.tsx`, `ChangePasswordPage.test.tsx`) to match `Documents/project_rules.md` §6.2.
3. **`N8` (`ChangePasswordPage` entry point):** Forced-only in Phase 1 (voluntary link deferred).
4. **`M2` & `N13`:** Use plain `lock (_epochLock)` around `_cacheEpoch` read/increment (never around DB queries) for beginner-friendly C#; keep `LogoutHandler.cs` omitted (recorded deviation from `architecture_decisions_and_folder_structure.md:114`).

## Re-Review Verification
- Independent `code-architect` (`Gemini Helium (High)`) confirmed `B1`–`B7` resolved and caught 2 minor regressions in the revised draft (`{ requestToken }` → `{ token }` matching `AntiforgeryTokenDto.Token`; `EnsureCreatedAsync` → `MigrateAsync()` only for shared `TMS_Test`), plus empirical `G2` `dotnet test` output check (`Test Run Successful.`, not `Failed: 0`). All 3 fixed in `docs/designs/phase-1.md` and `GATES.md`.
- `openspec validate phase-1` and `gate-lint.mjs GATES.md` re-run after final edits.

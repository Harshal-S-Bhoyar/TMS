# TMS Phase 1 Plan Review Report — Round 2 (Post Brevo Email OTP)

**Target:** `docs/designs/phase-1.md`, `GATES.md`, `openspec/changes/phase-1/{proposal,design,tasks,spec}.md`
**Reviewers:** `egm-style` (0B / 9M / 16N), `egm-comprehension` (3B / 9M / 6N), `egm-design` (5B / 9M / 6N), `egm-structural` (1B / 7M / 6N), `code-architect` (3B / 5M / 6N)
**Raw Findings:** 91 (12 Blockers / 39 Majors / 40 Nits)
**Deduplicated:** 9 Blockers (`B1`–`B9`; 1 architecture trade-off: `B7`) | 15 Majors (`M1`–`M15`) | 20 Nits (`N1`–`N20`)

## Reviewer Status

| Reviewer | Status | Raw Counts (B / M / N) |
| --- | --- | --- |
| `egm-style` | completed | 0 / 9 / 16 |
| `egm-comprehension` | completed | 3 / 9 / 6 |
| `egm-design` | completed | 5 / 9 / 6 |
| `egm-structural` | completed | 1 / 7 / 6 |
| `code-architect` | completed | 3 / 5 / 6 |

## Conflicts Resolved

1. **Git status** (`St2-M1`, `C2-13`, `A2-N1` vs `S2-N3`): Git **is** initialized on unborn branch `main` (0 commits yet). `S2-N3` ("not git-initialized") and `docs/designs/phase-1.md:226` are stale. Follow `St2-M1`/`C2-13`/`A2-N1`.
2. **`Brevo:*` config validation** (`D2-M4` vs `A2-M4`): Lazy validation inside `BrevoEmailSender.SendPasswordResetOtpAsync` — simpler, beginner-friendly, and avoids breaking `AntiforgeryFilterTests`/`AuthIntegrationTests` under `Testing` when Brevo secrets are absent.
3. **`User.RowVersion`** (`D2-M5`, `A2-M2`): `User.cs` has **no** `RowVersion` or `[ConcurrencyCheck]`. Remove the phantom `409` concurrency claim from Phase 1 docs (do not alter `User` schema in Phase 1).
4. **`PasswordResetOtp` concurrency** (`D2-B1`, `D2-B5` vs `C2-4`, `A2-M3`): Use atomic EF Core `ExecuteUpdateAsync` + filtered unique index `UX_PasswordResetOtps_OneActivePerUser` — zero extra columns, SQL-Server-enforced, beginner-friendly.
5. **`forgot-password` timing side-channel** (`D2-B3` / `B7`): **User selected Option A (Hardened).** Singleton bounded `OtpEmailQueue` (`Channel<OtpEmailWorkItem>`, capacity `256`, `FullMode = Wait`, non-blocking `Writer.TryWrite` only — never `DropWrite`, which returns `true` and drops silently) + `OtpEmailWorker` (`BackgroundService`, full loop-body `try/catch`, fresh `IServiceScope` per item, `ExecuteDeleteAsync(CancellationToken.None)` wrapped in its own `try/catch` on send failure) + dummy PBKDF2 hash on miss/inactive/cooldown. Does not run external HTTP calls on the request thread.
6. **Rate limiter policy & window** (`C2-1`, `St2-M3`, `D2-M2`, `A2-M1`): Register named per-IP policy `AddPolicy("auth-reset", ...)` with `RateLimitPartition.GetSlidingWindowLimiter` (`PermitLimit = 10`, `Window = 1 min`, `SegmentsPerWindow = 4`, `QueueLimit = 0`), `RejectionStatusCode = 429`, and `OnRejected` writing `429 application/problem+json` + `Retry-After`. In `AuthIntegrationTests`, add a test-only `IStartupFilter` setting a unique `Connection.RemoteIpAddress` per test from a test header so `TestServer` `RemoteIpAddress == null` cannot collide across tests.

## Prioritized Findings (Blockers -> Majors -> Nits)

### Blockers

| ID | Reviewers | Scope | Issue & Fix |
| --- | --- | --- | --- |
| **B1** | `C2-1`, `A2-B1`, `D2-M2`, `A2-M1`, `St2-M3` | `phase-1.md`, `spec.md`, `GATES.md` | `AddRateLimiter()` lacked per-IP `AddPolicy("auth-reset", ...)`, defaulted to empty `503` (not `429 problem+json`), used vague `"e.g. 10 req/min"`, and `TestServer` `RemoteIpAddress == null` collides across tests. Fix: sliding window 10/min/IP (`SegmentsPerWindow = 4`, `QueueLimit = 0`), `RejectionStatusCode = 429`, `OnRejected` with `Retry-After` + `problem+json`, test-only `IStartupFilter` for unique test IPs. |
| **B2** | `D2-B1`, `C2-4`, `A2-M3` | `VerifyResetOtpHandler` | Read-then-increment lets parallel requests bypass 5-attempt lockout. Fix: atomic `ExecuteUpdateAsync` claiming an attempt (`FailedAttempts < 5`, `UsedAt IS NULL`, `ResetTokenHash IS NULL`, `ExpiresAt > @now`) *before* PBKDF2 verify. |
| **B3** | `D2-B4`, `C2-4`, `A2-M3` | `ForgotPasswordHandler`, `AppDbContext` | Parallel requests can insert 2 active OTPs or leak `409` on unique index conflict. Fix: filtered unique index `UX_PasswordResetOtps_OneActivePerUser` on `(UserId) WHERE [UsedAt] IS NULL`, wrap invalidation + insert in DB transaction, catch SQL `2601`/`2627` and return generic `200`. |
| **B4** | `D2-B5`, `C2-4`, `A2-M3` | `ResetPasswordHandler` | Parallel requests carrying the same `resetToken` can double-use it. Fix: DB transaction + atomic `ExecuteUpdateAsync` matching `Id`, `UserId`, `UsedAt IS NULL`, `ResetTokenHash`, `ExpiresAt > @now`. |
| **B5** | `C2-2`, `D2-M3`, `St2-M4`, `C2-8`, `A2-N2` | `ForgotPasswordHandler`, `OtpEmailWorker`, `BrevoEmailSender` | Ambiguous Brevo send-failure behavior; setting `UsedAt` left `CreatedAt` triggering a 60s self-DoS. Fix: `BrevoEmailSender` throws without logging; `OtpEmailWorker` (or `ForgotPasswordHandler` when `TryEnqueue == false`) logs `userId` + status code only, deletes unsent row with `CancellationToken.None` (no 60s cooldown lockout), and returns generic `200`. Under Option A, OTP #1 is committed invalidated before worker sends OTP #2 (accepted trade-off; user retries immediately on failure). |
| **B6** | `C2-3`, `D2-B2`, `A2-B3`, `C2-18` | `AuthController.ResetPassword`, `ForgotPasswordPage` | `mustChangePassword === true` user resetting via `/forgot-password` retains stale cookie, stale `["currentUser"]` cache (bouncing back to `/change-password`), and stale CSRF token. Fix: call `HttpContext.SignOutAsync(...)` if authenticated on `ResetPassword`; in `ForgotPasswordPage` Step 3 success, `cancelQueries`, `setQueryData(["currentUser"], null)`, and `refreshCsrfToken()` before `navigate("/login", { replace: true, state: { resetSuccess: true } })`. |
| **B7** | `D2-B3` | `ForgotPasswordHandler`, `OtpEmailQueue`, `OtpEmailWorker` | Sync Brevo HTTP call (300–1500ms) vs immediate miss (~2ms) leaks account existence via timing. **Resolved (Option A):** bounded `Channel<OtpEmailWorkItem>` (256 cap, `FullMode = Wait`, non-blocking `TryWrite`) + `BackgroundService` worker + dummy PBKDF2 hash. |
| **B8** | `A2-B2` | `src/TMS.Api/TMS.Api.csproj`, `tasks.md`, `G6` | Verified `TMS.Api.csproj` has no `<UserSecretsId>`, so `dotnet user-secrets set` fails. Fix: add `dotnet user-secrets init --project src/TMS.Api` step and track `TMS.Api.csproj` in §4/§5. |
| **B9** | `S2-B1` | `GATES.md` (`G8`) | PowerShell 5.1 strips backticks inside double-quoted `node -e "..."`, breaking `/no \`PasswordResetTokens\` tables/i`. Fix: use `/no\s+\x60?PasswordResetTokens\x60?\s+tables/i`. |

### Majors (`M1`–`M15`)

- **M1** (`D2-M5`, `A2-M2`): Remove phantom `409` concurrent `User` update claim (`User.cs` has no `RowVersion`).
- **M2** (`D2-M4`, `A2-M4`, `C2-7`, `D2-M9`): Lazy `Brevo:*` validation in `SendPasswordResetOtpAsync`; exact Brevo v3 JSON (`sender: { email, name }`, `to: [{ email }]`, `subject`, `textContent`); default blank `SenderName` to `"TMS"`; log `(int)response.StatusCode` only (never raw `4xx` body, `toEmail`, `api-key`, `otpCode`); add unit test with stub `HttpMessageHandler`.
- **M3** (`D2-M1`, `C2-8`): Dummy PBKDF2 verify on missing/inactive/no-OTP in `VerifyResetOtpHandler`; check `result != PasswordVerificationResult.Failed`.
- **M4** (`C2-5`, `D2-M6`, `S2-M4`, `St2-M8`): Add `[RegularExpression(@"^\d{6}$")]` on `Otp` (trimmed before validation), `[RegularExpression(@"^[0-9a-fA-F]{64}$")]` on `ResetToken` (trimmed), define `ForgotPasswordRequest` attrs + `ForgotPasswordDto` (or anonymous `{ message }`), rename `VerifyResetOtpResponse.cs` → `ResetTokenDto.cs`, separate model-binding `400` from handler check order.
- **M5** (`C2-6`, `D2-M7`, `S2-M3`): State old-password reuse allowed on `reset-password` (avoids oracle), confirm `resetToken` stays usable after `PasswordRules` `400`, apply `email.Trim().ToLowerInvariant()` in Steps 1–3, add `409`/`429` to §3.2 table, add missing `spec.md` scenarios (`429`, Brevo failure, `reset-password` edge cases, `ForgotPasswordPage` Route × State).
- **M6** (`C2-10`, `St2-M5`): Define verbatim UI copy (`LoginPage` reset notice, `ForgotPasswordPage` cooldown note + 60s disabled `"Resend code"` button, Step 3 expired-token recovery `"Request a new code"`, `429` error display, `"Back to sign in"` link, `ChangePasswordPage` mismatch `"Passwords do not match."`).
- **M7** (`St2-M6`): Fix `docs/designs/phase-1.md:8` middleware order to `UseRateLimiter(), UseAuthentication()`.
- **M8** (`St2-M7`): Change `"after 5 wrong attempts"` to `"on the 5th wrong attempt (FailedAttempts >= 5)"`.
- **M9** (`St2-M1`, `St2-M2`): Fix git status wording (initialized, unborn branch `main`, 0 commits) and env-var double-underscore syntax (`Brevo__ApiKey`, `Brevo__SenderEmail`, `Brevo__SenderName`) in `proposal.md`.
- **M10** (`C2-9`, `D2-M8`, `A2-M5`): Expand `G2`/`G4` test bullets (DB timestamp mutation, singleton `FakeEmailSender` + `Clear()`, `429` + `Retry-After` + CORS, parallel `verify-reset-otp` / `reset-password` / `forgot-password` races, User A token + User B email `400`, `mustChangePassword === true` cookie clear + cache clear + CSRF refresh, Brevo failure row removal, weak password preserves `resetToken`, old-password reuse, CSRF `400` on OTP endpoints) and unique emails per test in `AuthIntegrationTests`.
- **M11** (`C2-11`, `St2-M9`, `S2-M7`): Tighten `G8` regexes (no `no SMTP`/`without SMTP`/`ask your Admin`; `GATES.md` excluded from its own scan because it contains the banned regex definitions), add `G8` read-only docs note matching `OWNS:`, strip ANSI codes + reject `Skipped` + verify all 6 mirrored filenames in `G4`.
- **M12** (`S2-M2`): Add `Skipped:` guard and missing bullets to `G2`.
- **M13** (`C2-12`): Add `dotnet ef database update` and `ASPNETCORE_ENVIRONMENT=Development` to `G6`; check `appsettings.Example.json` in `G7`.
- **M14** (`S2-M1`): Add `<ts>_AddPasswordResetOtps.Designer.cs` and `AppDbContextModelSnapshot.cs` to §4, §5, and `tasks.md` 1.3.
- **M15** (`S2-M5`, `S2-M6`): Add `AppDbContext.cs` to `proposal.md`; align `design.md`; sync `Documents/project_rules.md` §1 layout tree.

### Nits (`N1`–`N20`)

All 20 nits applied inline during remediation (`PasswordResetOtp` singular/plural, `"7 new auth endpoints (8 total)"`, Terminology Key updates, prose cleanup, `appsettings*.json`, all 3 `Brevo:*` keys in `tasks.md`, §1.1 seam list, rollback `TMS_Test` + `dotnet ef migrations remove`, reverse-proxy caveat, `ponytail:` retention note, OTP #1-after-#2 note, `ResetToken` trimming + `ToUpperInvariant()`, TS interfaces list, `G2`/`G4` regex ceiling note, `mustChangePassword === true` rationale, `ResetTokenHash == null` guard, promote `Error Response Table` & `Logging & Redaction` to H3, `Inter` + `Material+Symbols+Rounded` in `G5`, `Otp` non-digit handling, `CancellationToken.None` on cleanup, `setRedirectHandler(null)` semantics, `ForgotPasswordPage` ~150-line ceiling, **replace** `Program.cs:13`).

## Resolution Applied

All 9 blockers (`B1`–`B9`), all 15 majors (`M1`–`M15`), and all nits (`N1`–`N20`) resolved across `docs/designs/phase-1.md`, `GATES.md`, `openspec/changes/phase-1/{proposal,design,tasks,specs/authentication/spec}.md`, and `Documents/project_rules.md`. `B7` resolved with **Option A** (`OtpEmailQueue` + `OtpEmailWorker`) per user instruction.

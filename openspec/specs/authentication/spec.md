# authentication Specification

## Purpose

Defines cookie-based authentication, identity-bound antiforgery protection, `SecurityStamp` session revocation, forced password change, Brevo Email OTP self-service password reset, role-aware `UserDto` routing, and safe SPA auth guard behavior across TMS.

## Requirements

### Requirement: Cookie Login & Generic Error Handling
`POST /api/auth/login` SHALL authenticate active users by trimmed, `ToLowerInvariant()`-normalized email using `PasswordHasher<User>` (`LoginRequest.Email` and `LoginRequest.Password` capped at `[MaxLength(256)]`, passwords never trimmed), emit an `HttpOnly`, `Secure`, `SameSite=Lax` session cookie (`IsPersistent = false`, `AllowRefresh = true`, 8-hour sliding ticket expiration) containing `ClaimTypes.NameIdentifier`, `ClaimTypes.Email`, `ClaimTypes.Role`, `"admin_id"` (when non-null), and `"security_stamp"` with `CookieAuthenticationDefaults.AuthenticationScheme`, and return `200 OK` with `{ id, email, role, adminId, mustChangePassword }` (`role` serialized as string). Wrong email, wrong password, or inactive user SHALL execute `VerifyHashedPassword` against a process-wide static dummy hash when missing/inactive and return an identical `401 application/problem+json` response with `title: "Invalid email or password."`. On `PasswordVerificationResult.SuccessRehashNeeded`, the API SHALL rehash and save without rotating `SecurityStamp` (logging a warning on `DbUpdateConcurrencyException` if deleted mid-update without failing login).

#### Scenario: Active user signs in with mixed-case padded email
- **WHEN** an active user (including `MustChangePassword = true`) posts valid credentials with mixed-case whitespace-padded email and a valid CSRF token
- **THEN** the API returns `200 OK` with string `role`, `Set-Cookie` (`HttpOnly`, `Secure`, `SameSite=Lax`), and expected `UserDto`

#### Scenario: Wrong credentials or inactive user
- **WHEN** an unknown email, wrong password, or `IsActive = false` user calls `POST /api/auth/login`
- **THEN** the API returns `401 application/problem+json` with `title: "Invalid email or password."` without revealing which check failed

#### Scenario: Legacy hash triggers automatic rehash
- **WHEN** an active user logs in with a password hash returning `SuccessRehashNeeded`
- **THEN** the API saves the upgraded hash without rotating `SecurityStamp` and returns `200 OK`

### Requirement: Identity-Bound Antiforgery & Cookie-Scheme Error Responses
Requests authenticated by the cookie scheme SHALL NOT issue `302` redirects; unauthenticated requests SHALL return `401 application/problem+json` (`title: "Authentication required."`) and denied requests SHALL return `403 application/problem+json` (`title: "Access denied."`). A pre-login CSRF token SHALL fail with `400 application/problem+json` on post-login mutating endpoints, while a token fetched after login SHALL succeed. `[AllowAnonymous]` endpoints SHALL still execute normally when presented with a stale or revoked cookie.

#### Scenario: Pre-login CSRF token used after login
- **WHEN** a client fetches CSRF before login, logs in, and posts to `/api/auth/logout` with the pre-login token
- **THEN** the API returns `400 application/problem+json`

#### Scenario: Unauthenticated request to protected route
- **WHEN** an unauthenticated client calls a protected route
- **THEN** the API returns `401 application/problem+json` (not `302`)

### Requirement: Current User Endpoint (`GET /api/auth/me`)
`GET /api/auth/me` (`[Authorize]`, `[AllowDuringPasswordChange]`) SHALL return `200 OK` with `UserDto` for active authenticated users, reading profile fields via `.AsNoTracking()` and `MustChangePassword` via `SecurityStampValidator.GetOrLoadAsync`, and SHALL return `401 application/problem+json` when unauthenticated, missing, or inactive.

#### Scenario: Authenticated user retrieves profile
- **WHEN** an active user (including `MustChangePassword = true`) calls `GET /api/auth/me`
- **THEN** the API returns `200 OK` with `{ id, email, role, adminId, mustChangePassword }` matching cached/DB `MustChangePassword`

#### Scenario: Unauthenticated caller requests profile
- **WHEN** a caller without a valid auth cookie calls `GET /api/auth/me`
- **THEN** the API returns `401 application/problem+json`

### Requirement: Instant Revocation via `SecurityStampValidator`
Singleton `SecurityStampValidator` SHALL cache `UserAuthState(SecurityStamp, IsActive, MustChangePassword)` in `IMemoryCache` with shared `CreateCacheOptions()` (5-minute sliding and 15-minute absolute expiration), without caching `null`, guarded by a plain `lock (_epochLock)` monotonic `_cacheEpoch` against stale DB reads, resolving scoped `AppDbContext` from `RequestServices`. Missing, malformed, or `Guid.Empty` claims, missing DB user, `IsActive = false`, or stamp mismatch SHALL reject the principal, emit a cookie-clearing `Set-Cookie`, and result in `401 application/problem+json` on `[Authorize]` endpoints.

#### Scenario: Rotated stamp, deactivated user, or missing user
- **WHEN** `SecurityStamp` is rotated, `IsActive` is set to `false`, or the user row is deleted and cache misses, is evicted, or expires after the 15-minute absolute TTL
- **THEN** the next request to a protected route returns `401 application/problem+json` and emits a cookie-clearing `Set-Cookie`

#### Scenario: Malformed or empty cookie claims
- **WHEN** an auth cookie contains a missing, malformed, or `Guid.Empty` `ClaimTypes.NameIdentifier` or `"security_stamp"`
- **THEN** the validator rejects the principal, clears the cookie, and protected routes return `401 application/problem+json`

### Requirement: Server-Enforced Forced Password Change
Global `MustChangePasswordFilter` (`Order = 2000`, strictly after `AutoValidateAntiforgeryTokenAttribute` at `Order = 1000`) SHALL block authenticated users with `MustChangePassword = true` using `403 application/problem+json` with `title: "Password change required."` and `code: "PASSWORD_CHANGE_REQUIRED"` on every action except `IAllowAnonymous` (`antiforgery`, `login`, `forgot-password`, `verify-reset-otp`, `reset-password`) and `[AllowDuringPasswordChange]` (`GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout`). If `NameIdentifier` is invalid or `state` is `null` or `!state.IsActive`, it SHALL fail closed with `401 application/problem+json` and sign out.

#### Scenario: Missing CSRF beats forced password change block
- **WHEN** a `MustChangePassword = true` user sends a `POST` without CSRF token to a protected non-exempt route or `/api/auth/change-password`
- **THEN** the API returns `400 application/problem+json` (not `403`)

#### Scenario: Forced user calls protected non-exempt route
- **WHEN** a `MustChangePassword = true` user calls a protected non-exempt route (including when `MustChangePassword` is flipped `true` in SQL Server and cache is evicted)
- **THEN** the API returns `403 application/problem+json` with `code: "PASSWORD_CHANGE_REQUIRED"`

#### Scenario: Missing or inactive user fails closed
- **WHEN** an authenticated request reaches `MustChangePasswordFilter` and the user row is missing or `IsActive = false`
- **THEN** the filter signs out and returns `401 application/problem+json`

### Requirement: Self-Service Password Change & Cookie Refresh
`ChangePasswordRequest` SHALL require `[Required]` + `[MaxLength(256)]` on `CurrentPassword` and `NewPassword` (without `[MinLength(8)]` or `[MaxLength(128)]`; model binding rejects missing or whitespace-only strings with `400 ValidationProblemDetails` before the handler runs). Inside `ChangePasswordHandler`, checks SHALL run in order: active user (`401` + sign-out) → `currentPassword` (`400`) → `PasswordRules` (`400`: 8–128 chars, ≥1 ASCII uppercase, ≥1 ASCII lowercase, ≥1 ASCII digit) → `string.Equals(..., StringComparison.Ordinal)` unchanged (`422`), without trimming passwords. On success it SHALL set `MustChangePassword = false`, rotate `SecurityStamp`, invalidate active `PasswordResetOtps` inside a DB transaction, evict `SecurityStampValidator` cache, re-issue the auth cookie via `SignInAsync`, and return `204 No Content`.

#### Scenario: Successful password change keeps caller signed in
- **WHEN** a `MustChangePassword = true` user submits valid `currentPassword` and compliant `newPassword`
- **THEN** the API returns `204 No Content`, the old cookie returns `401 application/problem+json`, the last auth `Set-Cookie` passes a protected non-exempt route with `200`, and `GET /api/auth/me` returns `mustChangePassword: false`

#### Scenario: Wrong current password, weak password, or unchanged password
- **WHEN** an active user submits wrong `currentPassword`, weak/boundary `newPassword` (`7` chars, `129` chars, missing ASCII uppercase/lowercase/digit), or identical `newPassword`
- **THEN** the API returns `400 application/problem+json` for wrong/weak/boundary and `422 application/problem+json` for unchanged; missing or whitespace-only inputs fail model binding with `400 ValidationProblemDetails`

### Requirement: Brevo Email OTP Self-Service Password Reset
The API SHALL provide a 3-step, CSRF-enforced, rate-limited (`AddPolicy("auth-reset", ...)`, per-IP sliding window `10` requests per `1` minute, `SegmentsPerWindow = 4`, `QueueLimit = 0`, `RejectionStatusCode = 429`, `OnRejected` returning `429 application/problem+json` with `title: "Too many requests. Try again later."` and `Retry-After`) self-service password reset backed by `PasswordResetOtps` (with filtered unique index `UX_PasswordResetOtps_OneActivePerUser` on `(UserId) WHERE [UsedAt] IS NULL`) and `IEmailSender` (`BrevoEmailSender` calling `POST https://api.brevo.com/v3/smtp/email` with secrets from dev-only `src/TMS.Api/.env` via `LoadDevBrevoEnvFile` or `Brevo__*` env vars, eagerly validated outside `Testing`):
1. `POST /api/auth/forgot-password` (`{ email }`) SHALL normalize `email.Trim().ToLowerInvariant()`, always return generic `200 OK` `{ message: "If an account exists for that email, a verification code has been sent." }` (running a dummy PBKDF2 hash on miss/inactive/cooldown), enforce a 60-second per-user cooldown, invalidate prior unused OTPs and insert a new `IPasswordHasher<User>`-hashed 6-digit CSPRNG OTP (`10`-minute expiry) inside a short transaction (catching SQL `2601`/`2627` → generic `200`), and enqueue an `OtpEmailWorkItem` onto singleton bounded `OtpEmailQueue` (`Channel<OtpEmailWorkItem>`, capacity `256`, `FullMode = Wait`, calling `Writer.TryWrite` only so it stays non-blocking and returns `false` when full) so the handler does not run a Brevo HTTP call on the request thread. If `TryEnqueue` returns `false`, `ForgotPasswordHandler` SHALL log a warning with `userId` only, delete the unsent row (`ExecuteDeleteAsync(CancellationToken.None)`), and return generic `200 OK`. `OtpEmailWorker` (`BackgroundService`) SHALL wrap its per-item loop body in `try/catch` (stopping cleanly when `stoppingToken` cancels) and send queued emails asynchronously inside a fresh `IServiceScope`; if `BrevoEmailSender` throws on non-2xx or timeout (without logging inside the sender), `OtpEmailWorker` SHALL log a warning with `userId` (and HTTP status code only, never raw body/email/key/OTP) and delete the unsent row inside its own `try/catch` (`CancellationToken.None`, checking `UsedAt == null && ResetTokenHash == null`).
2. `POST /api/auth/verify-reset-otp` (`{ email, otp }`) SHALL validate `Otp` as 6 ASCII digits (`[RegularExpression(@"^\d{6}$")]`, rejecting malformed inputs in model binding without burning `FailedAttempts`), normalize email, run dummy PBKDF2 verify when no active OTP exists, atomically claim an attempt via `ExecuteUpdateAsync` (`FailedAttempts < 5`, `UsedAt IS NULL`, `ResetTokenHash IS NULL`, `ExpiresAt > now`) before verifying (`result != PasswordVerificationResult.Failed`), invalidate the OTP **on the 5th wrong attempt** via unconditional DB-side `ExecuteUpdateAsync` (`FailedAttempts >= 5 && ResetTokenHash == null && UsedAt == null`), and on match atomically store an uppercase SHA-256 hex `ResetTokenHash` of a 32-byte CSPRNG `resetToken` (`5`-minute expiry) and return `200 OK { resetToken }`.
3. `POST /api/auth/reset-password` (`{ email, resetToken, newPassword }`) SHALL normalize email and uppercase `ResetToken` (`^[0-9a-fA-F]{64}$`), validate `PasswordRules` **first** (`400`, leaving `resetToken` unused), allow reusing the current password, verify active user + `FixedTimeEquals` hash match + consume the row atomically inside a DB transaction (`ExecuteUpdateAsync` checking `Id`, `UserId`, `UsedAt IS NULL`, `ResetTokenHash`, `ExpiresAt > now`), update `PasswordHash`, set `MustChangePassword = false`, rotate `SecurityStamp`, evict `SecurityStampValidator` cache, call `SignOutAsync` if authenticated, and return `204 No Content` (invalid/expired reset returns `400` with `code: "RESET_SESSION_INVALID"`).

#### Scenario: Unknown or inactive email does not enumerate accounts
- **WHEN** a caller submits an unknown or inactive email to `POST /api/auth/forgot-password`
- **THEN** the API returns `"If an account exists for that email, a verification code has been sent."` (`200 OK`) and sends zero emails

#### Scenario: Rate limit exceeded on forgot-password endpoints
- **WHEN** a single IP sends more than `10` requests within `1` minute to endpoints using `"auth-reset"`
- **THEN** the API returns `429 application/problem+json` with `title: "Too many requests. Try again later."` and a `Retry-After` header

#### Scenario: Brevo send failure does not leak or lock out user
- **WHEN** `IEmailSender` throws an HTTP error or timeout in `OtpEmailWorker` (or `OtpEmailQueue.TryEnqueue` returns `false`)
- **THEN** the unsent OTP row is deleted (`CancellationToken.None`, only when `UsedAt == null && ResetTokenHash == null`), zero secrets/email/raw body are logged, and the HTTP response remained the generic `200 OK` message so the user can retry immediately

#### Scenario: Full 3-step Brevo OTP reset succeeds and revokes old sessions
- **WHEN** an active user requests an OTP, verifies the 6-digit code, and submits a compliant new password with the returned `resetToken`
- **THEN** the API returns `204 No Content`, invalidates prior cookies (`401`, emitting cookie-clearing `Set-Cookie` if caller was authenticated), sets `MustChangePassword = false`, and allows login with the new password

#### Scenario: Weak password on reset preserves token; mismatched user or inactive user fails
- **WHEN** a caller submits a weak password with a valid `resetToken`, submits User A's `resetToken` with User B's email, or submits a reset for a deactivated user
- **THEN** weak password returns `400 application/problem+json` leaving `resetToken` unused; mismatched email/token or inactive user returns `400 application/problem+json` without updating any password

#### Scenario: Wrong OTP locks out on the 5th attempt (including concurrent requests)
- **WHEN** 5 wrong OTPs are submitted (sequentially or in parallel) for the same reset request
- **THEN** atomic `ExecuteUpdateAsync` enforces the limit and sets `UsedAt != null` on the 5th wrong attempt so even the real OTP returns `400 application/problem+json`

### Requirement: Logout Endpoint
`POST /api/auth/logout` (CSRF-enforced, `[Authorize]`, `[AllowDuringPasswordChange]`) SHALL clear the auth cookie and return `204 No Content` without rotating `SecurityStamp`.

#### Scenario: Authenticated user logs out with valid CSRF token
- **WHEN** an authenticated user (including `MustChangePassword = true`) posts to `/api/auth/logout` with a valid post-login `X-CSRF-TOKEN`
- **THEN** the API clears the auth cookie and returns `204 No Content` without modifying `SecurityStamp` in SQL Server

### Requirement: Frontend Auth Screens, Routing & Redirect Hygiene
The SPA SHALL use `react-router-dom` with `/login`, `/forgot-password`, `/change-password`, `/`, and `*` catch-all governed by the Route × State matrix in `docs/designs/phase-1.md`. `apiClient.ts` SHALL destructure `skipAuthRedirect` before calling `fetch()`, surface `429 ProblemDetails.title`, and expose `resetApiHandlers()`. `useCurrentUser` SHALL map `401` → `null` (`retry: false`, `staleTime: 60_000`). `LoginPage` SHALL render a `"Forgot password?"` link to `/forgot-password`, inline `401` errors, `"Password reset complete. Sign in with your new password."` when `location.state?.resetSuccess === true`, and `refreshCsrfToken()` post-login. `ForgotPasswordPage` SHALL implement the 3-step Email → 6-digit OTP → New Password + Confirm flow (keeping `resetToken` in React state only, 60s disabled `"Resend code"` countdown, `"Back to sign in"` link, Step 3 expired-token `"Request a new code"` recovery, inline `400`/`429` errors). `ChangePasswordPage` (forced-only in Phase 1) SHALL disable submit while pending, check confirm match (`"Passwords do not match."`), call `refreshCsrfToken()`, and await `currentUser` refetch (`throwOnError: true`) before navigating to `/`. Logout SHALL use `skipAuthRedirect: true` inside `try/catch/finally` (staying on `/` with inline alert `"Could not sign out. Please try again."` on error).

#### Scenario: Forced password change and sign-out flow in SPA
- **WHEN** an unauthenticated user visits `/`, signs in with `mustChangePassword: true`, updates their password, and clicks Sign Out
- **THEN** `AuthGuard` routes `/` → `/login` → `/change-password`, `ChangePasswordPage` awaits `currentUser` refetch before navigating to `/`, and Sign Out clears the session and returns to `/login`

#### Scenario: Forgot Password route matrix and authenticated reset recovery
- **WHEN** `/forgot-password` is visited during `isPending`, `isError`, unauthenticated, or `mustChangePassword === true`, or when `mustChangePassword === false`
- **THEN** the first four states render `ForgotPasswordPage` and `mustChangePassword === false` redirects to `/`; when an authenticated `mustChangePassword === true` user completes Step 3, `ForgotPasswordPage` cancels/clears `["currentUser"]` and calls `refreshCsrfToken()` before navigating to `/login` with `resetSuccess: true` (no bounce back to `/change-password`)

#### Scenario: User completes Forgot Password OTP flow in SPA
- **WHEN** an unauthenticated user clicks `"Forgot password?"` on `/login`, enters their email, enters the 6-digit OTP, and enters matching compliant passwords
- **THEN** `ForgotPasswordPage` completes all 3 API steps with `skipAuthRedirect: true` and navigates to `/login` showing `"Password reset complete. Sign in with your new password."`

#### Scenario: Protected `401` clears auth cache and avoids redirect loop
- **WHEN** a protected API call (without `skipAuthRedirect`) returns `401`
- **THEN** `apiClient.ts` clears CSRF token, calls `unauthorizedHandler` to set `["currentUser"]` to `null`, and redirects to `/login`

#### Scenario: `403 PASSWORD_CHANGE_REQUIRED` on `/change-password` does not self-redirect
- **WHEN** a request without `skipAuthRedirect` returns `403 PASSWORD_CHANGE_REQUIRED` while `window.location.pathname === "/change-password"`
- **THEN** `apiClient.ts` does not invoke `redirectHandler("/change-password")`

### Requirement: Role-Aware `UserDto` & Decoupled Session Result
`POST /api/auth/login` and `GET /api/auth/me` SHALL include freshly computed `isTeamLead` (`bool`) and `defaultRoute` (`"/super-admin" | "/admin" | "/team-lead" | "/member"`) on `UserDto` via `UserRouteHelper` (never stored in auth cookies). `AuthSessionResult` SHALL hold claim fields directly alongside optional `UserDto? User` so `ChangePasswordHandler` skips querying `TeamMemberships`. `AuthController.Login` SHALL guard `result.Value.User == null`, and `SignInSessionAsync` SHALL read claim fields from `AuthSessionResult`.

#### Scenario: Login and Me return computed role route
- **WHEN** a `SuperAdmin`, `Admin`, `Standard` user with a `TeamLead` membership, or `Standard` user without one calls `POST /api/auth/login` or `GET /api/auth/me`
- **THEN** `UserDto` returns matching `isTeamLead` and `defaultRoute`

### Requirement: Password Change Lock Order & Concurrency Handling
`ChangePasswordHandler` SHALL update `PasswordResetOtps -> Users` inside its transaction (matching `Auth/ResetPasswordHandler` and `Users/AdminResetPasswordHandler`) to prevent AB-BA deadlocks. If the conditional `Users` update affects `!= 1` row, it SHALL roll back OTP invalidation, call `_stampValidator.Evict(user.Id)`, and return `401 application/problem+json` (`"Authentication required."`), matching Phase 1 so `AuthController.ChangePassword` signs out the revoked session cookie.

#### Scenario: Concurrent change-password rolls back OTP invalidation
- **WHEN** the conditional `Users` update in `ChangePasswordHandler` affects `!= 1` row
- **THEN** the transaction rolls back OTP invalidation, evicts the cached stamp, and returns `401 application/problem+json`

### Requirement: Safe Route Guard Precedence & Direct Post-Password-Change Redirect
`AuthGuard` SHALL enforce route precedence:
1. Unauthenticated (`!user`) → `/login` (except `/login` and `/forgot-password`).
2. `useCurrentUser()` `isPending`/`isError` on `/forgot-password` → allow `/forgot-password`.
3. `user.mustChangePassword === true` → `/change-password` (except `/change-password` and `/forgot-password`).
4. Authenticated role mismatch → redirect to `safeDefaultRoute(user)`.

`safeDefaultRoute(user)` SHALL accept `user.defaultRoute` only if in `["/super-admin", "/admin", "/team-lead", "/member"]`; otherwise it SHALL derive the fallback from `user.role` and `user.isTeamLead` (never `"/login"` for authenticated users, and never redirecting to the current pathname). After `204` on `/change-password`, `ChangePasswordPage` SHALL refetch `/me` and navigate directly to `safeDefaultRoute(updatedUser)`; if refetch fails, it SHALL show an inline error banner with retry and `/login` link.

#### Scenario: Malformed defaultRoute does not loop to login
- **WHEN** an authenticated user with `mustChangePassword: false` has a malformed or missing `defaultRoute`
- **THEN** `safeDefaultRoute(user)` derives their route from `user.role` and `user.isTeamLead` without redirecting to `/login`

#### Scenario: ChangePasswordPage redirects straight to defaultRoute or shows retry on refetch failure
- **WHEN** `POST /api/auth/change-password` returns `204`
- **THEN** `ChangePasswordPage` navigates directly to `safeDefaultRoute(updatedUser)` on `/me` refetch success, or renders an inline error banner with retry and `/login` link on refetch failure

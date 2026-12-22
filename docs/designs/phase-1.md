# TMS Phase 1 Design Spec — Custom Auth, Forced Password Change, Revocation & Brevo Email OTP Reset

## 1. Grounding & Terminology

### 1.1 Baseline & Impacted Seams
- Phase 0 baseline verified green: `dotnet build TMS.slnx --nologo` (`0 Warning(s), 0 Error(s)`), `dotnet test TMS.slnx --nologo --no-build` (`17/17 passed`), frontend `tsc --noEmit` (`0`), `vitest --run` (`1 file, 6/6 passed`), `vite build` (`0`).
- Existing Phase 0 seams:
  - `src/TMS.Api/Program.cs` (modified: adds dev-only allowlisted `LoadDevBrevoEnvFile` for `src/TMS.Api/.env`, eager startup validation for `Brevo:ApiKey` and `Brevo:SenderEmail` outside `Testing`, `AddMemoryCache()`, `IPasswordHasher<User>`, `SecurityStampValidator`, `OtpEmailQueue`, `AddHostedService<OtpEmailWorker>()`, auth handlers, `AddHttpClient<IEmailSender, BrevoEmailSender>()`, `AddRateLimiter()`, `AddAuthentication().AddCookie()`, replaces line 13 with `new AutoValidateAntiforgeryTokenAttribute()`, adds `MustChangePasswordFilter(2000)`, `app.UseRateLimiter()`, `app.UseAuthentication()`).
  - `src/TMS.Api/TMS.Api.csproj` (modified: `<UserSecretsId>` retained from init; dev secrets come from gitignored `src/TMS.Api/.env` and `src/TMS.Api/appsettings.Development.json`).
  - `src/TMS.Api/Common/Data/AppDbContext.cs` (modified: adds `DbSet<PasswordResetOtp>` + `ConfigurePasswordResetOtp` + `AddPasswordResetOtps` EF Core migration, updating `AppDbContextModelSnapshot.cs`).
  - `src/TMS.Api/appsettings.Example.json` (modified: adds placeholder values only for `Brevo:ApiKey`, `Brevo:SenderEmail`, `Brevo:SenderName`).
  - `src/TMS.Api/Features/Auth/AuthController.cs` (modified: inherits `ApiControllerBase`, keeps `GET /api/auth/antiforgery`, adds 7 new auth endpoints — 8 total).
  - `src/TMS.Api/Common/Auth/CurrentUser.cs` (modified: uses `AuthClaims.AdminIdClaim` constant instead of `"admin_id"` literal).
  - `src/TMS.Api/Common/Auth/AuthCrypto.cs` (added: shared `DummyHash` and `HashResetToken` helpers).
  - `src/TMS.Api/Common/Errors/Result.cs` & `ApiControllerBase.cs` (modified/added: optional `Code` emitted to `ProblemDetails.Extensions["code"]`).
  - `src/TMS.Api/Common/Errors/GlobalExceptionHandler.cs` (modified: `IsUniqueConstraintViolation` made `public static` for reuse by `ForgotPasswordHandler`).
  - `src/TMS.Api/Common/Data/SuperAdminSeeder.cs` (modified: logs `superAdmin.Id` instead of email).
  - `src/TMS.Api/Common/Errors/AntiforgeryProblemDetailsFilter.cs` (consumed **unchanged**; `IAlwaysRunResultFilter`, converts antiforgery `400` results into `application/problem+json`).
  - `src/TMS.Web/package.json`, `src/TMS.Web/package-lock.json`, `src/TMS.Web/src/lib/apiClient.ts`, `src/TMS.Web/src/types/api.ts`, `src/TMS.Web/src/main.tsx`, `src/TMS.Web/src/App.tsx`, and `src/TMS.Web/src/__tests__/lib/apiClient.test.ts` (modified).

### 1.2 Terminology Key
- **C# / SQL Server columns:** PascalCase (`SecurityStamp`, `MustChangePassword`, `IsActive`, `AdminId`, `OtpHash`, `ResetTokenHash`, `FailedAttempts`, `UsedAt`, `ExpiresAt`, `CreatedAt`).
- **JSON DTO properties:** camelCase (`mustChangePassword`, `adminId`, `role`, `otp`, `resetToken`, `message`).
- **C# DTO properties / method parameters:** `Otp` (on `VerifyResetOtpRequest`), `ResetToken` (on `ResetPasswordRequest` and `ResetTokenDto`), `otpCode` (parameter on `IEmailSender.SendPasswordResetOtpAsync`).
- **Cookie claim types:** quoted exact strings (`"admin_id"`, `"security_stamp"`, plus `ClaimTypes.NameIdentifier`, `ClaimTypes.Email`, `ClaimTypes.Role`).
- **Error media type:** All `400`, `401`, `403`, `409`, `422`, and `429` auth responses return `application/problem+json`.

### 1.3 Locked Scope & Non-Goals
- `react-router-dom` is the sole new frontend package (see [proposal.md](../../openspec/changes/phase-1/proposal.md)). Zero new NuGet packages (Brevo uses plain `HttpClient`, rate limiting uses built-in `AddRateLimiter()`) and zero extra frontend packages.
- `POST /api/auth/change-password` and `POST /api/auth/reset-password` policy: 8–128 chars, ≥1 ASCII uppercase (`A–Z`), ≥1 ASCII lowercase (`a–z`), ≥1 ASCII digit (`0–9`). `POST /api/auth/login` validates `[Required]` + `[MaxLength(256)]` only. Passwords are never trimmed.
- Self-service Forgot Password uses Brevo Email OTP (3-step: request OTP → verify OTP → reset password). Unauthenticated reset without OTP verification is strictly forbidden.
- Admin/Super Admin manual password reset (`POST /api/users/{userId}/reset-password`, Phase 2) remains available alongside self-service OTP reset.
- `TeamsController.cs` stays out of `src/TMS.Api` until Phase 2. Phase 1 tests `MustChangePasswordFilter` blocking `/api/teams` using a test-only `[Authorize] [Route("api/teams")]` probe controller in `tests/TMS.Api.Tests`.
- Out of scope: SignalR `/hubs/tasks` (Phase 4), `src/TMS.Api/Features/Tasks/` and `src/TMS.Web/src/features/tasks/` (Phase 3), admin/team management UI (Phase 2), self-registration, voluntary password-change link on `/`, `UseForwardedHeaders()` reverse-proxy middleware (direct-IP rate limiting is intentional for Phase 1).

---

## 2. Design Decisions

### 2.1 Shared Auth-State Cache (`SecurityStampValidator`)
- **Single class (singleton):** `SecurityStampValidator` in `src/TMS.Api/Common/Auth/SecurityStampValidator.cs` (no interface) wraps `IMemoryCache` with key `"auth-state:{userId:D}"` and value `sealed record UserAuthState(Guid SecurityStamp, bool IsActive, bool MustChangePassword)`.
- **Shared cache options helper:** `CreateCacheOptions()` returns `new MemoryCacheEntryOptions { SlidingExpiration = TimeSpan.FromMinutes(5), AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15) }` used on cache loads.
- **Missing users are not cached:** `GetOrLoadAsync` returns `null` without calling `_cache.Set(...)` when no row exists in SQL Server.
- **Race guard with plain `lock`:** Uses `private readonly object _epochLock = new object();` and `private long _cacheEpoch;` (lock wraps only the integer read/increment, never the async SQL Server query):
  1. `GetOrLoadAsync(AppDbContext db, Guid userId, CancellationToken ct)` snapshots `epoch` under `lock (_epochLock)` before querying SQL Server with `.AsNoTracking()`.
  2. `Evict(Guid userId)` increments `_cacheEpoch` under `lock (_epochLock)` before calling `_cache.Remove(key)` (`Set` was removed; all handlers call `Evict` so concurrent deactivations/resets cannot be overwritten by stale auth state).
  3. `GetOrLoadAsync` stores the DB result only if `_cacheEpoch` (read under `lock (_epochLock)`) still equals `epoch`.
- **`ValidatePrincipalAsync(CookieValidatePrincipalContext context)`:**
  - Resolves scoped `AppDbContext` from `context.HttpContext.RequestServices` and passes `context.HttpContext.RequestAborted`.
  - Parses `ClaimTypes.NameIdentifier` and `"security_stamp"` with `Guid.TryParse` and rejects `Guid.Empty`.
  - Calls `GetOrLoadAsync(db, userId, ct)`. If claim parsing fails, `state == null`, `!state.IsActive`, or `state.SecurityStamp != claimStamp`, calls `context.RejectPrincipal()` and `await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)`.
  - Does **not** write a `401` body or short-circuit `[AllowAnonymous]` requests (`GET /api/auth/antiforgery`, `POST /api/auth/login`, and the 3 forgot-password endpoints still execute normally when a client sends a stale cookie). On `[Authorize]` endpoints, ASP.NET Core triggers `OnRedirectToLogin`, writing `401 application/problem+json`.

### 2.2 `MustChangePasswordFilter` Allowlist & Ordering
- **Registration (.NET 10 trap):** Do **not** use `options.Filters.Add<AutoValidateAntiforgeryTokenAttribute>()` or `options.Filters.Add<MustChangePasswordFilter>()`, which wrap filters in `TypeFilterAttribute` with `Order = 0` and ignore `IOrderedFilter.Order`. **Replace** existing `src/TMS.Api/Program.cs:13` (do not duplicate) with:
  ```csharp
  options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()); // Order = 1000
  options.Filters.Add<MustChangePasswordFilter>(2000);             // Order = 2000
  ```
- **Filter interaction:** `AutoValidateAntiforgeryTokenAttribute` (`Order = 1000`) runs before `MustChangePasswordFilter` (`Order = 2000`), so a missing/invalid CSRF token returns `400 application/problem+json`, not `403`. `AntiforgeryProblemDetailsFilter` is an `IAlwaysRunResultFilter` (result stage) formatting antiforgery `400` results into `application/problem+json`.
- **Allowlist via endpoint metadata:**
  - Skip if `context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any()` (`antiforgery`, `login`, `forgot-password`, `verify-reset-otp`, `reset-password`).
  - Skip if `context.HttpContext.User.Identity?.IsAuthenticated != true`.
  - Skip if `context.ActionDescriptor.EndpointMetadata.OfType<AllowDuringPasswordChangeAttribute>().Any()` (`me`, `change-password`, `logout`).
  - `AllowDuringPasswordChangeAttribute` has `[AttributeUsage(AttributeTargets.Method, AllowMultiple = false, Inherited = false)]`.
- **Fail-closed check:** Parse `ClaimTypes.NameIdentifier` with `Guid.TryParse` (reject `Guid.Empty`). If invalid, call `SignOutAsync` and return `401 application/problem+json`. Call `SecurityStampValidator.GetOrLoadAsync(db, userId, ct)`. If `state == null || !state.IsActive`, call `SignOutAsync` and return `401 application/problem+json`. If `state.MustChangePassword`, return `403 application/problem+json` with `Title = "Password change required."` and `Extensions["code"] = "PASSWORD_CHANGE_REQUIRED"`.

### 2.3 Claims, Cookie Lifecycle & Controller/Handler Boundary
- **`AuthClaims.CreatePrincipal(UserDto user, Guid securityStamp)`** (`Common/Auth/AuthClaims.cs`): emits `ClaimTypes.NameIdentifier`, `ClaimTypes.Email`, `ClaimTypes.Role` (`ToString()`), `"admin_id"` (when non-null), and `"security_stamp"` (`ToString("D")`), passing `CookieAuthenticationDefaults.AuthenticationScheme` to `new ClaimsIdentity(claims, ...)`.
- **Cookie configuration:** Default cookie name (`.AspNetCore.Cookies`), `HttpOnly = true`, `SecurePolicy = CookieSecurePolicy.Always`, `SameSite = SameSiteMode.Lax`, `ExpireTimeSpan = TimeSpan.FromHours(8)`, `SlidingExpiration = true`, `AuthenticationProperties { IsPersistent = false, AllowRefresh = true }`. Integration tests assert 8h sliding via `IOptionsMonitor<CookieAuthenticationOptions>` (because `IsPersistent = false` omits `Expires`/`Max-Age` from the session `Set-Cookie` header).
- **`SignInAsync` / `SignOutAsync` placement:** Executed in `AuthController` only (`SignInAsync` on `login` and `change-password`; `SignOutAsync` on `logout`, on `change-password` `401`, and on `reset-password` when `User.Identity?.IsAuthenticated == true`). Handlers never reference `IHttpContextAccessor` and never return EF `User` entities.
- **`AuthSessionResult`** (`src/TMS.Api/Features/Auth/AuthSessionResult.cs`): `{ UserDto User, Guid SecurityStamp }`.
- **`LogoutHandler.cs` omitted:** Recorded deviation from `Documents/architecture_decisions_and_folder_structure.md:114`. `AuthController.Logout` calls `HttpContext.SignOutAsync(...)` and returns `NoContent()` without rotating `SecurityStamp`.
- **Per-action handler DI:** `AuthController` uses `[FromServices]` per action.
- **`ApiControllerBase : ControllerBase`** (`Common/Errors/ApiControllerBase.cs`): `ToActionResult(Result)` and `ToActionResult<T>(Result<T>, int successStatusCode = 200)` returning `NoContent()` on `204` and `ObjectResult(new ProblemDetails { Status = result.StatusCode, Title = result.Error ?? "Request failed." })` with `application/problem+json` on failures.
- **`PasswordRules.IsValid(string password)`**: plain `if`/`foreach` checking 8–128 chars, ≥1 ASCII uppercase (`A–Z`), lowercase (`a–z`), and digit (`0–9`).

### 2.4 Core Auth Handlers (Login, Me, Change Password)
- **`LoginHandler.HandleAsync(LoginRequest request, CancellationToken ct)`**: uses `AuthCrypto.DummyHash` (computed once per process with CSPRNG input; reused by `VerifyResetOtpHandler`); `email.Trim().ToLowerInvariant()`; `.AsNoTracking()` load with conditional `ExecuteUpdateAsync` for `SuccessRehashNeeded` (no `SecurityStamp` rotation; rethrows `OperationCanceledException` when canceled, logs warning on other rehash failures without failing login); calls `_stampValidator.Evict(user.Id)`; no password trimming; returns `Result<AuthSessionResult>` or generic `401 "Invalid email or password."`.
- **`GetMeHandler.HandleAsync(Guid userId, CancellationToken ct)`**: `.AsNoTracking()` profile lookup + `SecurityStampValidator.GetOrLoadAsync` for `MustChangePassword`; returns `401` if missing or `!IsActive`.
- **`ChangePasswordHandler.HandleAsync(Guid userId, ChangePasswordRequest request, CancellationToken ct)`**: `ChangePasswordRequest` uses `[Required]` + `[MaxLength(256)]` only (no `[MinLength(8)]`/`[MaxLength(128)]`; `[Required]` rejects whitespace-only in ASP.NET Core model binding with `400 ValidationProblemDetails` before the handler runs). Reads `userId` from `ICurrentUser`. Handler check order: active user (`401` + `SignOutAsync`) → wrong `currentPassword` (`400`) → `PasswordRules` (`400`) → `StringComparison.Ordinal` unchanged (`422`). Inside a DB transaction, uses conditional `ExecuteUpdateAsync` (`IsActive`, old hash, old stamp) to update hash, set `MustChangePassword = false`, rotate `SecurityStamp`, and invalidate active `PasswordResetOtps` (`UsedAt = now`), then calls `_stampValidator.Evict(user.Id)` and returns `Result<AuthSessionResult>`. Controller calls `SignInAsync` and returns `204 No Content`. (On sliding renewal >4h old, tests check the **last auth `Set-Cookie` header**.)

### 2.5 Brevo Email OTP Password Reset (Self-Service, Zero New Packages)
- **Entity `PasswordResetOtp`** (`src/TMS.Api/Common/Data/Entities/PasswordResetOtp.cs`, table `PasswordResetOtps`, **no** Named Query Filter — queried during anonymous auth flows like `Users`, unidirectional FK keeping `User.cs` unchanged):
  - `Guid Id` (`Guid.CreateVersion7()`, `ValueGeneratedNever()`)
  - `Guid UserId` (FK → `Users.Id`, `DeleteBehavior.Restrict`)
  - `string OtpHash` (`nvarchar(512)` — PBKDF2 hash via singleton `IPasswordHasher<User>`, never plaintext)
  - `string? ResetTokenHash` (`nvarchar(128)`, nullable — SHA-256 uppercase hex of 32-byte CSPRNG token emitted after OTP verification)
  - `int FailedAttempts` (C# default `0` / SQL `HasDefaultValue(0)`, invalidated on the 5th wrong attempt when `FailedAttempts >= 5`)
  - `DateTimeOffset ExpiresAt` (`UtcNow + 10 min` for OTP; replaced with `UtcNow + 5 min` once OTP verifies and `ResetTokenHash` is stored)
  - `DateTimeOffset? UsedAt` (nullable; single-use marker)
  - `DateTimeOffset CreatedAt` (`UtcNow`)
  - Indexes: `IX_PasswordResetOtps_UserId_CreatedAt` on `(UserId, CreatedAt)` with `.IsDescending(false, true)` (descending `CreatedAt` only) and filtered unique index `UX_PasswordResetOtps_OneActivePerUser` on `(UserId)` with filter `"[UsedAt] IS NULL"` (guarantees at most 1 active OTP row per user in SQL Server).
  - `// ponytail: Expired rows accumulate without a cleanup job; add a periodic delete of ExpiresAt < UtcNow - 1d if table growth matters.`
- **Secret configuration (never committed, never in `src/TMS.Web/.env*` or committed `appsettings*.json`):**
  - Dev-only allowlisted `LoadDevBrevoEnvFile` in `Program.cs` reads gitignored `src/TMS.Api/.env` (`Brevo_Api_Key` / `Brevo__ApiKey` → `Brevo:ApiKey`, `Brevo__SenderEmail` → `Brevo:SenderEmail`, `Brevo__SenderName` → `Brevo:SenderName`) without overriding already-configured keys or logging raw lines. Production uses process env vars (`Brevo__ApiKey`, `Brevo__SenderEmail`, `Brevo__SenderName`).
  - `Program.cs` eagerly validates `Brevo:ApiKey` and `Brevo:SenderEmail` on startup outside `Testing`.
  - `Seed:SuperAdminEmail` / `Seed:SuperAdminPassword` come from gitignored `src/TMS.Api/appsettings.Development.json` in local Development.
  - `src/TMS.Api/appsettings.Example.json` holds placeholder values only (no real keys or sender secrets).
- **`IEmailSender` & `BrevoEmailSender`** (`src/TMS.Api/Common/Email/`):
  - `Task SendPasswordResetOtpAsync(string toEmail, string otpCode, CancellationToken ct);`
  - Implementations: `BrevoEmailSender` (production, `AddHttpClient<IEmailSender, BrevoEmailSender>()`, 10s timeout) and `FakeEmailSender` (in `tests/TMS.Api.Tests`).
  - Validates `Brevo:ApiKey` and `Brevo:SenderEmail` lazily inside `SendPasswordResetOtpAsync` (throws `InvalidOperationException` if missing/blank, so `Testing` hosts start cleanly without Brevo secrets).
  - Calls `POST https://api.brevo.com/v3/smtp/email` with header `api-key: <Brevo:ApiKey>` and Brevo v3 JSON payload: `{ sender: { email, name }, to: [{ email }], subject, textContent }`.
  - Throws on non-2xx / timeout without logging inside `BrevoEmailSender` (caller logs structured warning/error with `userId` and HTTP status code only — never raw `4xx` response body, `toEmail`, `api-key`, or `otpCode`).
- **`OtpEmailQueue` & `OtpEmailWorker`** (`src/TMS.Api/Common/Email/`, zero new NuGet packages — eliminates Brevo HTTP timing side-channel):
  - `sealed record OtpEmailWorkItem(Guid OtpRowId, Guid UserId, string ToEmail, string OtpCode)` (plain DTO record).
  - `OtpEmailQueue` (singleton): wraps `Channel.CreateBounded<OtpEmailWorkItem>(new BoundedChannelOptions(256) { SingleReader = true, SingleWriter = false, FullMode = BoundedChannelFullMode.Wait })`. Exposes `ChannelReader<OtpEmailWorkItem> Reader` and `bool TryEnqueue(OtpEmailWorkItem item)` calling `Writer.TryWrite(item)` only (never `WriteAsync` — stays non-blocking and returns `false` when full; do **not** use `DropWrite`, which returns `true` and silently discards items).
  - `OtpEmailWorker : BackgroundService` (`AddHostedService<OtpEmailWorker>()`): reads items sequentially (`await foreach`), wrapping the full loop body in `try { ... } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; } catch (Exception ex) { ... }`. Creates a fresh `IServiceScope` per item via `IServiceScopeFactory` (safely resolving transient `IEmailSender` and scoped `AppDbContext`), calls `SendPasswordResetOtpAsync(item.ToEmail, item.OtpCode, stoppingToken)`.
  - On send exception/timeout (not host shutdown): logs structured warning with `item.UserId` (and `(int?)httpEx.StatusCode` if `HttpRequestException`; zero secrets/email/OTP/raw body), and runs `ExecuteDeleteAsync(CancellationToken.None)` inside its own `try/catch` (warning only on cleanup failure) on `PasswordResetOtps` where `Id == item.OtpRowId && UsedAt == null && ResetTokenHash == null` (removes unsent row so no 60s self-DoS cooldown occurs, without touching any already-verified/used row).
  - Note: in-memory queue does not persist across API restarts (accepted Phase 1 trade-off; user simply requests a new code if the process restarts mid-send).
- **Rate Limiting (`AddRateLimiter()`):**
  - Register named per-IP policy `AddPolicy("auth-reset", context => RateLimitPartition.GetSlidingWindowLimiter(context.Connection.RemoteIpAddress?.ToString() ?? "unknown", _ => new SlidingWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), SegmentsPerWindow = 4, QueueLimit = 0 }))` (do **not** use global `AddFixedWindowLimiter`, which shares one bucket across all IPs).
  - Set `options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;` (ASP.NET Core defaults to `503` otherwise).
  - Set `options.OnRejected` to set `Retry-After` (seconds from `MetadataName.RetryAfter`) and write `429 application/problem+json` with `Title = "Too many requests. Try again later."`. *(Note: CORS does not call `.WithExposedHeaders("Retry-After")` in Phase 1 because `ForgotPasswordPage` displays `ApiError.title` with a fixed 60s resend timer; add it if browser JS ever reads `Retry-After`.)*
  - Reverse-proxy caveat: `UseForwardedHeaders()` is deferred out of Phase 1, so direct-IP limiting applies.
- **3-Step Backend Flow (all `[AllowAnonymous]`, CSRF-enforced, `[EnableRateLimiting("auth-reset")]`):**
  1. `ForgotPasswordHandler` (`POST /api/auth/forgot-password`):
     - `ForgotPasswordRequest`: `[Required] [EmailAddress] [MaxLength(256)] Email`.
     - Response DTO `ForgotPasswordDto` (or anonymous `{ message }`): always returns generic `200 OK` `{ message: "If an account exists for that email, a verification code has been sent." }`.
     - Normalizes `email.Trim().ToLowerInvariant()`.
     - Looks up `User`. If `user == null || !user.IsActive`, runs one dummy `_passwordHasher.HashPassword(dummyUser, "000000")` and returns generic `200`.
     - Enforces 60-second per-user cooldown: if latest `PasswordResetOtp.CreatedAt > UtcNow - 60s` (`UsedAt == null` or already sent), runs one dummy hash and returns generic `200` without sending.
     - Inside a short DB transaction (never held across the HTTP call): marks any prior unused `PasswordResetOtps` for `user.Id` as `UsedAt = UtcNow`, generates 6-digit CSPRNG OTP (`RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6")`), hashes via `_passwordHasher.HashPassword(user, otp)`, inserts new row (`ExpiresAt = UtcNow + 10 min`), commits. Catches `DbUpdateException` (SQL `2601`/`2627` from `UX_PasswordResetOtps_OneActivePerUser`) and returns generic `200` without sending email (no `409` leak).
     - After commit, calls `_emailQueue.TryEnqueue(new OtpEmailWorkItem(row.Id, user.Id, user.Email, otp))` (non-blocking — does not run a Brevo HTTP call on the request thread, eliminating the 300–1500ms timing side-channel). If `TryEnqueue` returns `false` (queue full at 256 items): logs structured warning with `userId` only, deletes the unsent row via `ExecuteDeleteAsync(CancellationToken.None)` (`Id == row.Id && UsedAt == null && ResetTokenHash == null`), and still returns generic `200`.
     - `OtpEmailWorker` delivers the email asynchronously in the background (and deletes the unsent row with `CancellationToken.None` on failure/timeout).
     - *(Remaining ~1–3ms local DB query delta is negligible over network jitter vs the eliminated external HTTP oracle.)*
     - **Note on resend:** Prior OTP #1 is invalidated when OTP #2 is committed (even if `OtpEmailWorker` later fails to send OTP #2, OTP #2 is deleted so the user can retry immediately with no 60s cooldown); submitting OTP #1 after requesting OTP #2 silently fails and counts as 1 attempt against OTP #2.
  2. `VerifyResetOtpHandler` (`POST /api/auth/verify-reset-otp`):
     - `VerifyResetOtpRequest`: `[Required] [EmailAddress] [MaxLength(256)] Email`, `[Required] [MaxLength(6)] [RegularExpression(@"^\d{6}$")] Otp` (non-digit/`<6`-char inputs fail model binding with `400 ValidationProblemDetails` without burning `FailedAttempts`; note handler trims `email.Trim().ToLowerInvariant()` and `otp.Trim()` — whitespace-padded `Otp` fails `[MaxLength(6)]` in model binding).
     - Response DTO `ResetTokenDto` (`{ string ResetToken }`, serialized as `{ resetToken }`; renamed from `VerifyResetOtpResponse` to follow `Documents/project_rules.md` §3.2 `<Noun>Dto.cs`).
     - Loads active user + latest unused, unexpired `PasswordResetOtp` with `ResetTokenHash == null`. If missing/inactive/no active OTP, runs dummy `_passwordHasher.VerifyHashedPassword(dummyUser, LoginHandler.DummyHash, otp)` and returns `400 "Invalid or expired verification code."`.
     - **Atomic attempt claim before PBKDF2:** Runs `ExecuteUpdateAsync` matching `Id == row.Id && UsedAt == null && ResetTokenHash == null && ExpiresAt > now && FailedAttempts < 5`, setting `FailedAttempts = FailedAttempts + 1`. If `affected == 0`, runs dummy verify and returns `400`.
     - Verifies OTP hash: `PasswordVerificationResult verifyResult = _passwordHasher.VerifyHashedPassword(user, row.OtpHash, otp);` (`verifyResult != PasswordVerificationResult.Failed` counts as a match, including `SuccessRehashNeeded`).
     - On mismatch: runs an unconditional DB-side `ExecuteUpdateAsync` setting `UsedAt = now` where `Id == row.Id && ResetTokenHash == null && UsedAt == null && FailedAttempts >= 5` (ensures `UsedAt != null` **on the 5th wrong attempt** even under parallel requests, without relying on stale in-memory `row.FailedAttempts`); returns `400 "Invalid or expired verification code."`.
     - On match (even on the 5th attempt): generates 32-byte CSPRNG `resetToken` (`Convert.ToHexString(RandomNumberGenerator.GetBytes(32))`, uppercase), hashes `SHA256.HashData(Encoding.UTF8.GetBytes(resetToken))` to uppercase hex `ResetTokenHash`, runs atomic `ExecuteUpdateAsync` matching `Id == row.Id && UsedAt == null && ResetTokenHash == null && ExpiresAt > now` setting `ResetTokenHash` and `ExpiresAt = now + 5 min`. If `affected == 0`, returns `400`. Returns `200 ResetTokenDto`.
  3. `ResetPasswordHandler` (`POST /api/auth/reset-password`):
     - `ResetPasswordRequest`: `[Required] [EmailAddress] [MaxLength(256)] Email`, `[Required] [MaxLength(64)] [RegularExpression(@"^[0-9a-fA-F]{64}$")] ResetToken`, `[Required] [MaxLength(256)] NewPassword` (length 8–128 and ASCII uppercase/lowercase/digit classes validated in `PasswordRules.IsValid`).
     - Normalizes `email.Trim().ToLowerInvariant()` and `request.ResetToken.Trim().ToUpperInvariant()`.
     - **Validate `NewPassword` first before consuming `resetToken`:** if `!PasswordRules.IsValid(request.NewPassword)`, return `400` leaving `resetToken` unused so the user can retry.
     - Reusing the current password is **allowed** on `reset-password` (avoids an extra password-oracle difference and matches self-service reset expectations; `change-password` still enforces `422` unchanged).
     - Note: `MustChangePassword = true` users resetting via email OTP bypass temporary-password proof by design (assumes non-shared, verified user email addresses).
     - Inside a DB transaction: loads active user (`user != null && user.IsActive`), computes uppercase SHA-256 hex of normalized `ResetToken`, loads latest unused unexpired `PasswordResetOtp` with `UserId == user.Id && ResetTokenHash != null`, compares hashes with `CryptographicOperations.FixedTimeEquals`, then runs atomic `ExecuteUpdateAsync` matching `Id == row.Id && UserId == user.Id && UsedAt == null && ResetTokenHash == row.ResetTokenHash && ExpiresAt > now` setting `UsedAt = now`. If `affected != 1`, roll back and return `400 "Invalid or expired reset session."`.
     - Updates `user.PasswordHash`, sets `user.MustChangePassword = false`, rotates `user.SecurityStamp = Guid.NewGuid()`, saves, commits, calls `_stampValidator.Evict(user.Id)`. In `AuthController.ResetPassword`, if `User.Identity?.IsAuthenticated == true`, calls `await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme)` before returning `204 No Content`.

### 2.6 Frontend `apiClient.ts`, Query Cache & Route Matrix
- **`src/TMS.Web/src/lib/apiClient.ts`**: destructure `skipAuthRedirect` before calling `fetch()`; skip CSRF clear, `unauthorizedHandler`, `401` redirect, and `403` redirect when `true`; guard `window.location.pathname !== "/change-password"` inside `403` branch; pass `skipAuthRedirect: true` on `login`, `me`, `logout`, `forgot-password`, `verify-reset-otp`, `reset-password`; nullable setters (`setRedirectHandler(null)` restores `defaultRedirect`; `resetApiHandlers()` restores both defaults for React 19 `<StrictMode>` unmount and test `afterEach`); `parseApiError` surfaces `ProblemDetails.title` (and optionally the first field message from `ValidationProblemDetails.errors` on `400` DTO errors).
- **`useCurrentUser`**: `queryKey: ["currentUser"]`, `retry: false`, `staleTime: 60_000`, `401` → `null`, rethrows other errors.
- **`main.tsx`**: `QueryClient` with `defaultOptions: { queries: { retry: false } }` + `<BrowserRouter>`.
- **`RouterBridge` (`App.tsx`)**: wires `redirectHandler` and `unauthorizedHandler` (`setQueryData(["currentUser"], null)`), calls `resetApiHandlers()` on unmount.

#### Route × State Matrix
| State | `/login` | `/forgot-password` | `/change-password` | `/` | `*` |
|---|---|---|---|---|---|
| `isPending` (loading `/me`) | Loading text | Render `ForgotPasswordPage` | Loading text | Loading text | Redirect `/` |
| `isError` (5xx / network) | Error + Retry button | Render `ForgotPasswordPage` | Error + Retry button | Error + Retry button | Redirect `/` |
| Unauthenticated (`data === null`) | Render `LoginPage` | Render `ForgotPasswordPage` | Redirect `/login` | Redirect `/login` | Redirect `/login` |
| `mustChangePassword === true` | Redirect `/change-password` | Render `ForgotPasswordPage` *(rationale: lets user recover forgotten temp password)* | Render `ChangePasswordPage` | Redirect `/change-password` | Redirect `/change-password` |
| `mustChangePassword === false` | Redirect `/` | Redirect `/` | Redirect `/` | Render `/` shell (email, role, Sign Out) | Redirect `/` |

- **`LoginPage`**: Brand Kit tokens, `autoComplete`, disabled while pending, inline `401`, `"Forgot password?"` link navigating to `/forgot-password`, displays exact reset-complete notice `"Password reset complete. Sign in with your new password."` when `location.state?.resetSuccess === true`, `refreshCsrfToken()` post-login.
- **`ForgotPasswordPage`** (split into `ForgotPasswordPage.tsx`, `ForgotPasswordSteps.tsx`, and `useForgotPassword.ts`; Brand Kit tokens):
  - All 3 steps display `ApiError.title` inline (including `429`), include a `"Back to sign in"` link to `/login`, and pass `skipAuthRedirect: true`.
  - **Step 1 (Email):** client validates non-empty email → `POST /api/auth/forgot-password` → displays `"If an account exists for that email, a verification code has been sent."` and advances to Step 2. Editing email clears any held `otp`/`resetToken`.
  - **Step 2 (OTP):** `inputMode="numeric"`, `autoComplete="one-time-code"`, `maxLength={6}`; client validates 6 digits → `POST /api/auth/verify-reset-otp` → stores `resetToken` in React state only (never `localStorage`/`sessionStorage`) and advances to Step 3. Includes `"Resend code"` button **disabled for 60 seconds** with countdown note `"You can request a new code in {seconds}s."`; clicking resend clears prior OTP input and error message.
  - **Step 3 (New Password + Confirm):** `autoComplete="new-password"`; client validates non-empty and match (`"Passwords do not match."`) → `POST /api/auth/reset-password` → on `400` with `code === "RESET_SESSION_INVALID"` (or title fallback `"Invalid or expired reset session."`) displays error with `"Request a new code"` button resetting to Step 1 (preserving `email`). On `204` success: `await queryClient.cancelQueries({ queryKey: ["currentUser"] })`, `queryClient.clear()`, `queryClient.setQueryData(["currentUser"], null)`, isolates `refreshCsrfToken()` in `try/catch` (calling `clearCsrfTokenCache()` on failure), then `navigate("/login", { replace: true, state: { resetSuccess: true } })`.
- **`ChangePasswordPage`** (forced-only in Phase 1): Brand Kit tokens, disabled while pending, non-empty + confirm mismatch check (`"Passwords do not match."`), isolates `refreshCsrfToken()` in `try/catch` + awaited `currentUser` refetch (`throwOnError: true`) before `/`.
- **Logout flow** (`skipAuthRedirect: true`, `try/catch/finally`): `cancelQueries` → `POST /api/auth/logout` → `clear` → isolated `refreshCsrfToken()` (`clearCsrfTokenCache()` on error) → `setQueryData(["currentUser"], null)` → `navigate("/login", { replace: true })`; on logout error stays on `/` with inline alert `"Could not sign out. Please try again."`. *(Note: `AuthGuard` routes `*` directly to `/login`, `/change-password`, or `/` when resolved, and `/` when `isPending`/`isError`.)*

### 2.7 Error Response Table (`application/problem+json`)
| Case | HTTP | `title` | `extensions.code` |
|---|---|---|---|
| Wrong email / password / inactive user on `login` | `401` | `"Invalid email or password."` | — |
| Missing/invalid/revoked cookie or inactive user | `401` | `"Authentication required."` | — |
| Missing/invalid `X-CSRF-TOKEN` | `400` | From `AntiforgeryProblemDetailsFilter` | — |
| Missing/whitespace-only/malformed DTO field | `400` | ASP.NET Core `ValidationProblemDetails` | — |
| Wrong `currentPassword` | `400` | `"Current password is incorrect."` | — |
| Weak or out-of-range `newPassword` (7 / 129 / missing ASCII class) | `400` | `"New password must be 8-128 characters and include uppercase, lowercase, and a digit."` | — |
| Wrong/expired/used/locked OTP | `400` | `"Invalid or expired verification code."` | — |
| Wrong/expired/used `resetToken` | `400` | `"Invalid or expired reset session."` | `"RESET_SESSION_INVALID"` |
| `newPassword == currentPassword` on `change-password` (Ordinal) | `422` | `"New password must differ from current password."` | — |
| `MustChangePassword == true` on non-exempt route | `403` | `"Password change required."` | `"PASSWORD_CHANGE_REQUIRED"` |
| Unauthorized policy (`UseAuthorization()`) | `403` | `"Access denied."` | — |
| Rate limit exceeded on `"auth-reset"` policy | `429` | `"Too many requests. Try again later."` (+ `Retry-After` header) | — |

*(Note: `User` has no `RowVersion` / `[ConcurrencyCheck]`, so concurrent `User` updates use last-write-wins in Phase 1; no phantom `409` row is claimed.)*

### 2.8 Logging & Redaction (`ILogger<T>`)
- Log structured `userId` (`Guid`) only for: login success/row-deleted rehash warning, password changed, OTP requested/verified/reset completed/send failure (`StatusCode` only if HTTP error), principal rejected, and forced-password block.
- Never log `Brevo:ApiKey`, raw Brevo HTTP error bodies, plaintext OTP, `resetToken`, email (`SuperAdminSeeder.cs:48` is a pre-existing Phase 0 line untouched by Phase 1), password, `PasswordHash`, `SecurityStamp`, cookies, or CSRF tokens.

---

## 3. Pipeline & Endpoints

### 3.1 `Program.cs` Registration & Middleware Order
1. `builder.Services.AddMemoryCache();`
2. `builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();`
3. `builder.Services.AddSingleton<SecurityStampValidator>();`
4. `builder.Services.AddHttpClient<IEmailSender, BrevoEmailSender>(client => client.Timeout = TimeSpan.FromSeconds(10));`
5. `builder.Services.AddSingleton<OtpEmailQueue>();` and `builder.Services.AddHostedService<OtpEmailWorker>();`
6. `builder.Services.AddRateLimiter(...)` (`AddPolicy("auth-reset", ...)` sliding window 10 req/min/IP, `SegmentsPerWindow = 4`, `QueueLimit = 0`, `RejectionStatusCode = 429`, `OnRejected` writing `application/problem+json` + `Retry-After`).
7. Scoped handlers: `LoginHandler`, `GetMeHandler`, `ChangePasswordHandler`, `ForgotPasswordHandler`, `VerifyResetOtpHandler`, `ResetPasswordHandler`.
8. `AddControllersWithViews(options => { options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute()); options.Filters.Add<AntiforgeryProblemDetailsFilter>(); options.Filters.Add<MustChangePasswordFilter>(2000); })` (replacing Phase 0 line 13).
9. `AddAuthentication(...).AddCookie(...)` with async lambda `OnValidatePrincipal`, `401`/`403 application/problem+json` events.
10. Middleware order: `UseExceptionHandler()` → `UseRouting()` → `UseCors()` → `UseRateLimiter()` → `UseAuthentication()` → `UseAuthorization()` → `UseAntiforgery()` → `MapControllers()`.

### 3.2 `AuthController` Endpoints
| Route | Attributes | Body | Response |
|---|---|---|---|
| `GET /api/auth/antiforgery` | `[AllowAnonymous]` | none | `200 { token }` |
| `POST /api/auth/login` | `[AllowAnonymous]` (CSRF kept) | `{ email, password }` | `200 UserDto` + cookie, or `401` |
| `POST /api/auth/logout` | `[Authorize]`, `[AllowDuringPasswordChange]` | none | `204`, clears cookie |
| `GET /api/auth/me` | `[Authorize]`, `[AllowDuringPasswordChange]` | none | `200 UserDto` or `401` |
| `POST /api/auth/change-password` | `[Authorize]`, `[AllowDuringPasswordChange]` | `{ currentPassword, newPassword }` | `204` + refreshed cookie, or `400`/`422`/`401` |
| `POST /api/auth/forgot-password` | `[AllowAnonymous]`, `[EnableRateLimiting("auth-reset")]` | `{ email }` | `200 { message }` (always generic), or `400`/`429` |
| `POST /api/auth/verify-reset-otp` | `[AllowAnonymous]`, `[EnableRateLimiting("auth-reset")]` | `{ email, otp }` | `200 { resetToken }`, or `400`/`429` |
| `POST /api/auth/reset-password` | `[AllowAnonymous]`, `[EnableRateLimiting("auth-reset")]` | `{ email, resetToken, newPassword }` | `204`, or `400`/`429` |

### 3.3 Integration Test Bootstrap (`AuthIntegrationTests.cs`)
- `[Collection("SqlServerDatabase")]`, `UseEnvironment("Testing")`, `UseSetting("ConnectionStrings:DefaultConnection", testConnectionString)`, `UseSetting("Cors:AllowedOrigin", "https://localhost:5173")`, `.AddApplicationPart(typeof(TeamsProbeController).Assembly)`.
- Registers singleton `FakeEmailSender` (with `Clear()` reset between tests, `TaskCompletionSource`-based `WaitForNextEmailAsync(TimeSpan)` so tests await `OtpEmailWorker` deterministically with zero `Thread.Sleep` flakes, and FIFO barrier assertion proving unknown/inactive emails send zero emails; never calls Brevo) and a test-only `IStartupFilter` that sets `context.Connection.RemoteIpAddress` from a per-test header (so `TestServer`'s `null` IP never collapses all tests into one rate-limit bucket, while a dedicated test verifies `429` + `Retry-After` + CORS headers).
- Uses unique emails per test (e.g., `Guid.NewGuid():N`) and `MigrateAsync()` only in fixture setup (never `EnsureCreatedAsync()`). For simulated `OtpEmailWorker` failure tests, polls `PasswordResetOtps` up to 2s confirming the unsent row is deleted; for queue-full tests, fills the 256-slot `OtpEmailQueue` via `TryEnqueue(...)` while `FakeEmailSender` holds item #0 in-flight (releasing the gate and awaiting cleanup before disposing `WebApplicationFactory`).
- Simulates 60s cooldown, 10m OTP expiry, and 5m token expiry via direct SQL/EF timestamp updates (no `TimeProvider` abstraction needed).
- Includes unit test of `BrevoEmailSender` using a stub `HttpMessageHandler` asserting URL, `api-key` header, v3 JSON payload, blank `SenderName` fallback, and non-2xx exception without logging secrets.

---

## 4. File-by-File Inventory
| Action | Path | Purpose |
|---|---|---|
| Modify | `src/TMS.Api/Program.cs` | Cache, hasher, validator, Brevo `HttpClient`, `OtpEmailQueue`, `OtpEmailWorker`, rate limiter, handlers, cookie auth lambda, replace line 13 filter order, middleware |
| Modify | `src/TMS.Api/TMS.Api.csproj` | Add `<UserSecretsId>` via `dotnet user-secrets init` |
| Modify | `src/TMS.Api/appsettings.Example.json` | Placeholder values only for `Brevo:ApiKey`, `Brevo:SenderEmail`, `Brevo:SenderName` |
| Add | `src/TMS.Api/Common/Data/Entities/PasswordResetOtp.cs` | `PasswordResetOtp` entity (table `PasswordResetOtps`: hashed OTP, hashed reset token, expiry, attempts, single-use) |
| Modify | `src/TMS.Api/Common/Data/AppDbContext.cs` | Add `DbSet<PasswordResetOtp>` + `ConfigurePasswordResetOtp` (`UX_PasswordResetOtps_OneActivePerUser`, `IX_PasswordResetOtps_UserId_CreatedAt`) |
| Add | `src/TMS.Api/Common/Data/Migrations/<ts>_AddPasswordResetOtps.cs` | EF Core migration creating `PasswordResetOtps` table & indexes |
| Add | `src/TMS.Api/Common/Data/Migrations/<ts>_AddPasswordResetOtps.Designer.cs` | EF Core migration designer companion file |
| Modify | `src/TMS.Api/Common/Data/Migrations/AppDbContextModelSnapshot.cs` | Updated EF Core model snapshot |
| Add | `src/TMS.Api/Common/Email/IEmailSender.cs` | Email sender interface (`BrevoEmailSender` + `FakeEmailSender`) |
| Add | `src/TMS.Api/Common/Email/BrevoEmailSender.cs` | Plain `HttpClient` caller for `POST https://api.brevo.com/v3/smtp/email` |
| Add | `src/TMS.Api/Common/Email/OtpEmailQueue.cs` | Singleton bounded `Channel<OtpEmailWorkItem>` (256 cap, `FullMode = Wait`, non-blocking `TryWrite`) + `OtpEmailWorkItem` record |
| Add | `src/TMS.Api/Common/Email/OtpEmailWorker.cs` | `BackgroundService` sending queued OTP emails via scoped `IEmailSender` & cleaning up failures |
| Add | `src/TMS.Api/Common/Auth/AuthCrypto.cs` | Shared `DummyHash` and `HashResetToken` helpers |
| Add | `src/TMS.Api/Common/Auth/AuthClaims.cs` | Static `CreatePrincipal(UserDto, Guid securityStamp)` with scheme name |
| Add | `src/TMS.Api/Common/Auth/SecurityStampValidator.cs` | Singleton `IMemoryCache` cache (`CreateCacheOptions`, `lock (_epochLock)`) |
| Add | `src/TMS.Api/Common/Auth/AllowDuringPasswordChangeAttribute.cs` | Method-only exemption attribute |
| Add | `src/TMS.Api/Common/Auth/MustChangePasswordFilter.cs` | `Order = 2000` authorization filter |
| Add | `src/TMS.Api/Common/Auth/PasswordRules.cs` | Static ASCII 8–128 validator |
| Add | `src/TMS.Api/Common/Errors/ApiControllerBase.cs` | `ToActionResult` (`204` + `ProblemDetails.Title`) |
| Add | `src/TMS.Api/DTOs/Auth/{LoginRequest,ChangePasswordRequest,UserDto,ForgotPasswordRequest,ForgotPasswordDto,VerifyResetOtpRequest,ResetTokenDto,ResetPasswordRequest}.cs` | Request/response DTOs |
| Add | `src/TMS.Api/Features/Auth/{AuthSessionResult,LoginHandler,GetMeHandler,ChangePasswordHandler,ForgotPasswordHandler,VerifyResetOtpHandler,ResetPasswordHandler}.cs` | VSA handlers |
| Modify | `src/TMS.Api/Features/Auth/AuthController.cs` | Inherit `ApiControllerBase`; `[FromServices]` per action; 7 new auth endpoints (8 total including `antiforgery`) |
| Add | `tests/TMS.Api.Tests/AuthIntegrationTests.cs` | `TMS_Test` xUnit + `TeamsProbeController` + `FakeEmailSender` + rate-limit `IStartupFilter` + `BrevoEmailSender` unit test |
| Modify | `src/TMS.Web/package.json` & `package-lock.json` | Add `react-router-dom` |
| Modify | `src/TMS.Web/src/types/api.ts` | Add `UserDto`, `LoginRequest`, `ChangePasswordRequest`, `ForgotPasswordRequest`, `ForgotPasswordDto`, `VerifyResetOtpRequest`, `ResetTokenDto`, `ResetPasswordRequest` |
| Modify | `src/TMS.Web/src/lib/apiClient.ts` | Destructure `skipAuthRedirect`, `401`/`403` guards, `resetApiHandlers()` |
| Modify | `src/TMS.Web/src/main.tsx` | `QueryClientProvider` (`retry: false`) + `BrowserRouter` |
| Modify | `src/TMS.Web/src/App.tsx` | `RouterBridge` + `/login`, `/forgot-password`, `/change-password`, `/`, `*` routes |
| Add | `src/TMS.Web/src/features/auth/{useCurrentUser.ts,AuthGuard.tsx,LoginPage.tsx,ForgotPasswordPage.tsx,ForgotPasswordSteps.tsx,useForgotPassword.ts,ChangePasswordPage.tsx}` | Auth hooks, guard, and Brand Kit screens |
| Modify | `src/TMS.Web/src/__tests__/lib/apiClient.test.ts` | `skipAuthRedirect`, `setUnauthorizedHandler`, `/change-password` guard, validation/empty-CSRF/network errors, cleanup |
| Add | `src/TMS.Web/src/__tests__/features/auth/{useCurrentUser.test.tsx,AuthGuard.test.tsx,LoginPage.test.tsx,ForgotPasswordPage.test.tsx,ChangePasswordPage.test.tsx,HomeShellLogout.test.tsx}` | Mirrored unit/integration tests |

## 5. Rollback Plan
Repository root is an initialized git repo on unborn branch `main` (no commits yet). Back up modified Phase 0 files before editing (`Program.cs`, `TMS.Api.csproj`, `appsettings.Example.json`, `AppDbContext.cs`, `AppDbContextModelSnapshot.cs`, `AuthController.cs`, `package.json`, `package-lock.json`, `api.ts`, `apiClient.ts`, `main.tsx`, `App.tsx`, `apiClient.test.ts`). To revert Phase 1: run `dotnet ef database update InitialSchema --project src/TMS.Api` (and against `TMS_Test`, or drop/re-migrate `TMS_Test` on next run), run `dotnet ef migrations remove --project src/TMS.Api` (deletes `<ts>_AddPasswordResetOtps.cs`, `.Designer.cs`, and reverts `AppDbContextModelSnapshot.cs`), delete the remaining `Add` rows in §4, restore the backed-up Phase 0 files, run `npm install` in `src/TMS.Web`, and verify `17/17` backend and `6/6` frontend baseline tests pass.

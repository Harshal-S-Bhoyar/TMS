# Proposal

## Why

Phase 0 provides the bootable API, SQL Server schema, antiforgery/CORS pipeline, and Brand Kit tokens, but no user authentication, session revocation, forced first-login password change, or self-service password recovery. Phase 1 adds HttpOnly cookie sessions, `SecurityStamp` revocation backed by `IMemoryCache`, server-enforced `MustChangePasswordFilter`, Brevo Email OTP self-service password reset, and the React auth screens.

## What Changes

- Configure `AddMemoryCache()`, singleton `IPasswordHasher<User>`, singleton `SecurityStampValidator` (5-min sliding / 15-min absolute TTL + `lock (_epochLock)` `_cacheEpoch` race guard), `AddHttpClient<IEmailSender, BrevoEmailSender>()`, singleton `OtpEmailQueue` + `AddHostedService<OtpEmailWorker>()`, built-in `AddRateLimiter()` (`"auth-reset"` per-IP sliding window 10 req/min, `RejectionStatusCode = 429`, `OnRejected` `application/problem+json` + `Retry-After`), `AddAuthentication().AddCookie()`, and `app.UseRateLimiter()` → `app.UseAuthentication()` in `src/TMS.Api/Program.cs` (replacing line 13 filter registration).
- Run `dotnet user-secrets init --project src/TMS.Api` (adds `<UserSecretsId>` to `src/TMS.Api/TMS.Api.csproj`).
- Add `PasswordResetOtp` entity (`PasswordResetOtps` table) + update `src/TMS.Api/Common/Data/AppDbContext.cs` + `AddPasswordResetOtps` EF Core migration (`.cs`, `.Designer.cs`, `AppDbContextModelSnapshot.cs`) with filtered unique index `UX_PasswordResetOtps_OneActivePerUser`.
- Add `IEmailSender` / `BrevoEmailSender` (plain `HttpClient` calling `POST https://api.brevo.com/v3/smtp/email` using dev-only `src/TMS.Api/.env` via `LoadDevBrevoEnvFile` or env vars `Brevo__ApiKey`/`Brevo__SenderEmail`/`Brevo__SenderName`, eagerly validated outside `Testing`), `OtpEmailQueue` (`Channel<OtpEmailWorkItem>`, 256 cap, `FullMode = Wait`, non-blocking `TryWrite`), `OtpEmailWorker` (`BackgroundService`), and placeholder values in `appsettings.Example.json`. `Seed:SuperAdminEmail`/`Seed:SuperAdminPassword` load from gitignored `src/TMS.Api/appsettings.Development.json` in dev.
- Add `AuthClaims`, `AuthCrypto`, `PasswordRules`, `AllowDuringPasswordChangeAttribute`, `MustChangePasswordFilter` (`Order = 2000`, after `new AutoValidateAntiforgeryTokenAttribute()` at `Order = 1000`), and `ApiControllerBase` (with optional `Result.Code` → `ProblemDetails.Extensions["code"]`).
- Add auth & OTP reset DTOs (`LoginRequest`, `ChangePasswordRequest`, `UserDto`, `ForgotPasswordRequest`, `ForgotPasswordDto`, `VerifyResetOtpRequest`, `ResetTokenDto`, `ResetPasswordRequest`) and VSA handlers (`LoginHandler`, `GetMeHandler`, `ChangePasswordHandler`, `ForgotPasswordHandler`, `VerifyResetOtpHandler`, `ResetPasswordHandler`), and wire `login`, `logout`, `me`, `change-password`, `forgot-password`, `verify-reset-otp`, and `reset-password` on `AuthController` (8 endpoints total including `antiforgery`).
- Add `tests/TMS.Api.Tests/AuthIntegrationTests.cs` (`[Collection("SqlServerDatabase")]`, unique emails per test, `FakeEmailSender` with `Clear()`, rate-limit `IStartupFilter`, `TeamsProbeController`, `BrevoEmailSender` stub `HttpMessageHandler` unit test).
- Install `react-router-dom` (explicitly approved — sole new package) in `src/TMS.Web`; update `package-lock.json`, `apiClient.ts`, `types/api.ts`, `main.tsx`, `App.tsx`; add `useCurrentUser`, `AuthGuard`, `LoginPage` (`"Forgot password?"` link + reset-complete notice), `ForgotPasswordPage` (3-step Email → OTP → New Password), `ChangePasswordPage`, and authenticated `/` shell with Sign Out.
- Extend `apiClient.test.ts` and add 5 mirrored test files under `src/TMS.Web/src/__tests__/features/auth/`.

## Capabilities

### New Capabilities
- `authentication`: HttpOnly cookie login/logout/me, timing-safe PBKDF2 verification, `SecurityStamp` revocation via `IMemoryCache`, server-enforced forced password change (`403 PASSWORD_CHANGE_REQUIRED`), Brevo Email OTP 3-step self-service password reset, and React auth screens with `react-router-dom`.

### Modified Capabilities
<!-- None — Phase 0 core-infrastructure remains unchanged -->

## Impact

- Modified/added files under `src/TMS.Api/`, `src/TMS.Web/`, `tests/TMS.Api.Tests/`, and `Documents/project_rules.md` (§1 layout tree).
- New DB table & migration: `PasswordResetOtps` (`AddPasswordResetOtps`).
- New package: `react-router-dom` in `src/TMS.Web/package.json` (`package-lock.json` updated). Zero new NuGet packages and zero extra frontend packages.
- Out of scope: `TeamsController` (Phase 2), SignalR `/hubs/tasks` (Phase 4), `features/tasks/` (Phase 3), admin/team management UI (Phase 2), self-registration, voluntary password-change link on `/`.
- Full design, concurrency protections, and edge-case mitigations are documented in [docs/designs/phase-1.md](../../../docs/designs/phase-1.md).

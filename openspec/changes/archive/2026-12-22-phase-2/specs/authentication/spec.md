# authentication Specification (Delta)

## MODIFIED Requirements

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

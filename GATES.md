# Gates: Phase 8 — User & Admin Reactivation

OWNS: src/TMS.Api/**, src/TMS.Web/**, tests/TMS.Api.Tests/**, GATES.md, docs/designs/phase-8.md, openspec/changes/phase-8/**

Scope:
- **Includes (Backend — Single Reactivation Endpoint):**
  - `DTOs/Users/ManagedUserDto.cs`: add `public required bool AdminIsActive { get; init; }` (populated in `GetUsersHandler.cs` as `u.Admin!.IsActive`, guaranteed non-null by `Role == SystemRole.Standard && AdminId != null`, and in `CreateUserHandler.cs` as `targetAdmin.IsActive`).
  - `DTOs/Users/ReactivateUserRequest.cs`: optional `public Guid? TargetAdminId { get; init; }` (`Guid.Empty` normalized to `null` inside `ReactivateUserHandler.cs`).
  - `Features/Users/ReactivateUserHandler.cs` + `PATCH /api/users/{userId:guid}/reactivate` (`[Authorize(Policy = Policies.AdminOrSuperAdmin)]`, `[FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] ReactivateUserRequest? request`, registered via `AddScoped<ReactivateUserHandler>()` in `Program.cs`):
    - Single endpoint matching `POST /api/users/{userId}/reset-password` for both `Standard` (`Admin` own-silo & `SuperAdmin`) and `Admin` (`SuperAdmin` only). No duplicate `/api/super-admin/admins/{userId}/reactivate` route.
    - Returns `401` if `!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue`, or if `_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue`.
    - `READ COMMITTED` transaction: hint-read `user.AdminId` without lock (`404` if missing), sort distinct non-null IDs `{ userId, userHint.AdminId, requestedTargetAdminId }` ascending via .NET `Guid.CompareTo`, acquire `UPDLOCK, HOLDLOCK` via `FromSqlInterpolated` on each (track `user`; `.AsNoTracking()` for read-only admin rows).
    - Re-read guards in order: `user == null` → `404`; `Admin` caller targeting cross-silo or non-`Standard` → `404` (**before** any `409` to prevent ID enumeration); `user.AdminId != userHint.AdminId` → `409`; `SuperAdmin` target → `409`; `Standard` missing `AdminId` → `409`.
    - If `user.IsActive`: `400` if `Admin` + non-empty `targetAdminId`, or `Standard` + `requestedTargetAdminId.Value != user.AdminId.Value`; else rollback, `_stampValidator.Evict(userId)`, return `204`.
    - If `user.Role == SystemRole.Admin`: `400` if `requestedTargetAdminId.HasValue`; set `IsActive = true`.
    - If `user.Role == SystemRole.Standard`: owner active check `ownerAdmin != null && ownerAdmin.IsActive && ownerAdmin.Role == SystemRole.Admin`. Active owner + different `targetAdminId` → `400`; omitted/same → `IsActive = true`. Inactive owner + omitted `targetAdminId` → `409`; invalid target → `422`; valid active `Admin` → `user.AdminId = targetAdmin.Id`, `IsActive = true`.
    - Rotate `user.SecurityStamp = Guid.NewGuid()`, save, commit, and call `_stampValidator.Evict(userId)` post-commit.
    - Preserve existing `PasswordHash`, `MustChangePassword`, wiped `TeamMemberships`, and unassigned open tasks. Keep `UX_Users_Email` unique across active and inactive rows (`409` on duplicate create).
- **Includes (Frontend — Reactivation UI):**
  - `src/TMS.Web/src/components/ConfirmDialog.tsx`: optional `confirmVariant?: "danger" | "primary"` (default `"danger"`).
  - `src/TMS.Web/src/types/api.ts`: add `adminIsActive: boolean` to `ManagedUserDto` and `ReactivateUserRequest` (`{ targetAdminId?: string | null }`).
  - `src/TMS.Web/src/features/teams/useUsers.ts`: add `useReactivateUser` (`PATCH /api/users/${userId}/reactivate`, omits `body` when `targetAdminId` is absent/null/empty string, invalidates `["users"]` and `ADMINS_QUERY_KEY` on success and on `400`/`404`/`409`/`422`).
  - `src/TMS.Web/src/features/super-admin/useAdmins.ts`: update `useDeactivateAdmin` to invalidate `["users"]` alongside `ADMINS_QUERY_KEY` on success and on `404`/`409` errors so `UsersDirectoryPanel` does not retain stale `adminIsActive: true`.
  - `src/TMS.Web/src/features/teams/ReactivateUserModal.tsx`: dedicated modal (follows `RestoreTeamModal.tsx` structure) for `SuperAdmin` when `!user.adminIsActive`, to select an active target `Admin` (disables submit without selection or when 0 active Admins exist; renders `400`/`409`/`422` errors inline).
  - `src/TMS.Web/src/features/teams/UsersDirectoryPanel.tsx`: swap `Deactivate` ↔ `Reactivate` based on `user.isActive`; disabled with native `title="Owner Admin is inactive"` when `!user.adminIsActive && !canReactivateOrphan` (where `canReactivateOrphan` is `true` only for `SuperAdmin`).
  - `src/TMS.Web/src/features/teams/TeamManagementPage.tsx`: orchestrates `ConfirmDialog` (`confirmVariant="primary"`) for active-owner reactivation and `ReactivateUserModal` for inactive-owner reactivation (`SuperAdmin`); resets `reactivateTarget`, `reactivateError`, and `reactivateModalUser` on `selectedAdminId` change.
  - `src/TMS.Web/src/features/super-admin/AdminManagementPage.tsx`: swap `Deactivate` ↔ `Reactivate` based on `admin.isActive` using `ConfirmDialog` (`confirmVariant="primary"`) and `useReactivateUser`, with inline `reactivateError`.
- **Excludes:** New npm or NuGet packages, duplicate `/api/super-admin/admins/{userId}/reactivate` endpoint, restoring old `TeamMemberships` or task assignments, changing `PasswordHash` or `MustChangePassword` on reactivation, reusing deactivated email for a new user row, hard-deleting users, or altering already-applied migrations.
- **Carry-over note:** Phase 7 (`ReassignUser` & Team Soft-Delete) uncommitted changes remain in the working tree; Phase 7 manual walkthrough stays included in `G7`.

- [ ] G1: Root solution (`TMS.slnx`), API, and test projects compile on .NET 10 with zero errors
  CHECK: dotnet build TMS.slnx --nologo
  EXPECT: /0 Error\(s\)/
  EVIDENCE: pending

- [ ] G2: Backend xUnit suite passes against local `TMS_Test`, including new `UserAndAdminReactivationTests`
  EVIDENCE: pending
  - Verifies:
    - `401` unauthenticated and non-`SuperAdmin` missing `AdminId` claim; `403` `TeamLead`/`Member`; `404` missing user/malformed GUID/cross-silo/`Admin`-targeting-`Admin`/`Admin`-targeting-`SuperAdmin` (including self-target `Admin` → `404`); `409` `SuperAdmin`-targeting-`SuperAdmin`, missing `AdminId` on `Standard`, and concurrent `user.AdminId != userHint.AdminId`.
    - Idempotent `204` when already active (with stale cache eviction); `400` if non-empty `targetAdminId` is passed for an active `Admin`, or a different `targetAdminId` for an active `Standard` user.
    - Empty body, `{}`, `{ "targetAdminId": null }`, and `{ "targetAdminId": "00000000-0000-0000-0000-000000000000" }` all behave as omitted.
    - Active owning `Admin`: reactivates in place (`IsActive = true`, `PasswordHash` & `MustChangePassword` preserved, `TeamMemberships` stay empty, computed `ActiveUserCount` increments); `204` when `targetAdminId == ownerAdmin.Id`; `400` if a different `targetAdminId` is supplied.
    - Inactive owning `Admin` (`SuperAdmin` caller): `409` without `targetAdminId`; `422` for missing/inactive/non-`Admin` target; valid active `targetAdminId` atomically moves `user.AdminId`, sets `IsActive = true`, rotates `SecurityStamp`, and updates computed `ActiveUserCount` on target `Admin`.
    - `SuperAdmin` reactivating an inactive `Admin`: `400` if non-empty `targetAdminId` is supplied; sets `IsActive = true`, rotates `SecurityStamp`, and returns `204` (idempotent if already active).
    - Reactivated `Standard` and `Admin` users can log in again with their previous password; `ManagedUserDto.AdminIsActive` reflects owning `Admin`'s active state on `GET /api/users` and `POST /api/users`.
    - Creating a new user with a deactivated user's email still returns `409`.
    - Concurrent `ReactivateUser` calls cross-targeting each other as `targetAdminId` complete with `204` or `409` (optimistic concurrency guard) and zero SQL Server `1205` deadlocks or `500` responses.
  CHECK: node -e "const cp=require('child_process');const bs=String.fromCharCode(92);const out=cp.execSync('dotnet test TMS.slnx --nologo --no-build --verbosity normal',{encoding:'utf8',maxBuffer:50*1024*1024});process.stdout.write(out);const req=['LifecycleIntegrationTests','UserReassignAndTeamSoftDeleteTests','UserAndAdminReactivationTests'];const missing=req.filter(c=>!new RegExp('Passed'+bs+'s+['+bs+'w.]*'+c+bs+'.').test(out));if(!/Test Run Successful\./.test(out)||/\bFailed:\s+[1-9]/.test(out)||/\bSkipped:\s+[1-9]/.test(out)||missing.length){console.error('Missing/failed classes:',missing);process.exit(1);}console.log('BACKEND_PHASE8_TESTS_VERIFIED');"
  EXPECT: BACKEND_PHASE8_TESTS_VERIFIED

- [x] G3: Frontend TypeScript type-check passes with zero errors (`src/TMS.Web`)
  CHECK: node -e "const cp=require('child_process');cp.execSync('npx tsc --noEmit',{stdio:'inherit'});console.log('TYPECHECK_VERIFIED');"
  EXPECT: TYPECHECK_VERIFIED
  CWD: src/TMS.Web
  EVIDENCE: automatic-evidence=v1; definition-sha256=bb41789672f47e9d97296fd99434a45ce13c18492ac024c560288b079bd9e75d; exit=0; EXPECT=matched; output-sha256=73e7ed0276c7c363543d2c40c2d63a19b1057d51f0f7ab71f6cd790653366b71; output-bytes=19; shell=C:\WINDOWS\system32\cmd.exe; cwd=C:\Users\harshal.bhoyar\TMS_AI_Assignment\TMS\src\TMS.Web; path=239a1627869e/44 entries

- [x] G4: Frontend Vitest + RTL + MSW v2 tests pass (existing 23 + new `ReactivateUserModal.test.tsx` >= 24; covers `TeamManagementPage.test.tsx`, `AdminManagementPage.test.tsx`, `ReactivateUserModal.test.tsx`, `useDeactivateAdmin` invalidating `["users"]`, `400`/`409`/`422` modal errors, and `selectedAdminId` reset)
  CHECK: node -e "const cp=require('child_process');const raw=cp.execSync('npm run test -- --run',{encoding:'utf8'});const out=raw.replace(/\x1b\[[0-9;]*m/g,'');process.stdout.write(raw);const m=out.match(/Test Files\s+(\d+)\s+passed/);const req=['TeamManagementPage.test.tsx','AdminManagementPage.test.tsx','ReactivateUserModal.test.tsx'];const missing=req.filter(f=>!out.includes(f));if(!m||Number(m[1])<24||/\b[1-9]\d*\s+(failed|skipped)\b/i.test(out)||missing.length){console.error('Missing/failed:',missing);process.exit(1);}console.log('FRONTEND_PHASE8_TESTS_VERIFIED');"
  EXPECT: FRONTEND_PHASE8_TESTS_VERIFIED
  CWD: src/TMS.Web
  EVIDENCE: automatic-evidence=v1; definition-sha256=c4255ea49a84700ec146c247ec68a8cd97931c59308db6e112157d3c778b1539; exit=0; EXPECT=matched; output-sha256=9183cd290eb3d547e882874beb674f0949e7cce8143dab2e13bc08a5dba84d83; output-bytes=21533; shell=C:\WINDOWS\system32\cmd.exe; cwd=C:\Users\harshal.bhoyar\TMS_AI_Assignment\TMS\src\TMS.Web; path=239a1627869e/44 entries

- [x] G5: Frontend production Vite build succeeds and retains Brand Kit tokens/fonts
  CHECK: node -e "const fs=require('fs'),path=require('path'),cp=require('child_process');cp.execSync('npm run build',{stdio:'inherit'});const html=fs.readFileSync('dist/index.html','utf8');const cssDir='dist/assets';const cssFiles=fs.readdirSync(cssDir).filter(f=>f.endsWith('.css')).map(f=>fs.readFileSync(path.join(cssDir,f),'utf8')).join('\n');if(!html.includes('Space+Grotesk')||!html.includes('Inter')||!html.includes('Material+Symbols+Rounded')||!cssFiles.includes('--md-sys-color-primary'))process.exit(1);console.log('BRAND_KIT_VERIFIED');"
  EXPECT: BRAND_KIT_VERIFIED
  CWD: src/TMS.Web
  EVIDENCE: automatic-evidence=v1; definition-sha256=49724b9feb594c3ce0a2e928d01d483562918323d434b6d180f378ffb8c94441; exit=0; EXPECT=matched; output-sha256=e446a82aaf820c84c86b2269de3c13a38c2caeb22c1a30887e86fc4b648e95a5; output-bytes=1603; shell=C:\WINDOWS\system32\cmd.exe; cwd=C:\Users\harshal.bhoyar\TMS_AI_Assignment\TMS\src\TMS.Web; path=239a1627869e/44 entries

- [x] G6: Scope boundaries, dependency allowlist/blocklist, and static hygiene
  CHECK: node -e "const fs=require('fs'),path=require('path');const required=['src/TMS.Api/DTOs/Users/ReactivateUserRequest.cs','src/TMS.Api/Features/Users/ReactivateUserHandler.cs','src/TMS.Web/src/features/teams/ReactivateUserModal.tsx'].filter(p=>!fs.existsSync(p));const bareIgnore=[];function walkApi(d){for(const e of fs.readdirSync(d,{withFileTypes:true})){const p=path.join(d,e.name);if(e.isDirectory())walkApi(p);else if(/\.cs$/.test(e.name)){const t=fs.readFileSync(p,'utf8');if(/\.IgnoreQueryFilters\s*\(\s*\)/.test(t))bareIgnore.push(p);}}}walkApi('src/TMS.Api');const pkg=JSON.parse(fs.readFileSync('src/TMS.Web/package.json','utf8'));const deps=Object.keys({...pkg.dependencies,...pkg.devDependencies});const forbiddenDeps=['class-variance-authority','clsx','tailwind-merge','lucide-react','framer-motion','zod','react-hook-form','formik','axios','redux','zustand','jotai','sonner','react-hot-toast'];const badDeps=forbiddenDeps.filter(d=>deps.includes(d));const csproj=fs.readFileSync('src/TMS.Api/TMS.Api.csproj','utf8');const pkgCount=(csproj.match(/<PackageReference\b/g)||[]).length;const hits=[];function walkWeb(d){for(const e of fs.readdirSync(d,{withFileTypes:true})){if(e.name==='__tests__')continue;const p=path.join(d,e.name);if(e.isDirectory())walkWeb(p);else if(/\.(ts|tsx)$/.test(e.name)){const t=fs.readFileSync(p,'utf8');if(/\b(localStorage|sessionStorage|console\.log|animate-in)\b/.test(t))hits.push(p);}}}walkWeb('src/TMS.Web/src');if(required.length||bareIgnore.length||badDeps.length||pkgCount!==2||hits.length){console.error({required,bareIgnore,badDeps,pkgCount,hits});process.exit(1);}console.log('PHASE8_HYGIENE_VERIFIED');"
  EXPECT: PHASE8_HYGIENE_VERIFIED
  EVIDENCE: automatic-evidence=v1; definition-sha256=fdd82011df9b9d65dec0e2efd4898593b68ac95d91a804ab57e4935382ce5235; exit=0; EXPECT=matched; output-sha256=6d56de59030c3cf5201ee84dae40bc59b68aab5ace960150bb25cf5a1cad6f76; output-bytes=24; shell=C:\WINDOWS\system32\cmd.exe; cwd=C:\Users\harshal.bhoyar\TMS_AI_Assignment\TMS; path=239a1627869e/44 entries

- [ ] G7: Manual end-to-end browser walkthrough (Phase 8 reactivation + Phase 7 carry-over)
  - Verify as `SuperAdmin`: deactivate and reactivate an `Admin` (confirm `Users` tab reflects updated `adminIsActive` without a full page reload); deactivate and reactivate a `Standard` user under an active `Admin` (user can log in again with old password, remains unassigned); reactivate a `Standard` user whose owning `Admin` is inactive via `ReactivateUserModal` selecting another active `Admin` (moves `AdminId`, updates `activeUserCount`).
  - Verify as `Admin`: sees `Reactivate` only for inactive own-silo `Standard` users; reactivating succeeds; cannot reactivate `Admin`s or cross-silo users.
  - Carry-over from Phase 7: reassign a `Standard` user to another active `Admin`; soft-delete a team, confirm it appears in Trash, and restore it.

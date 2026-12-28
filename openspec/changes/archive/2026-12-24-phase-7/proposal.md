# Proposal: Phase 7 — Reassign Standard User & Soft-Delete Teams

## Why
Currently, deactivating an Admin requires deactivating all their active Standard users and reassigning every team (with no way to move a Standard user to another Admin or delete a team). Phase 7 adds **SuperAdmin-only Standard User Reassignment** and **SuperAdmin-only Team Soft-Delete, Trash & Restore**, keeping strict Admin silo isolation, `Done` task history, and immediate HTTP/SignalR revocation intact.

## What Changes
- **Database (`src/TMS.Api/Common/Data/`):**
  - Add `DeletedAt`/`DeletedById` to `Team`, add `SoftDeleteFilter` (`"SoftDelete"`) alongside `AdminFilter`, and change `UX_Teams_AdminId_Name` to a filtered unique index (`WHERE [DeletedAt] IS NULL`) via new EF migration `AddTeamSoftDeleteFields`.
- **Backend (`src/TMS.Api/`):**
  - Add `ReassignUserRequest`, `ReassignUserResultDto`, `ReassignUserHandler` (`POST /api/super-admin/users/{userId}/reassign`, `SuperAdminOnly`).
  - Add `DeletedTeamDto`, `RestoreTeamRequest`, `DeleteTeamHandler`, `GetTeamTrashHandler`, `RestoreTeamHandler` (`TeamsController`, `SuperAdminOnly`).
  - Add `ConnectionTracker.GetAllTeamConnectionIds(Guid teamId)` and put `SuperAdmin` under `teamLock` + DB re-check in `TaskHub.OnConnectedAsync`.
  - Fix `GetTaskTrashHandler` to check active team existence before querying tasks (returns `404` for soft-deleted teams).
- **Frontend (`src/TMS.Web/`):**
  - Add `useReassignUser` in `features/super-admin/useAdmins.ts` and `useDeleteTeam`/`useTeamTrash`/`useRestoreTeam` in `features/teams/useTeams.ts`.
  - Add `ReassignUserModal.tsx` (`UsersDirectoryPanel` `Reassign` button, `SuperAdmin` only).
  - Add `Delete` button + reused `ConfirmDialog` on `TeamsPanel` / `TeamManagementPage` (`SuperAdmin` only).
  - Add `Tasks`/`Teams` tabs to `TrashPage.tsx` (`Teams` tab `SuperAdmin` only, accessible even with 0 active teams) with `DeletedTeamsTable.tsx` and `RestoreTeamModal.tsx`.
- **Tests:**
  - Add `tests/TMS.Api.Tests/UserReassignAndTeamSoftDeleteTests.cs`.
  - Add `ReassignUserModal.test.tsx` and extend `TeamManagementPage.test.tsx` & `TrashPage.test.tsx`.

## Non-Goals
- No new NuGet or npm packages.
- No hard-deleting teams, users, or tasks.
- No bare `.IgnoreQueryFilters()` calls.
- No editing already-applied EF migrations.
- Live sync bug investigation stays a separate track.

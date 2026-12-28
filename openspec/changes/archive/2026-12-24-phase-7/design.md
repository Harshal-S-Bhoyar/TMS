# Design

See the full architecture spec, lock ordering, error contracts, edge cases, and component inventory in [docs/designs/phase-7.md](../../../docs/designs/phase-7.md).

## Key Technical Decisions
- **Deterministic dual-row `Users` lock** in `ReassignUserHandler` (`firstId < secondId` with `UPDLOCK, HOLDLOCK`) prevents AB-BA deadlocks during concurrent opposite reassigns/deactivations.
- **Re-applied predicates + `UpdatedAt` filter** in `ReassignUserHandler` prevents clobbering concurrent task reassignment and emitting bogus `TaskUpdated` events.
- **Team `SoftDeleteFilter` + `FromSqlInterpolated`** enforces `DeletedAt == null` on all normal team queries, `teamCount`, and Admin deactivation checks; `RestoreTeamHandler` explicitly calls `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` and locks `ownerAdmin` with `UPDLOCK, HOLDLOCK` even on in-place restore.
- **Cross-Admin `RestoreTeam`** bypasses `SoftDeleteFilter` when moving `Tasks.AdminId` and clearing `AssigneeId` on non-`Done` tasks to prevent leaking old-silo emails in Task Trash.
- **`TaskHub.OnConnectedAsync` `SuperAdmin` race fix** moves `SuperAdmin` inside `teamLock` + `IsAuthorizedForTeamAsync` re-check so soft-delete evictions cannot leave ghost subscriptions.
- **`GetTaskTrashHandler` fix** checks active team existence before querying tasks so soft-deleted teams return `404` instead of exposing trashed tasks.
- **UI reuse:** `ConfirmDialog.tsx` reused for Delete Team; `useReassignUser` lives in `useAdmins.ts` matching `useReassignTeam`; `TrashPage.tsx` renders `Teams` tab even when active `teams.length === 0`.

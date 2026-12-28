# Design: Phase 5 & 6

Full technical specification lives in [docs/designs/phase-5-6.md](../../../docs/designs/phase-5-6.md).

## Key Choices
- **Named Query Filter Isolation:** `GetTaskTrashHandler` and `RestoreTaskHandler` call `.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])` so the `"Admin"` filter remains enforced.
- **Role-Scoped Restore Check:** `RestoreTaskHandler` validates `AssigneeId` via `ValidAssigneePool.IsValidAssigneeAsync` and clears invalid/inactive/removed assignees to `null`.
- **Atomic Safe Deactivation:** `DeactivateUserHandler` uses one `READ COMMITTED` transaction (`UPDLOCK, HOLDLOCK`) to unassign open non-deleted tasks (`Status != Done`), preserve `Done` history, delete all `TeamMemberships`, set `IsActive = false`, and rotate `SecurityStamp`. Cache eviction, `AbortUserConnections(userId)`, and `TaskUpdated` broadcasts run strictly after commit.
- **Single Shared Dialog:** `ConfirmDialog.tsx` wraps the existing `ui/dialog.tsx` (`@radix-ui/react-dialog`) for Soft-Delete Task, Deactivate User, and Deactivate Admin.
- **Trash Route:** `/trash` with team selector honoring `SuperAdmin` `adminId` query filter, plain `Trash` link in `SidebarNav.tsx` under `MANAGE` (no extra count endpoint).
- **Phase 6 Automated Verification:** `HardeningAndVerificationTests.cs` checks `IX_Tasks_Team_Status_DueDate` via `SET SHOWPLAN_XML ON` and audits RFC 9457 `ProblemDetails` + zero leakage of `passwordHash`, `securityStamp`, or cross-Admin IDs.

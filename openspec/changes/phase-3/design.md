# Design

See full spec, transaction locking rules, DTO shapes, glossary, and component inventory in [docs/designs/phase-3.md](../../../docs/designs/phase-3.md).

## Key Architectural Choices

1. **Baseline claim policies + `TeamAccessHelper` (no middleware):** Keeps `[Authorize(Policy = ...)]` explicit on `TasksController`/`TeamsController`. Policies require `admin_id` claim **only** for `SystemRole.Standard` (never `Admin`, whose `AdminId` is `null` and computed as `UserId` by `CurrentUser.AdminId`). `TeamAccessHelper` enforces `404` for missing/cross-Admin `teamId` and `403` for in-scope denials without double-querying or middleware indirection.
2. **Phase 2 lock order (`Teams → TeamMemberships → Tasks`):** Task writes run in `READ COMMITTED` transactions acquiring `Teams WITH (UPDLOCK, HOLDLOCK)` first (sole explicit lock, matching `RemoveTeamMemberHandler.cs:45-48`, `UpsertTeamMemberHandler.cs:62-65`, and `ReassignOrphanedTeamHandler.cs:50-53`) so concurrent team reassignments or member removals cannot corrupt `AdminId` or leave removed-member assignees.
3. **Native `byte[]? RowVersion` + stale-before-no-op:** `System.Text.Json` maps Base64 ↔ `byte[]` natively (`400` on invalid Base64 or `Length != 8`); `PATCH /status` checks `RowVersion.SequenceEqual` before short-circuiting identical status updates.
4. **URL `?adminId=...` filter state & Radix sentinel values:** `DashboardLayout`, `TeamManagementPage`, and `TaskTablePage` share `SuperAdmin`'s selected `Admin` via `useSearchParams()` with a UUID guard — zero React Context or extra state libraries. Radix `Select` items use non-empty sentinels (`"unassigned"` → `null`, `"all"` → `undefined`) because `<Item value="">` throws at runtime.
5. **Native TanStack Table v9 (`useTable` + `tableFeatures({})` + `table.FlexRender`):** Static module-level `const features = tableFeatures({});`, server-side filtering, deterministic sorting (`dueDate`/`asc` default, invalid values fall back to defaults, `NULL` `DueDate` last, `High > Medium > Low`, `ToDo < InProgress < Done`, `.ThenBy(t => t.Id)`), and `placeholderData` scoped strictly to the same `teamId`.

## Risks / Trade-offs

- **Key lookups on `GET /api/teams/{teamId}/tasks`:** Projecting `Description`, `CreatedAt`, `UpdatedAt`, and `LastStatusChanged*` triggers key lookups on `IX_Tasks_Team_Status_DueDate`. Accepted for Phase 3; covering-index `INCLUDE` tuning deferred to Phase 6.
- **Per-team write serialization:** `Teams WITH (UPDLOCK, HOLDLOCK)` serializes concurrent writes within the same team to prevent `AdminId` corruption and deadlocks across Phase 2 handlers. Other teams are unaffected.
- **No optimistic status updates yet:** `StatusDropdown` disables while `mutation.isPending` and refetches on completion/`409`, deferring `onMutate` rollback until SignalR lands in Phase 4.

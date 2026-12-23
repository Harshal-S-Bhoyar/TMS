# Design

See full spec, TOCTOU ordering, cache patch semantics, handler table, and test strategy in [docs/designs/phase-4.md](../../../docs/designs/phase-4.md).

## Key Architectural Choices

1. **Single-dictionary `ConnectionTracker` (no reverse indexes, no `IHubContext` DI):** `Dictionary<string, TrackedConnection>` under one `lock` storing `(UserId, Role, Abort, TeamIds)` eliminates desync bugs for `<500` concurrent users (`Documents/architecture_decisions_and_folder_structure.md`, ADR-0003) and avoids circular DI. `AbortUserConnections` removes matching entries under lock, copies `Abort` delegates, releases lock, and invokes each inside individual `try/catch`.
2. **TOCTOU-safe `TaskHub.OnConnectedAsync`:** Validate non-empty `Context.User` claims directly (`NameIdentifier`, exact-case `Role`, `SecurityStamp`, `admin_id` for `Standard`) → check `SecurityStampValidator.GetOrLoadAsync` → `_tracker.Track` → **re-check** `GetOrLoadAsync` → query authorized `teamIds` with default `"Admin"` filter active (`AppDbContext.cs:105-109` passes `SuperAdmin`) → record `teamId` before `Groups.AddToGroupAsync` → re-check membership after await → **re-query authorized `teamIds` from DB** and remove any concurrently revoked team from tracker and group.
3. **Strict post-commit ordering with `CancellationToken.None`:**
   - Broadcasts/group sync run strictly after `CommitAsync`, wrapped in `try/catch` warning log so transient socket errors never fail committed HTTP responses.
   - `CreateTeamHandler` and `UpsertTeamMemberHandler` re-check active ownership/membership post-await and evict if concurrently revoked.
   - `RemoveTeamMemberHandler` and `ReassignOrphanedTeamHandler` capture active open task IDs with `"SoftDelete"` and `"Admin"` filters active before `ExecuteUpdateAsync` and, when `affectedIds.Count > 0`, project fresh `TaskDto`s (fresh `RowVersion` / JSON `rowVersion`) after `ExecuteUpdateAsync` before commit — preventing both soft-deleted leaks and stale `rowVersion` broadcasts.
   - `AdminResetPasswordHandler`, `ResetPasswordHandler`, and `ChangePasswordHandler` enforce `CommitAsync` → `_stampValidator.Evict` → `_tracker.AbortUserConnections`.
4. **Locked 3-event SignalR contract:** Only `TaskCreated(TaskDto)`, `TaskUpdated(TaskDto)`, and `TaskDeleted({ taskId, teamId })` — no `TeamReassigned` or `RemovedFromTeam` events.
5. **Hybrid SignalR cache patch + shared `taskCache.ts`:** Pure helpers (`compareRowVersions`, `patchTaskInPagedData`, `removeTaskFromPagedData`, `applyStatusDelta`) shared by `signalr.ts` and `useUpdateTaskStatus`. Unsigned byte-by-byte Base64 `rowVersion` comparison (safe `atob` / length `=== 8` check) prevents out-of-order stale overwrites.
6. **Targeted single-row optimistic rollback:** `useUpdateTaskStatus.onError` reverts only the failing `taskId` and its status delta (when `context?.previousStatus !== undefined` and the row is still at `context.targetStatus`), then invalidates `["team-tasks", teamId]`.
7. **Unified `modalMode` in `TaskTablePage.tsx`:** Single `modalMode: "closed" | "detail" | "form"` + `selectedTaskSnapshot` prevents stacked Radix `Dialog`s and keeps the 312-line file lean. `assignQuery` stays gated on `modalMode === "form"`. `stopPropagation` on Title button, `StatusDropdown` wrapper, and `Edit` plus `e.currentTarget.contains(e.target)` guards against double-open and Radix `Select.Portal` synthetic click bubbling.

## Risks / Trade-offs

- **`SameSite=Lax` cookie constraint:** Works across same-site localhost ports (`5173` ↔ `7001`), but blocks cookies across different eTLD+1 domains.
- **No URL deep-link for `TaskDetailModal`:** Plain `useState` avoids adding a new single-task `GET` endpoint; modal closes on page reload.
- **Unexpected `onclose` invalidation of `CURRENT_USER_QUERY_KEY`:** During a transient backend outage where `GET /api/auth/me` also returns `500`, `AuthGuard` flips to `"Unable to verify session"` until retry.
- **`DashboardLayout.tsx` size ceiling (~193 lines):** Adding SignalR lifecycle and status badge pushes it past ~200 lines; extract a small `useTaskHubSync` hook if needed for readability.
- **Raw WebSocket helper in `TaskHubIntegrationTests.cs`:** Adds ~60 lines of private `\x1e` framing code inside the test class in exchange for zero new NuGet packages and direct raw JSON enum assertions.

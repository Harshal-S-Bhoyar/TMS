# Product & Business Requirements Document (PRD + BRD)

## 1. Executive Summary
The **Multi-Team Task Management System** is a real-time, collaborative web application for organizations with isolated administrative units (**Admins**), each managing **Teams**, **Team Leads**, and **Members**. It enforces a four-tier superset role hierarchy, strict assignee-only **Status** updates, server-enforced first-login password changes, soft-delete with privileged restore, optimistic UI, and live SignalR sync.

---

## 2. Business Requirements (BRD)

### 2.1 Business Objectives
- **Strict Accountability:** Only `Task.AssigneeId` can mutate **Status**. Absent assignees are handled via explicit reassignment by a **Team Lead**, **Admin**, or **Super Admin** within scope.
- **Admin Data Isolation:** Separate **Admins** cannot view or leak each other's data; **Super Admins** hold full cross-Admin oversight.
- **Safe Data Lifecycle:** No hard deletes of users or tasks; `Done` tasks cannot be deleted; departing users' open tasks are cleanly unassigned and their team memberships removed; Admins with active teams or active users cannot be deactivated.
- **Zero-Friction Collaboration:** Instant optimistic UI with live SignalR sync on a lean single-server footprint (< 500 concurrent users).

### 2.2 Role Hierarchy & Permissions Matrix (Superset Model)

| Capability | Super Admin | Admin | Team Lead | Member |
|---|:---:|:---:|:---:|:---:|
| Create / Deactivate **Admin** accounts | ✅ | ❌ | ❌ | ❌ |
| Reassign orphaned **Teams** between **Admins** | ✅ | ❌ | ❌ | ❌ |
| Create / Manage **Teams** & **Users** | ✅ (explicit `adminId`) | ✅ (own scope) | ❌ | ❌ |
| Assign **Team Lead** (`0..1`) & **Members** | ✅ (all Admins) | ✅ (own scope) | ❌ | ❌ |
| View Trash & Restore soft-deleted **Tasks** | ✅ (all Admins) | ✅ (own scope) | ❌ | ❌ |
| Create / Edit / Reassign / Soft-Delete **Tasks** (non-`Done`) | ✅ (all Teams) | ✅ (own Teams) | ✅ (own Team) | ❌ |
| View all **Tasks** | ✅ (all Teams) | ✅ (own Teams) | ✅ (own Team) | ✅ (own Team) |
| Update **Task Status** (assigned to self) | ✅ | ✅ | ✅ | ✅ |
| Update **Task Status** (assigned to another user) | ❌ (reassign first) | ❌ (reassign first) | ❌ (reassign first) | ❌ |

---

## 3. Product Requirements (PRD)

### 3.1 Core Functional Requirements
1. **Auth, Forced Password Change, Brevo Email OTP Reset & Instant Revocation:** HttpOnly cookie auth; new/admin-reset users have `MustChangePassword = true`. A backend authorization filter (`MustChangePasswordFilter`) blocks all endpoints (`403 PASSWORD_CHANGE_REQUIRED`) except `GET /api/auth/me`, `POST /api/auth/change-password`, `POST /api/auth/logout`, and anonymous auth routes, and rejects SignalR connections until changed. Self-service Forgot Password uses a 3-step **Brevo Email OTP** verification flow (`forgot-password` → `verify-reset-otp` → `reset-password`, backed by `PasswordResetOtps` with hashed OTP/token, expiry, rate limit, and zero email enumeration; no unverified email-only reset); Admin/Super Admin manual reset remains available. Deactivation kills HTTP + SignalR immediately via `SecurityStamp`.
2. **Team & Membership Management:** `0..1` **Team Lead** per **Team**; multi-team membership per user; `AdminId` auto-stamped for **Admins** and explicitly passed by **Super Admins**. Transferring a **Team** between **Admins** atomically updates `Teams.AdminId` and **both active and soft-deleted** `Tasks.AdminId`, deletes all `TeamMemberships` for that Team (preventing cross-Admin leaks), and clears `AssigneeId = null` on **all** open (`Status != Done`) tasks so the new **Admin** staffs the Team fresh.
3. **Task Management & Valid Assignee Pool (Role-Scoped):** Assignees must be active and in the **Team** roster (`TeamMemberships`) for `Standard` callers (`TeamLead`/`Member`); **Admin** and **Super Admin** callers may also assign the owning **Admin**. **Super Admin** is never assignable (`422`) or shown in `/assignees`. Optimistic concurrency via `RowVersion`.
4. **Unified Task Hub & Live Sync:** Single real-time table with status counters, filters, `"My Tasks"` toggle, optimistic **Status** dropdown, and SignalR cache patching.
5. **Soft Delete, Trash & Safe Deactivation:**
   - Non-`Done` tasks soft-delete (`DeletedAt`); `Done` tasks are blocked (`409`). Only **Admin**/**Super Admin** view Trash and restore (auto-clearing invalid assignees).
   - Deactivating a **Member** or **Team Lead** unassigns open tasks (keeps `Done` history) and removes all their `TeamMemberships` rows (freeing the lead slot and keeping rosters clean).
   - Deactivating an **Admin** who owns any **Teams** OR any active **Standard Users** is blocked (`409`); Super Admin must reassign all Teams and deactivate all active Standard Users first.
   - Single **Super Admin** enforced in SQL Server (`UX_Users_SingleSuperAdmin`); cannot be deactivated (`409`).

### 3.2 Out of Scope (v1)
- Drag-and-drop Kanban board, file attachments, comments, OAuth/SSO, transferring Standard Users between Admins, and Redis multi-node scaling.

---

## 4. What to Avoid During Development
- **Single `SuperAdmin` via DB constraint:** Enforce at most one `Role = 'SuperAdmin'` row via `UX_Users_SingleSuperAdmin` and keep `SuperAdmin` out of task assignee pools.
- **Avoid hard-deleting users or tasks:** Use `IsActive = false` and `DeletedAt`.
- **Avoid UI-only `MustChangePassword` checks:** Enforce server-side on both REST controllers and SignalR.
- **Avoid leaving old `TeamMemberships` attached on Team transfer:** Clear all memberships and open task assignees atomically.
- **Avoid allowing `Done` task deletion or non-assignee status edits.**
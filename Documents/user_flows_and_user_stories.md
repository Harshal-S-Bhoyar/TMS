# User Flows & User Stories

## 1. Core User Flows

### 1.1 Optimistic Status Update & Live Sync Flow

```mermaid
sequenceDiagram
    actor Assignee as Assigned User (Any Role)
    participant UI as React + TanStack Query
    participant API as REST API Controller (VSA)
    participant DB as SQL Server
    participant Hub as SignalR Hub
    actor Team as Other Team Participants

    Assignee->>UI: Select Status "Done" on own assigned Task
    UI->>UI: Optimistically update cache (RowVersion + Status)
    UI->>API: PATCH /api/teams/{teamId}/tasks/{id}/status
    API->>API: Validate Cookie + SecurityStamp + TaskAssigneeOnly
    API->>DB: Update Status WHERE Id = @id AND RowVersion = @rv
    alt Success
        DB-->>API: 1 row affected + new RowVersion
        API->>Hub: SendAsync("TaskUpdated", dto) to Group("team-{teamId}")
        Hub-->>Team: Push TaskUpdated event
        Team->>Team: Patch TanStack Query cache (filters preserved)
        API-->>UI: 200 OK (new RowVersion)
    else 409 Conflict / 403 Forbidden
        API-->>UI: Error response
        UI->>UI: Rollback cache to previous snapshot + show toast
    end
```

### 1.2 Safe Deactivation & Instant Revocation Flow

```mermaid
flowchart LR
    A[Admin/SuperAdmin deactivates User] --> B{Admin with Teams/Active Users OR Self/Last SuperAdmin?}
    B -- Yes --> C[Return 409 Conflict]
    B -- No --> D[Unassign open Tasks incl. all Teams for SuperAdmin & drop TeamMemberships]
    D --> E[Set IsActive = false & rotate SecurityStamp]
    E --> F[Evict IMemoryCache & Abort SignalR connections]
    F --> G[Next HTTP request returns 401 Unauthorized]
```

### 1.3 Forced Password Change & Cookie Refresh Flow

```mermaid
sequenceDiagram
    actor User as Authenticated User (MustChangePassword = true)
    participant API as AuthController (VSA)
    participant DB as SQL Server
    participant Cache as IMemoryCache

    User->>API: POST /api/auth/change-password
    API->>DB: Verify currentPassword, hash newPassword, MustChangePassword = false, rotate SecurityStamp
    API->>Cache: Update cached SecurityStamp
    API->>User: HttpContext.SignInAsync (new HttpOnly cookie with new SecurityStamp) + 204 No Content
```

### 1.4 Remove Member from Team Flow

```mermaid
flowchart LR
    A[Admin/SuperAdmin calls DELETE /teams/teamId/members/userId] --> B[Begin Transaction]
    B --> C[Delete TeamMembership row]
    C --> D[Set AssigneeId = null on open Tasks in teamId where AssigneeId == userId]
    D --> E[Commit Transaction & Broadcast TaskUpdated via SignalR]
```

### 1.5 Forgot Password — Brevo Email OTP Reset Flow

```mermaid
sequenceDiagram
    actor User as User (Unauthenticated)
    participant UI as ForgotPasswordPage
    participant API as AuthController (VSA)
    participant DB as SQL Server (PasswordResetOtps)
    participant Brevo as Brevo HTTP API

    User->>UI: Enter email & click Send Code
    UI->>API: POST /api/auth/forgot-password
    API->>DB: If active & past 60s cooldown, invalidate old OTPs & store PBKDF2-hashed 6-digit OTP (10m expiry)
    API->>Brevo: Send OTP email (active user only)
    API-->>UI: Generic 200 OK (no email enumeration)
    User->>UI: Enter 6-digit OTP
    UI->>API: POST /api/auth/verify-reset-otp
    API->>DB: Verify OTP (max 5 attempts), store SHA-256 resetTokenHash (5m expiry)
    API-->>UI: 200 { resetToken }
    User->>UI: Enter New Password + Confirm
    UI->>API: POST /api/auth/reset-password
    API->>DB: Fixed-time token check, update PasswordHash, MustChangePassword=false, rotate SecurityStamp, mark UsedAt
    API-->>UI: 204 No Content (evicts IMemoryCache -> old cookies 401)
    UI->>User: Redirect to /login
```

---

## 2. User Stories & Acceptance Criteria

### Epic 1: Auth & Forced Password Change

* **US-001:** *As a newly created or reset user, I must change my temporary password on first login so my account stays secure.*
  * **AC:** `MustChangePassword == true` blocks all non-auth endpoints (`403 PASSWORD_CHANGE_REQUIRED`) and SignalR connections until `POST /api/auth/change-password` succeeds. Completing password change rotates `SecurityStamp` and re-issues the auth cookie via `SignInAsync` so the user stays logged in.
* **US-002:** *As a user who forgot my password, I want to verify my email via a Brevo 6-digit OTP and set a new password without waiting for an Admin.*
  * **AC:** `forgot-password` returns generic `200` (no email enumeration), OTP is PBKDF2-hashed with 10m expiry / max 5 attempts / 60s cooldown, `resetToken` is SHA-256-hashed with 5m expiry / single-use, and resetting rotates `SecurityStamp` + evicts cache (`401` on old cookies). Unverified email-only reset is forbidden.

### Epic 2: Super Admin Governance & Cross-Admin Oversight

* **US-101:** *As a Super Admin, I want to create/deactivate Admins and reassign orphaned Teams atomically.*
  * **AC:** Reassignment updates `Teams.AdminId` + all active & soft-deleted `Tasks.AdminId`, deletes all `TeamMemberships` for that Team, and clears `AssigneeId = null` on all open (`Status != Done`) tasks in one transaction. Deactivating an Admin with 1+ Teams or 1+ active Standard Users returns `409` (must reassign Teams and deactivate active Users first). Deactivating another Super Admin (when >1 active) unassigns their open tasks across all Teams.
* **US-102:** *As a Super Admin, I want full oversight across all Admins (creating Teams/Users with explicit `adminId`, managing/restoring Tasks).*

### Epic 3: Admin Scope Management

* **US-201:** *As an Admin, I want to create Teams, manage Users/Leads (`0..1`), remove members cleanly, and restore soft-deleted Tasks in my scope.*
  * **AC:** `AdminId` is auto-stamped; 2nd TeamLead returns `409`; removing a member from a Team atomically unassigns their open (`ToDo`/`InProgress`) tasks in that Team while keeping `Done` tasks; restoring a Task with an inactive/removed assignee clears `AssigneeId`.

### Epic 4: Task Management, Soft Delete & Reassignment

* **US-301:** *As a Team Lead, Admin, or Super Admin, I want to create, edit, reassign (when an assignee is absent), and soft-delete non-`Done` Tasks.*
  * **AC:** Assignees must be in the Valid Assignee Pool; deleting a `Done` Task returns `409`; Team Leads cannot access Trash (`403`).

### Epic 5: Member Execution & Live Collaboration

* **US-401:** *As a Member, I want to view/filter all Team Tasks and update `Status` on my assigned Tasks with optimistic UI and live sync.*
  * **AC:** Non-assignees receive `403` on `PATCH /status`; `409` rolls back the dropdown cleanly.

---

## 3. What to Avoid During Development

* **Avoid UI-only permission checks:** Enforce every policy server-side via `[Authorize(Policy = "...")]` and `MustChangePasswordFilter`.
* **Avoid broadcasting full table reloads over SignalR:** Patch the TanStack Query cache with the mutated DTO.
* **Avoid allowing cross-team or cross-Admin assignments:** Validate against the Valid Assignee Pool on every create/update, and clear `TeamMemberships` + open assignees on Team transfer or member removal.
* **Avoid logging the user out on `change-password`:** Always re-issue the auth cookie via `SignInAsync` after rotating `SecurityStamp`.
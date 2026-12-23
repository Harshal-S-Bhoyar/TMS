# UI Wireframes

## 1. Login Screen
*Includes `"Forgot password?"` link navigating to the 3-step Brevo Email OTP recovery screen (`/forgot-password`).*

```text
+-------------------------------------------------------+
|                      TMS (Logo)                       |
|                                                       |
|        +-------------------------------------+        |
|        | Sign in to your workspace           |        |
|        |                                     |        |
|        | Email                               |        |
|        | [ alice@company.com               ] |        |
|        |                                     |        |
|        | Password                            |        |
|        | [ ••••••••••••                    ] |        |
|        |                                     |        |
|        | [            Sign In              ] |        |
|        |                                     |        |
|        |         Forgot password?            |        |
|        +-------------------------------------+        |
+-------------------------------------------------------+
```

---

## 1.5 Forgot Password Screen — Brevo Email OTP (`/forgot-password`)
*3-step self-service flow: Email → 6-digit OTP verification → New Password + Confirm. Unverified email-only reset is strictly forbidden.*

```text
Step 1: Email             Step 2: Verify OTP        Step 3: New Password
+-----------------------+ +-----------------------+ +-----------------------+
| Reset Your Password   | | Enter Verification Code| | Create New Password   |
| Email                 | | 6-digit OTP           | | New Password          |
| [ alice@company.com ] | | [ 482910            ] | | [ ••••••••••••••••  ] |
|                       | |                       | | Confirm New Password  |
| [ Send Code         ] | | [ Verify Code       ] | | [ ••••••••••••••••  ] |
| [ Back to Sign In   ] | | [ Resend code       ] | | [ Reset Password    ] |
+-----------------------+ +-----------------------+ +-----------------------+
```

---

## 2. Forced First-Login / Change Password Screen
*Shown automatically when `mustChangePassword === true`. Enforced server-side via `MustChangePasswordFilter` (`403 PASSWORD_CHANGE_REQUIRED` on all non-auth routes) and SignalR hub rejection until completed.*

```text
+-------------------------------------------------------+
|                      TMS (Logo)                       |
|                                                       |
|        +-------------------------------------+        |
|        | Update Your Password                |        |
|        | You must change your temporary      |        |
|        | password before continuing.         |        |
|        |                                     |        |
|        | Current (Temporary) Password        |        |
|        | [ ••••••••••••                    ] |        |
|        |                                     |        |
|        | New Password                        |        |
|        | [ ••••••••••••••••                ] |        |
|        |                                     |        |
|        | Confirm New Password                |        |
|        | [ ••••••••••••••••                ] |        |
|        |                                     |        |
|        | [      Update & Continue          ] |        |
|        +-------------------------------------+        |
+-------------------------------------------------------+
```

---

## 3. Main Dashboard — Unified Task Hub (All Roles)
*Role-adaptive sidebar: Members/Leads see Teams; Admins add Teams & Users / Trash; Super Admins add Admins + Admin filter. `+ New Task` and `Edit/Delete` show only for Team Lead (in led team), Admin, and Super Admin. Delete is disabled on `Done` tasks. Status dropdown is enabled ONLY when `assigneeId === currentUser.id`.*

```text
+------------------------------------------------------------------------------+
| TMS        [ Admin: Admin A v ]*       ● Live Sync       [ Alice (Lead) v ]  |
+------------------+-----------------------------------------------------------+
| NAVIGATION       | Team Alpha   [ ToDo: 4 ] [ InProgress: 3 ] [ Done: 8 ]    |
|                  |-----------------------------------------------------------|
| TEAMS            | [ Search title... ] [ Status v ] [ Priority v ]           |
| > Team Alpha     | [ Assignee v ]  [x] My Tasks Only        [ + New Task ]   |
|   Team Beta      |-----------------------------------------------------------|
|                  | Title            | Status        | Prio | Assignee   | Due Date   | Last Status Change                     | Act. |
| MANAGE (Admin+)  |------------------+---------------+------+------------+------------+----------------------------------------+------|
|   Teams & Users  | Setup SQL index  | [InProgress v]| High | Bob        | 2026-12-28 | bob@co.com changed To Do → In Progress | ✎ 🗑 |
|   Trash (2)      | Build SignalR    | [ToDo      v] | Med  | Alice      | —          | —                                      | ✎ 🗑 |
|                  | Fix cookie CSRF  | [Done      v] | High | Bob        | 2026-12-20 | bob@co.com changed In Progress → Done  | ✎ 🚫 |
| SYSTEM (Super)   | Write E2E tests  | [ToDo      v] | Low  | Unassigned | 2026-12-30 | —                                      | ✎ 🗑 |
|   Admins         |--------------------------------------------------------------------------------------------------------------|
|                  | Showing 1-4 of 15                                                                [ < Prev ]  1 / 4  [Next >]  |
+------------------+--------------------------------------------------------------------------------------------------------------+
* Admin filter dropdown visible to Super Admin only (`My Tasks` is hidden for `SuperAdmin`).
* `Last Status Change` column format: `"<email> changed <from> → <status> at <time>"` (or `"—"` when never changed).
```

---

## 4. Create / Edit / Reassign Task Modal
*`Status` is NOT editable here (strictly handled via inline `PATCH /status` by the assignee). `Assignee` dropdown is role-scoped (`TeamLead` sees active Team roster; `Admin`/`SuperAdmin` also see owning `Admin`; `SuperAdmin` is never listed).*

```text
+-----------------------------------------------+
| Edit / Reassign Task                      [X] |
+-----------------------------------------------+
| Title *                                       |
| [ Implement optimistic status rollback      ] |
|                                               |
| Description                                   |
| [ Ensure 409 Conflict reverts dropdown...   ] |
|                                               |
| Priority            | Assignee (Reassign)     |
| [ High          v ] | [ Carol (Member)    v ] |
|                                               |
| Due Date                                      |
| [ 2026-12-28      ]                           |
|                                               |
|                      [ Cancel ] [ Save Task ] |
+-----------------------------------------------+
```

---

## 5. Admin Management View (Teams & Users)
*Removing a member from a Team also unassigns their open (`ToDo`/`InProgress`) tasks in that Team.*

```text
+------------------------------------------------------------------------------+
| TMS        [ Tasks ]  [ Teams & Users ]  [ Trash ]       [ Admin User v ]    |
+------------------------------------------------------------------------------+
| TEAMS (Left Panel)              | MEMBERS IN: Team Alpha (Right Panel)       |
| [ + Create Team ]               | [ + Add User to Team ]  [ + New Account ]  |
|                                 |                                            |
| > Team Alpha (Lead: Alice)      | Email              | Team Role  | Actions  |
|   Team Beta  (Lead: None!)      |--------------------+------------+----------|
|   Team Gamma (Lead: Dave)       | alice@co.com       | TeamLead   | Demote   |
|                                 | bob@co.com         | Member     | Make Lead|
|                                 | carol@co.com       | Member     | Remove   |
+------------------------------------------------------------------------------+
```

---

## 6. Trash & Restore View (Admin & Super Admin Only)
*Hidden from Members and Team Leads. Restoring a task whose original assignee is inactive or left the team clears `Assignee` to `Unassigned`.*

```text
+------------------------------------------------------------------------------+
| TMS        [ Tasks ]  [ Teams & Users ]  [ Trash ]       [ Admin User v ]    |
+------------------------------------------------------------------------------+
| Deleted Tasks — Team: [ Team Alpha v ]                                       |
|------------------------------------------------------------------------------|
| Title                 | Former Assignee | Deleted By   | Deleted At | Action |
|-----------------------+-----------------+--------------+------------+--------|
| Old migration script  | Bob (Inactive!) | alice@co.com | Dec 21     |Restore |
| Draft API spec        | Carol           | alice@co.com | Dec 20     |Restore |
+------------------------------------------------------------------------------+
```

---

## 7. Super Admin Dashboard & Reassign Team Modal
*Deactivate button is blocked (`409`) if `Teams Owned > 0` OR `Active Users > 0` (Super Admin must reassign all Teams and **deactivate** all active Standard Users first). Self-deactivation and deactivating the single `SuperAdmin` are disabled/blocked (`409`).*

```text
+------------------------------------------------------------------------------+
| TMS (Super Admin)                                        [ SuperAdmin v ]    |
+------------------------------------------------------------------------------+
| [ + Create Admin ]                                                           |
|                                                                              |
| Admin Email          | Status   | Teams | Active Users | Actions             |
|----------------------+----------+-------+--------------+---------------------|
| admin1@company.com   | Active   | 3     | 12           | [Reassign] [Reset]  |
| admin2@company.com   | Active   | 0     | 0            | [Deactivate][Reset] |
+------------------------------------------------------------------------------+

+-----------------------------------------------+
| Reassign Team: Team Alpha                 [X] |
+-----------------------------------------------+
| Target Admin *                                |
| [ admin2@company.com                      v ] |
|                                               |
| ⚠ Warning: Transferring this Team removes all |
| current Team memberships and unassigns all    |
| open (ToDo/InProgress) Tasks. The new Admin   |
| will staff the Team fresh.                    |
|                                               |
|                    [ Cancel ] [ Reassign ]    |
+-----------------------------------------------+
```

---

## 8. What to Avoid During Development
- **Avoid showing a `Status` dropdown inside the Create/Edit Task Modal:** Status mutations must only happen via the inline table dropdown (`PATCH /status`) to enforce `TaskAssigneeOnly`.
- **Avoid full-page loading spinners on filter/status changes:** Use TanStack Query's `placeholderData: keepPreviousData` so the table never flickers.
- **Avoid silent failures on optimistic updates:** Always pair a rollback with a clear toast notification.
- **Avoid hiding the SignalR connection state:** Keep the `● Live` / `○ Reconnecting` badge visible in the top bar.
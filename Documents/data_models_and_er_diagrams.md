# Data Models & ER Diagram

## 1. Entity-Relationship Diagram

```mermaid
erDiagram
    Users ||--o{ Users : "AdminId (0..N, RESTRICT)"
    Users ||--o{ PasswordResetOtps : "UserId (0..N, RESTRICT)"
    Users ||--o{ Teams : "AdminId (0..N, RESTRICT)"
    Users ||--o{ Tasks : "AdminId (0..N, RESTRICT)"
    Teams ||--o{ TeamMemberships : "TeamId (0..N, CASCADE)"
    Users ||--o{ TeamMemberships : "UserId (0..N, RESTRICT)"
    Teams ||--o{ Tasks : "TeamId (0..N, RESTRICT)"
    Users ||--o{ Tasks : "AssigneeId (0..N, RESTRICT)"
    Users ||--o{ Tasks : "CreatedById (0..N, RESTRICT)"
    Users ||--o{ Tasks : "DeletedById (0..N, RESTRICT)"
    Users ||--o{ Tasks : "LastStatusChangedById (0..N, RESTRICT)"

    Users {
        uniqueidentifier Id PK "Guid.CreateVersion7()"
        nvarchar Email UK "256, UX_Users_Email"
        nvarchar PasswordHash "512"
        nvarchar Role "32: SuperAdmin | Admin | Standard"
        uniqueidentifier AdminId FK "NULL for SuperAdmin/Admin"
        bit IsActive "Default 1"
        bit MustChangePassword "Default 1 for new/reset users"
        uniqueidentifier SecurityStamp "Rotated on revoke/reset/change"
        datetimeoffset CreatedAt
    }

    PasswordResetOtps {
        uniqueidentifier Id PK "Guid.CreateVersion7()"
        uniqueidentifier UserId FK "Restrict, IX_PasswordResetOtps_UserId_CreatedAt"
        nvarchar OtpHash "512, PBKDF2 hashed 6-digit OTP"
        nvarchar ResetTokenHash "128, NULL, SHA-256 hex of 32-byte token"
        int FailedAttempts "Default 0, invalidated at 5"
        datetimeoffset ExpiresAt "10 min OTP / 5 min reset token"
        datetimeoffset UsedAt "NULL until consumed or invalidated"
        datetimeoffset CreatedAt
    }

    Teams {
        uniqueidentifier Id PK "Guid.CreateVersion7()"
        nvarchar Name "100, UX_Teams_AdminId_Name"
        uniqueidentifier AdminId FK "Owning Admin FK"
        datetimeoffset CreatedAt
    }

    TeamMemberships {
        uniqueidentifier TeamId PK,FK "UX WHERE Role='TeamLead'"
        uniqueidentifier UserId PK,FK
        nvarchar Role "32: Member | TeamLead"
        datetimeoffset JoinedAt
    }

    Tasks {
        uniqueidentifier Id PK "Guid.CreateVersion7()"
        uniqueidentifier AdminId FK "Owning Admin FK"
        uniqueidentifier TeamId FK
        uniqueidentifier AssigneeId FK "NULL allowed"
        uniqueidentifier CreatedById FK
        nvarchar Title "200"
        nvarchar Description "2000, NULL"
        nvarchar Status "32: ToDo | InProgress | Done"
        nvarchar Priority "32: Low | Medium | High"
        datetimeoffset DueDate "NULL"
        datetimeoffset CreatedAt
        datetimeoffset UpdatedAt
        datetimeoffset DeletedAt "NULL = active; non-null = soft deleted"
        uniqueidentifier DeletedById FK "NULL unless soft deleted"
        uniqueidentifier LastStatusChangedById FK "NULL until status changes"
        datetimeoffset LastStatusChangedAt "NULL until status changes"
        nvarchar LastStatusChangedFrom "32, NULL: ToDo | InProgress | Done"
        rowversion RowVersion "Optimistic concurrency"
    }
```

---

## 2. EF Core 10 Entities & String Enum Mapping

All enums are stored as `nvarchar(32)` strings in SQL Server (never integers) via EF Core `.HasConversion<string>().HasMaxLength(32)` so rows are directly readable in SSMS and match the API JSON contract.

```csharp
public enum SystemRole { SuperAdmin, Admin, Standard }
public enum TeamRole { Member, TeamLead }
public enum WorkStatus { ToDo, InProgress, Done }
public enum TaskPriority { Low, Medium, High }

public sealed class User
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Email { get; set; }
    public required string PasswordHash { get; set; }
    public SystemRole Role { get; set; }
    public Guid? AdminId { get; set; } // Null for SuperAdmin & Admin
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; } = true;
    public Guid SecurityStamp { get; set; } = Guid.NewGuid();
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User? Admin { get; set; }
    public ICollection<TeamMembership> Memberships { get; set; } = [];
}

public sealed class PasswordResetOtp
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid UserId { get; set; }
    public required string OtpHash { get; set; }
    public string? ResetTokenHash { get; set; }
    public int FailedAttempts { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User User { get; set; } = null!;
}

public sealed class Team
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string Name { get; set; }
    public Guid AdminId { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    public User Admin { get; set; } = null!;
    public ICollection<TeamMembership> Memberships { get; set; } = [];
    public ICollection<TaskItem> Tasks { get; set; } = [];
}

public sealed class TeamMembership
{
    public Guid TeamId { get; set; }
    public Guid UserId { get; set; }
    public TeamRole Role { get; set; }
    public DateTimeOffset JoinedAt { get; init; } = DateTimeOffset.UtcNow;

    public Team Team { get; set; } = null!;
    public User User { get; set; } = null!;
}

public sealed class TaskItem
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public Guid AdminId { get; set; } // Owning Admin FK for Named Query Filter
    public Guid TeamId { get; set; }
    public Guid? AssigneeId { get; set; }
    public Guid CreatedById { get; set; }
    public required string Title { get; set; }
    public string? Description { get; set; }
    public WorkStatus Status { get; set; } = WorkStatus.ToDo;
    public TaskPriority Priority { get; set; } = TaskPriority.Medium;
    public DateTimeOffset? DueDate { get; set; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeletedAt { get; set; }
    public Guid? DeletedById { get; set; }
    public Guid? LastStatusChangedById { get; set; }
    public DateTimeOffset? LastStatusChangedAt { get; set; }
    public WorkStatus? LastStatusChangedFrom { get; set; }
    public byte[] RowVersion { get; set; } = [];

    public User Admin { get; set; } = null!;
    public Team Team { get; set; } = null!;
    public User? Assignee { get; set; }
    public User CreatedBy { get; set; } = null!;
    public User? DeletedBy { get; set; }
    public User? LastStatusChangedBy { get; set; }
}
```

### Fluent API Enum Configuration (`AppDbContext.OnModelCreating`)
```csharp
b.Entity<User>().Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
b.Entity<TeamMembership>().Property(x => x.Role).HasConversion<string>().HasMaxLength(32);
b.Entity<TaskItem>().Property(x => x.Status).HasConversion<string>().HasMaxLength(32);
b.Entity<TaskItem>().Property(x => x.Priority).HasConversion<string>().HasMaxLength(32);
b.Entity<TaskItem>().Property(x => x.LastStatusChangedFrom).HasConversion<string>().HasMaxLength(32);
```

---

## 3. EF Core 10 Named Query Filters & Lifecycle Transactions
To prevent cross-Admin data leaks (including when querying Trash), `Team` and `TaskItem` use EF Core 10 Named Query Filters driven by `ICurrentUser` (`UserId`, `AdminId`, `Role`, `IsAuthenticated`). `User` and `TeamMembership` intentionally have **no** `"Admin"` filter so assignee joins for `Admin`-assigned or historical deactivated-user tasks and auth/stamp lookups never return `null` — handlers in Phases 2–4 MUST explicitly scope `Users` and `TeamMemberships` queries.

- `"Admin"` (on `Team` and `TaskItem`):
  ```csharp
  x => _currentUser.IsAuthenticated &&
       (_currentUser.Role == SystemRole.SuperAdmin ||
        (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId))
  ```
  *(fail-closed: unauthenticated callers get 0 rows rather than bypassing via role or matching `null == null`)*
- `"SoftDelete"` (on `TaskItem`): `x => x.DeletedAt == null`

*(Note: For `SystemRole.Admin`, `CurrentUser.AdminId` resolves to `user.Id` because `Users.AdminId` is `null` in SQL Server.)*

**Key Data Lifecycle Transactions:**
- **Trash & Restore:** Call `.IgnoreQueryFilters(["SoftDelete"])` so `"Admin"` isolation stays active.
- **Team Member Removal (`DELETE /teams/{teamId}/members/{userId}`):** Inside one transaction, delete the `TeamMembership` row and set `AssigneeId = null` on all open (`Status != Done`, `DeletedAt == null`) tasks in `{teamId}` where `AssigneeId == userId` (preserving `Done` history).
- **Orphaned Team Reassignment:** Inside one transaction, update `Teams.AdminId`, update `Tasks.AdminId` across **both active and soft-deleted Tasks** (`.IgnoreQueryFilters(["SoftDelete"])`), delete **all** `TeamMemberships` for that Team (preventing cross-Admin user leaks), and set `AssigneeId = null` on **all** open (`Status != Done`) tasks (preserving `Done` history).
- **User Deactivation (`Member` & `TeamLead`):**
  - For `Standard` users (`Member` / `TeamLead`): Inside one transaction, unassign open tasks (`Status != Done`, `DeletedAt == null`), preserve `Done` tasks, and delete **all** `TeamMemberships` rows for that user so rosters stay clean and the `0..1` lead slot is freed immediately.
  - **SuperAdmin:** Single account enforced by `UX_Users_SingleSuperAdmin`; cannot be deactivated.

---

## 4. SQL Server Indexes Reference

```sql
-- Unique login lookup
CREATE UNIQUE INDEX UX_Users_Email
    ON Users (Email);

-- DB-enforced rule: single SuperAdmin account (index-only migration; pre-check COUNT(*) <= 1 across active+inactive rows)
CREATE UNIQUE INDEX UX_Users_SingleSuperAdmin
    ON Users ([Role])
    WHERE [Role] = 'SuperAdmin';

-- Admin user management list
CREATE INDEX IX_Users_AdminId_IsActive
    ON Users (AdminId, IsActive);

-- Unique team names within each Admin scope
CREATE UNIQUE INDEX UX_Teams_AdminId_Name
    ON Teams (AdminId, Name);

-- DB-enforced rule: 0 or 1 TeamLead per Team
CREATE UNIQUE INDEX UX_TeamMemberships_OneLeadPerTeam
    ON TeamMemberships (TeamId)
    WHERE [Role] = 'TeamLead';

-- Fast SignalR group join on WebSocket connect
CREATE INDEX IX_TeamMemberships_UserId
    ON TeamMemberships (UserId)
    INCLUDE ([Role]);

-- Covering index for active TanStack Table filtering & sorting
CREATE INDEX IX_Tasks_Team_Status_DueDate
    ON Tasks (AdminId, TeamId, [Status], DueDate)
    INCLUDE (Title, Priority, AssigneeId, RowVersion)
    WHERE DeletedAt IS NULL;

-- Filtered index for active Member assigned-task queries
CREATE INDEX IX_Tasks_Assignee_Status
    ON Tasks (AdminId, AssigneeId, [Status])
    WHERE AssigneeId IS NOT NULL AND DeletedAt IS NULL;

-- Brevo Email OTP cooldown and latest-OTP lookup
CREATE INDEX IX_PasswordResetOtps_UserId_CreatedAt
    ON PasswordResetOtps (UserId, CreatedAt);

-- Filtered FK index for last status change attribution
CREATE INDEX IX_Tasks_LastStatusChangedById
    ON Tasks (LastStatusChangedById)
    WHERE [LastStatusChangedById] IS NOT NULL;
```

---

## 5. What to Avoid During Development
- **Avoid storing enums as integers in SQL Server:** Always configure `.HasConversion<string>().HasMaxLength(32)` so SSMS queries and filtered indexes use readable strings (`'TeamLead'`, `'InProgress'`).
- **Avoid `Guid.NewGuid()` for SQL Server PKs:** Always use `Guid.CreateVersion7()` (.NET 9+/10) to prevent clustered-index fragmentation.
- **Avoid `DeleteBehavior.Cascade` on multiple FK paths:** Keep `Restrict` everywhere except `Team -> TeamMemberships`.
- **Avoid calling `.IgnoreQueryFilters()` without `["SoftDelete"]` on Trash queries:** Disabling all filters exposes other Admins' deleted tasks.
- **Avoid leaving stale `AssigneeId` or `TeamMemberships` rows:** Clear them atomically in one transaction on Team transfer, Member removal, and User deactivation.
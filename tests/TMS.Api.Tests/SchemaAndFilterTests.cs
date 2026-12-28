using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class SchemaAndFilterTests : IAsyncLifetime
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    public async Task InitializeAsync()
    {
        var superAdmin = new FakeCurrentUser
        {
            IsAuthenticated = true,
            Role = SystemRole.SuperAdmin,
            UserId = Guid.CreateVersion7()
        };

        await using AppDbContext db = CreateContext(superAdmin);
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync()
    {
        return Task.CompletedTask;
    }

    private static AppDbContext CreateContext(FakeCurrentUser currentUser)
    {
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseSqlServer(TestConnectionString);
        return new AppDbContext(optionsBuilder.Options, currentUser);
    }

    [Fact]
    public async Task Schema_EnumColumns_AreNvarchar32()
    {
        var user = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(user);

        List<ColumnInfo> columns = await db.Database.SqlQueryRaw<ColumnInfo>(
            """
            SELECT TABLE_NAME AS TableName, COLUMN_NAME AS ColumnName, DATA_TYPE AS DataType, CHARACTER_MAXIMUM_LENGTH AS MaxLength
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE (TABLE_NAME = 'Users' AND COLUMN_NAME = 'Role')
               OR (TABLE_NAME = 'TeamMemberships' AND COLUMN_NAME = 'Role')
               OR (TABLE_NAME = 'Tasks' AND COLUMN_NAME IN ('Status', 'Priority', 'LastStatusChangedFrom'))
            """).ToListAsync();

        Assert.Equal(5, columns.Count);
        foreach (ColumnInfo column in columns)
        {
            Assert.Equal("nvarchar", column.DataType);
            Assert.Equal(32, column.MaxLength);
        }

        string nullable = await db.Database.SqlQueryRaw<string>(
            """
            SELECT IS_NULLABLE AS Value
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE TABLE_NAME = 'Tasks' AND COLUMN_NAME = 'LastStatusChangedFrom'
            """).SingleAsync();
        Assert.Equal("YES", nullable);
    }

    [Fact]
    public async Task Schema_TextColumnMaxLengths_MatchContract()
    {
        var user = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(user);

        List<ColumnInfo> columns = await db.Database.SqlQueryRaw<ColumnInfo>(
            """
            SELECT TABLE_NAME AS TableName, COLUMN_NAME AS ColumnName, DATA_TYPE AS DataType, CHARACTER_MAXIMUM_LENGTH AS MaxLength
            FROM INFORMATION_SCHEMA.COLUMNS
            WHERE (TABLE_NAME = 'Users' AND COLUMN_NAME IN ('Email', 'PasswordHash'))
               OR (TABLE_NAME = 'Teams' AND COLUMN_NAME = 'Name')
               OR (TABLE_NAME = 'Tasks' AND COLUMN_NAME IN ('Title', 'Description'))
            """).ToListAsync();

        Dictionary<string, int?> expected = new Dictionary<string, int?>
        {
            ["Users.Email"] = 256,
            ["Users.PasswordHash"] = 512,
            ["Teams.Name"] = 100,
            ["Tasks.Title"] = 200,
            ["Tasks.Description"] = 2000
        };

        Assert.Equal(expected.Count, columns.Count);
        foreach (ColumnInfo column in columns)
        {
            string key = $"{column.TableName}.{column.ColumnName}";
            Assert.Equal(expected[key], column.MaxLength);
        }
    }

    [Fact]
    public async Task Schema_ForeignKeyDeleteRules_HaveTenRestrictAndOneCascade()
    {
        var user = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(user);

        List<FkInfo> foreignKeys = await db.Database.SqlQueryRaw<FkInfo>(
            """
            SELECT
                t.name AS TableName,
                c.name AS ColumnName,
                fk.delete_referential_action_desc AS DeleteAction
            FROM sys.foreign_keys fk
            JOIN sys.foreign_key_columns fkc ON fk.object_id = fkc.constraint_object_id
            JOIN sys.tables t ON fkc.parent_object_id = t.object_id
            JOIN sys.columns c ON fkc.parent_object_id = c.object_id AND fkc.parent_column_id = c.column_id
            WHERE t.name IN ('Users', 'Teams', 'TeamMemberships', 'Tasks')
            """).ToListAsync();

        Assert.Equal(11, foreignKeys.Count);
        int cascadeCount = foreignKeys.Count(fk => fk.DeleteAction == "CASCADE");
        int restrictCount = foreignKeys.Count(fk => fk.DeleteAction == "NO_ACTION");
        Assert.Equal(1, cascadeCount);
        Assert.Equal(10, restrictCount);

        FkInfo teamMembershipTeamFk = Assert.Single(
            foreignKeys,
            fk => fk.TableName == "TeamMemberships" && fk.ColumnName == "TeamId");
        Assert.Equal("CASCADE", teamMembershipTeamFk.DeleteAction);
    }

    [Fact]
    public async Task Schema_Indexes_AllNineDocumentedIndexesExist()
    {
        var user = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(user);

        List<string> indexNames = await db.Database.SqlQueryRaw<string>(
            """
            SELECT i.name AS Value
            FROM sys.indexes i
            JOIN sys.tables t ON i.object_id = t.object_id
            WHERE t.name IN ('Users', 'Teams', 'TeamMemberships', 'Tasks')
              AND i.is_primary_key = 0
              AND i.name IS NOT NULL
            """).ToListAsync();

        string[] expectedIndexes =
        [
            "UX_Users_Email",
            "UX_Users_SingleSuperAdmin",
            "IX_Users_AdminId_IsActive",
            "UX_Teams_AdminId_Name",
            "UX_TeamMemberships_OneLeadPerTeam",
            "IX_TeamMemberships_UserId",
            "IX_Tasks_Team_Status_DueDate",
            "IX_Tasks_Assignee_Status",
            "IX_Tasks_LastStatusChangedById"
        ];

        foreach (string expectedIndex in expectedIndexes)
        {
            Assert.Contains(expectedIndex, indexNames);
        }

        bool isFiltered = await db.Database.SqlQueryRaw<bool>(
            """
            SELECT i.has_filter AS Value
            FROM sys.indexes i
            JOIN sys.tables t ON i.object_id = t.object_id
            WHERE t.name = 'Tasks' AND i.name = 'IX_Tasks_LastStatusChangedById'
            """).SingleAsync();
        Assert.True(isFiltered);

        IndexFlags singleSuperAdminFlags = await db.Database.SqlQueryRaw<IndexFlags>(
            """
            SELECT i.is_unique AS IsUnique, i.has_filter AS HasFilter
            FROM sys.indexes i
            JOIN sys.tables t ON i.object_id = t.object_id
            WHERE t.name = 'Users' AND i.name = 'UX_Users_SingleSuperAdmin'
            """).SingleAsync();
        Assert.True(singleSuperAdminFlags.IsUnique);
        Assert.True(singleSuperAdminFlags.HasFilter);

        IndexFlags teamNameFlags = await db.Database.SqlQueryRaw<IndexFlags>(
            """
            SELECT i.is_unique AS IsUnique, i.has_filter AS HasFilter
            FROM sys.indexes i
            JOIN sys.tables t ON i.object_id = t.object_id
            WHERE t.name = 'Teams' AND i.name = 'UX_Teams_AdminId_Name'
            """).SingleAsync();
        Assert.True(teamNameFlags.IsUnique);
        Assert.True(teamNameFlags.HasFilter);
    }

    [Fact]
    public async Task User_SecondSuperAdmin_ThrowsDbUpdateException()
    {
        var superAdmin = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(superAdmin);

        User first = NewUser("sa1@tms.test", SystemRole.SuperAdmin, null);
        db.Users.Add(first);
        await db.SaveChangesAsync();

        User second = NewUser("sa2@tms.test", SystemRole.SuperAdmin, null);
        db.Users.Add(second);
        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task TeamMembership_SecondTeamLeadInSameTeam_ThrowsDbUpdateException()
    {
        var superAdmin = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        await using AppDbContext db = CreateContext(superAdmin);

        User admin = NewUser("leadtest-admin@tms.test", SystemRole.Admin, null);
        User userOne = NewUser("leadtest-u1@tms.test", SystemRole.Standard, admin.Id);
        User userTwo = NewUser("leadtest-u2@tms.test", SystemRole.Standard, admin.Id);
        var team = new Team { Name = "LeadTestTeam", AdminId = admin.Id };

        db.Users.AddRange(admin, userOne, userTwo);
        db.Teams.Add(team);
        await db.SaveChangesAsync();

        db.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = userOne.Id, Role = TeamRole.TeamLead });
        await db.SaveChangesAsync();

        db.TeamMemberships.Add(new TeamMembership { TeamId = team.Id, UserId = userTwo.Id, Role = TeamRole.TeamLead });
        await Assert.ThrowsAsync<DbUpdateException>(async () =>
        {
            await db.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task TaskItem_GuidV7AndRowVersionConcurrency_EnforcedBySqlServer()
    {
        var superAdmin = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        Guid taskId;

        await using (AppDbContext seedDb = CreateContext(superAdmin))
        {
            User admin = NewUser("rv-admin@tms.test", SystemRole.Admin, null);
            var team = new Team { Name = "RvTeam", AdminId = admin.Id };
            var task = new TaskItem
            {
                AdminId = admin.Id,
                TeamId = team.Id,
                CreatedById = admin.Id,
                Title = "Original title"
            };
            taskId = task.Id;
            Assert.Equal(7, taskId.Version);

            seedDb.Users.Add(admin);
            seedDb.Teams.Add(team);
            seedDb.Tasks.Add(task);
            await seedDb.SaveChangesAsync();
        }

        await using AppDbContext dbOne = CreateContext(superAdmin);
        await using AppDbContext dbTwo = CreateContext(superAdmin);

        TaskItem firstCopy = await dbOne.Tasks.SingleAsync(t => t.Id == taskId);
        TaskItem secondCopy = await dbTwo.Tasks.SingleAsync(t => t.Id == taskId);

        Assert.Equal(taskId, firstCopy.Id);
        Assert.NotEmpty(firstCopy.RowVersion);

        firstCopy.Title = "Updated by first";
        await dbOne.SaveChangesAsync();

        secondCopy.Title = "Updated by second";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () =>
        {
            await dbTwo.SaveChangesAsync();
        });
    }

    [Fact]
    public async Task NamedQueryFilters_IsolateAdminSilosUnauthenticatedAndSoftDelete()
    {
        var superAdmin = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        User adminA = NewUser("silo-a@tms.test", SystemRole.Admin, null);
        User adminB = NewUser("silo-b@tms.test", SystemRole.Admin, null);
        var teamA = new Team { Name = "Team A", AdminId = adminA.Id };
        var teamB = new Team { Name = "Team B", AdminId = adminB.Id };
        var activeTaskA = new TaskItem
        {
            AdminId = adminA.Id,
            TeamId = teamA.Id,
            CreatedById = adminA.Id,
            Title = "Active A"
        };
        var deletedTaskA = new TaskItem
        {
            AdminId = adminA.Id,
            TeamId = teamA.Id,
            CreatedById = adminA.Id,
            Title = "Deleted A",
            DeletedAt = DateTimeOffset.UtcNow,
            DeletedById = adminA.Id
        };
        var deletedTaskB = new TaskItem
        {
            AdminId = adminB.Id,
            TeamId = teamB.Id,
            CreatedById = adminB.Id,
            Title = "Deleted B",
            DeletedAt = DateTimeOffset.UtcNow,
            DeletedById = adminB.Id
        };

        await using (AppDbContext seedDb = CreateContext(superAdmin))
        {
            seedDb.Users.AddRange(adminA, adminB);
            seedDb.Teams.AddRange(teamA, teamB);
            seedDb.Tasks.AddRange(activeTaskA, deletedTaskA, deletedTaskB);
            await seedDb.SaveChangesAsync();
        }

        // Unauthenticated caller gets 0 rows (fail-closed), even when ignoring SoftDelete
        var unauthenticated = new FakeCurrentUser { IsAuthenticated = false, AdminId = null, Role = null };
        await using (AppDbContext unauthDb = CreateContext(unauthenticated))
        {
            Assert.Empty(await unauthDb.Teams.ToListAsync());
            Assert.Empty(await unauthDb.Tasks.ToListAsync());
            Assert.Empty(await unauthDb.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).ToListAsync());
        }

        // Authenticated Standard user with missing AdminId gets 0 rows (fail-closed)
        var missingAdminId = new FakeCurrentUser { IsAuthenticated = true, UserId = Guid.CreateVersion7(), AdminId = null, Role = SystemRole.Standard };
        await using (AppDbContext missingAdminDb = CreateContext(missingAdminId))
        {
            Assert.Empty(await missingAdminDb.Teams.ToListAsync());
            Assert.Empty(await missingAdminDb.Tasks.ToListAsync());
        }

        // SuperAdmin sees both active silos, and Team.SoftDeleteFilter hides soft-deleted teams
        var deletedTeamA = new Team
        {
            Name = "Deleted Team A",
            AdminId = adminA.Id,
            DeletedAt = DateTimeOffset.UtcNow,
            DeletedById = superAdmin.UserId
        };
        await using (AppDbContext seedDeletedTeamDb = CreateContext(superAdmin))
        {
            seedDeletedTeamDb.Teams.Add(deletedTeamA);
            await seedDeletedTeamDb.SaveChangesAsync();
        }

        await using (AppDbContext superAdminDb = CreateContext(superAdmin))
        {
            Assert.Equal(2, await superAdminDb.Teams.CountAsync());
            Assert.Equal(3, await superAdminDb.Teams.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).CountAsync());
        }

        // Two separate AppDbContext instances isolate Admin A vs Admin B
        var currentAdminA = new FakeCurrentUser
        {
            IsAuthenticated = true,
            UserId = adminA.Id,
            AdminId = adminA.Id,
            Role = SystemRole.Admin
        };
        var currentAdminB = new FakeCurrentUser
        {
            IsAuthenticated = true,
            UserId = adminB.Id,
            AdminId = adminB.Id,
            Role = SystemRole.Admin
        };

        await using (AppDbContext dbA = CreateContext(currentAdminA))
        {
            List<Team> teamsA = await dbA.Teams.ToListAsync();
            List<TaskItem> tasksA = await dbA.Tasks.ToListAsync();
            List<TaskItem> trashA = await dbA.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).ToListAsync();

            Assert.Single(teamsA, t => t.Id == teamA.Id);
            Assert.Single(tasksA, t => t.Id == activeTaskA.Id);
            Assert.Equal(2, trashA.Count);
            Assert.DoesNotContain(trashA, t => t.AdminId == adminB.Id);
        }

        await using (AppDbContext dbB = CreateContext(currentAdminB))
        {
            List<Team> teamsB = await dbB.Teams.ToListAsync();
            List<TaskItem> tasksB = await dbB.Tasks.ToListAsync();
            List<TaskItem> trashB = await dbB.Tasks.IgnoreQueryFilters([AppDbContext.SoftDeleteFilter]).ToListAsync();

            Assert.Single(teamsB, t => t.Id == teamB.Id);
            Assert.Empty(tasksB);
            Assert.Single(trashB, t => t.Id == deletedTaskB.Id);
        }
    }

    private static User NewUser(string email, SystemRole role, Guid? adminId)
    {
        return new User
        {
            Email = email,
            PasswordHash = "hash",
            Role = role,
            AdminId = adminId
        };
    }

    private sealed class ColumnInfo
    {
        public string TableName { get; set; } = string.Empty;
        public string ColumnName { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public int? MaxLength { get; set; }
    }

    private sealed class FkInfo
    {
        public string TableName { get; set; } = string.Empty;
        public string ColumnName { get; set; } = string.Empty;
        public string DeleteAction { get; set; } = string.Empty;
    }

    private sealed class IndexFlags
    {
        public bool IsUnique { get; set; }
        public bool HasFilter { get; set; }
    }
}

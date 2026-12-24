using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Data;

public sealed class AppDbContext : DbContext
{
    public const string AdminFilter = "Admin";
    public const string SoftDeleteFilter = "SoftDelete";

    private readonly ICurrentUser _currentUser;

    public AppDbContext(DbContextOptions<AppDbContext> options, ICurrentUser currentUser)
        : base(options)
    {
        _currentUser = currentUser;
    }

    public DbSet<User> Users
    {
        get { return Set<User>(); }
    }

    public DbSet<Team> Teams
    {
        get { return Set<Team>(); }
    }

    public DbSet<TeamMembership> TeamMemberships
    {
        get { return Set<TeamMembership>(); }
    }

    public DbSet<TaskItem> Tasks
    {
        get { return Set<TaskItem>(); }
    }

    public DbSet<PasswordResetOtp> PasswordResetOtps
    {
        get { return Set<PasswordResetOtp>(); }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        ConfigureUser(modelBuilder);
        ConfigureTeam(modelBuilder);
        ConfigureTeamMembership(modelBuilder);
        ConfigureTaskItem(modelBuilder);
        ConfigurePasswordResetOtp(modelBuilder);
    }

    private void ConfigureUser(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Email).HasMaxLength(256).IsRequired();
            entity.Property(x => x.PasswordHash).HasMaxLength(512).IsRequired();
            entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();

            entity.HasOne(x => x.Admin)
                .WithMany()
                .HasForeignKey(x => x.AdminId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => x.Email)
                .IsUnique()
                .HasDatabaseName("UX_Users_Email");

            entity.HasIndex(x => x.Role)
                .IsUnique()
                .HasFilter("[Role] = 'SuperAdmin'")
                .HasDatabaseName("UX_Users_SingleSuperAdmin");

            entity.HasIndex(x => new { x.AdminId, x.IsActive })
                .HasDatabaseName("IX_Users_AdminId_IsActive");
        });
    }

    private void ConfigureTeam(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Team>(entity =>
        {
            entity.ToTable("Teams");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Name).HasMaxLength(100).IsRequired();

            entity.HasOne(x => x.Admin)
                .WithMany()
                .HasForeignKey(x => x.AdminId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.DeletedBy)
                .WithMany()
                .HasForeignKey(x => x.DeletedById)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => new { x.AdminId, x.Name })
                .IsUnique()
                .HasFilter("[DeletedAt] IS NULL")
                .HasDatabaseName("UX_Teams_AdminId_Name");

            // Fail-closed: unauthenticated callers get 0 rows
            entity.HasQueryFilter(
                AdminFilter,
                x => _currentUser.IsAuthenticated &&
                     (_currentUser.Role == SystemRole.SuperAdmin ||
                      (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId)));

            // Team Trash & Restore call .IgnoreQueryFilters(["SoftDelete"]) so Admin filter stays active
            entity.HasQueryFilter(
                SoftDeleteFilter,
                x => x.DeletedAt == null);
        });
    }

    private void ConfigureTeamMembership(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TeamMembership>(entity =>
        {
            entity.ToTable("TeamMemberships");
            entity.HasKey(x => new { x.TeamId, x.UserId });
            entity.Property(x => x.Role).HasConversion<string>().HasMaxLength(32).IsRequired();

            entity.HasOne(x => x.Team)
                .WithMany(t => t.Memberships)
                .HasForeignKey(x => x.TeamId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(x => x.User)
                .WithMany(u => u.Memberships)
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => x.TeamId)
                .IsUnique()
                .HasFilter("[Role] = 'TeamLead'")
                .HasDatabaseName("UX_TeamMemberships_OneLeadPerTeam");

            entity.HasIndex(x => x.UserId)
                .IncludeProperties(x => x.Role)
                .HasDatabaseName("IX_TeamMemberships_UserId");
        });
    }

    private void ConfigureTaskItem(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TaskItem>(entity =>
        {
            entity.ToTable("Tasks");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.Title).HasMaxLength(200).IsRequired();
            entity.Property(x => x.Description).HasMaxLength(2000);
            entity.Property(x => x.Status).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.Priority).HasConversion<string>().HasMaxLength(32).IsRequired();
            entity.Property(x => x.LastStatusChangedFrom).HasConversion<string>().HasMaxLength(32);
            entity.Property(x => x.RowVersion).IsRowVersion();

            entity.HasOne(x => x.Admin)
                .WithMany()
                .HasForeignKey(x => x.AdminId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Team)
                .WithMany(t => t.Tasks)
                .HasForeignKey(x => x.TeamId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.Assignee)
                .WithMany()
                .HasForeignKey(x => x.AssigneeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.CreatedBy)
                .WithMany()
                .HasForeignKey(x => x.CreatedById)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.DeletedBy)
                .WithMany()
                .HasForeignKey(x => x.DeletedById)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(x => x.LastStatusChangedBy)
                .WithMany()
                .HasForeignKey(x => x.LastStatusChangedById)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => x.LastStatusChangedById)
                .HasFilter("[LastStatusChangedById] IS NOT NULL")
                .HasDatabaseName("IX_Tasks_LastStatusChangedById");

            entity.HasIndex(x => new { x.AdminId, x.TeamId, x.Status, x.DueDate })
                .IncludeProperties(x => new { x.Title, x.Priority, x.AssigneeId, x.RowVersion })
                .HasFilter("[DeletedAt] IS NULL")
                .HasDatabaseName("IX_Tasks_Team_Status_DueDate");

            entity.HasIndex(x => new { x.AdminId, x.AssigneeId, x.Status })
                .HasFilter("[AssigneeId] IS NOT NULL AND [DeletedAt] IS NULL")
                .HasDatabaseName("IX_Tasks_Assignee_Status");

            // Fail-closed: unauthenticated callers get 0 rows
            entity.HasQueryFilter(
                AdminFilter,
                x => _currentUser.IsAuthenticated &&
                     (_currentUser.Role == SystemRole.SuperAdmin ||
                      (_currentUser.AdminId != null && x.AdminId == _currentUser.AdminId)));

            // Trash & Restore call .IgnoreQueryFilters(["SoftDelete"]) so Admin filter stays active
            entity.HasQueryFilter(
                SoftDeleteFilter,
                x => x.DeletedAt == null);
        });
    }

    private void ConfigurePasswordResetOtp(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PasswordResetOtp>(entity =>
        {
            entity.ToTable("PasswordResetOtps");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Id).ValueGeneratedNever();
            entity.Property(x => x.OtpHash).HasMaxLength(512).IsRequired();
            entity.Property(x => x.ResetTokenHash).HasMaxLength(128);
            entity.Property(x => x.FailedAttempts).HasDefaultValue(0);

            entity.HasOne(x => x.User)
                .WithMany()
                .HasForeignKey(x => x.UserId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasIndex(x => new { x.UserId, x.CreatedAt })
                .IsDescending(false, true)
                .HasDatabaseName("IX_PasswordResetOtps_UserId_CreatedAt");

            entity.HasIndex(x => x.UserId)
                .IsUnique()
                .HasFilter("[UsedAt] IS NULL")
                .HasDatabaseName("UX_PasswordResetOtps_OneActivePerUser");
        });
    }
}

using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Common.Data;

public static class SuperAdminSeeder
{
    public static async Task SeedAsync(
        AppDbContext db,
        IConfiguration configuration,
        ILogger logger,
        CancellationToken ct = default)
    {
        string? rawEmail = configuration["Seed:SuperAdminEmail"];
        string? password = configuration["Seed:SuperAdminPassword"];

        if (string.IsNullOrWhiteSpace(rawEmail) || string.IsNullOrWhiteSpace(password))
        {
            logger.LogWarning("SuperAdmin seed skipped because Seed:SuperAdminEmail or Seed:SuperAdminPassword is not configured");
            return;
        }

        // Users table intentionally has no "Admin" query filter
        bool exists = await db.Users.AnyAsync(u => u.Role == SystemRole.SuperAdmin, ct);
        if (exists)
        {
            return;
        }

        if (!PasswordRules.IsValid(password))
        {
            logger.LogError("SuperAdmin seed password does not meet password requirements");
            throw new InvalidOperationException("Seed:SuperAdminPassword must meet password complexity requirements.");
        }

        string normalizedEmail = rawEmail.Trim().ToLowerInvariant();
        var hasher = new PasswordHasher<User>();
        var superAdmin = new User
        {
            Email = normalizedEmail,
            PasswordHash = string.Empty,
            Role = SystemRole.SuperAdmin,
            AdminId = null,
            IsActive = true,
            MustChangePassword = true,
            SecurityStamp = Guid.NewGuid()
        };
        superAdmin.PasswordHash = hasher.HashPassword(superAdmin, password);

        db.Users.Add(superAdmin);
        await db.SaveChangesAsync(ct);

        logger.LogInformation("Seeded initial SuperAdmin account {UserId}", superAdmin.Id);
    }
}

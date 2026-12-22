using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class CurrentUserAndSeederTests
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    [Fact]
    public void CurrentUser_UnauthenticatedOrNullContext_ReturnsNullAndFalse()
    {
        var nullContextAccessor = new HttpContextAccessor { HttpContext = null };
        var nullCurrent = new CurrentUser(nullContextAccessor);

        Assert.False(nullCurrent.IsAuthenticated);
        Assert.Null(nullCurrent.UserId);
        Assert.Null(nullCurrent.AdminId);
        Assert.Null(nullCurrent.Role);

        var anonAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
        var anonCurrent = new CurrentUser(anonAccessor);
        Assert.False(anonCurrent.IsAuthenticated);
        Assert.Null(anonCurrent.AdminId);
    }

    [Fact]
    public void CurrentUser_AdminAndStandardAndInvalidRoles_ResolveCorrectly()
    {
        Guid adminId = Guid.CreateVersion7();
        Guid standardId = Guid.CreateVersion7();

        CurrentUser admin = BuildCurrentUser(
            new Claim(ClaimTypes.NameIdentifier, adminId.ToString()),
            new Claim(ClaimTypes.Role, "Admin"));

        Assert.True(admin.IsAuthenticated);
        Assert.Equal(adminId, admin.UserId);
        Assert.Equal(adminId, admin.AdminId);
        Assert.Equal(SystemRole.Admin, admin.Role);

        CurrentUser standard = BuildCurrentUser(
            new Claim(ClaimTypes.NameIdentifier, standardId.ToString()),
            new Claim(ClaimTypes.Role, "Standard"),
            new Claim("admin_id", adminId.ToString()));

        Assert.Equal(adminId, standard.AdminId);

        CurrentUser missingAdminClaim = BuildCurrentUser(
            new Claim(ClaimTypes.NameIdentifier, standardId.ToString()),
            new Claim(ClaimTypes.Role, "Standard"));

        Assert.Null(missingAdminClaim.AdminId);

        CurrentUser numericRoleClaim = BuildCurrentUser(
            new Claim(ClaimTypes.NameIdentifier, standardId.ToString()),
            new Claim(ClaimTypes.Role, "0"));

        Assert.Null(numericRoleClaim.Role);
        Assert.Null(numericRoleClaim.AdminId);

        CurrentUser lowercaseRoleClaim = BuildCurrentUser(
            new Claim(ClaimTypes.NameIdentifier, standardId.ToString()),
            new Claim(ClaimTypes.Role, "admin"));

        Assert.Null(lowercaseRoleClaim.Role);
        Assert.Null(lowercaseRoleClaim.AdminId);
    }

    [Fact]
    public async Task SuperAdminSeeder_SkipsWhenUnconfiguredAndSeedsIdempotentlyWhenConfigured()
    {
        var fakeUser = new FakeCurrentUser { IsAuthenticated = true, Role = SystemRole.SuperAdmin };
        var optionsBuilder = new DbContextOptionsBuilder<AppDbContext>();
        optionsBuilder.UseSqlServer(TestConnectionString);

        await using var db = new AppDbContext(optionsBuilder.Options, fakeUser);
        await db.Database.EnsureDeletedAsync();
        await db.Database.MigrateAsync();

        IConfiguration emptyConfig = new ConfigurationBuilder().Build();
        await SuperAdminSeeder.SeedAsync(db, emptyConfig, NullLogger.Instance);
        Assert.Equal(0, await db.Users.CountAsync());

        IConfiguration validConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:SuperAdminEmail"] = "  Root@TMS.Local ",
                ["Seed:SuperAdminPassword"] = "TempSeedPass!123"
            })
            .Build();

        await SuperAdminSeeder.SeedAsync(db, validConfig, NullLogger.Instance);
        await SuperAdminSeeder.SeedAsync(db, validConfig, NullLogger.Instance);

        User seeded = await db.Users.SingleAsync();
        Assert.Equal("root@tms.local", seeded.Email);
        Assert.Equal(SystemRole.SuperAdmin, seeded.Role);
        Assert.True(seeded.MustChangePassword);
        Assert.Null(seeded.AdminId);

        var hasher = new PasswordHasher<User>();
        PasswordVerificationResult verify = hasher.VerifyHashedPassword(seeded, seeded.PasswordHash, "TempSeedPass!123");
        Assert.Equal(PasswordVerificationResult.Success, verify);
    }

    private static CurrentUser BuildCurrentUser(params Claim[] claims)
    {
        var identity = new ClaimsIdentity(claims, "TestAuth");
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(identity)
        };
        return new CurrentUser(new HttpContextAccessor { HttpContext = context });
    }
}

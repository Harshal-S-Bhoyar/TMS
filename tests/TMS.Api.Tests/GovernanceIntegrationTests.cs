using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TMS.Api.Common.Auth;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.DTOs.Auth;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Teams;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class GovernanceIntegrationTests : IAsyncLifetime
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    private const string AllowedOrigin = "https://localhost:5173";

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly FakeEmailSender _fakeEmailSender = new FakeEmailSender();
    private WebApplicationFactory<Program> _factory = null!;
    private int _ipCounter = 200;

    public async Task InitializeAsync()
    {
        _fakeEmailSender.Clear();

        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", TestConnectionString);
            builder.UseSetting("Cors:AllowedOrigin", AllowedOrigin);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IEmailSender>();
                services.AddSingleton<IEmailSender>(_fakeEmailSender);
                services.AddSingleton<IStartupFilter, TestClientIpStartupFilter>();
            });
        });

        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        _fakeEmailSender.Clear();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task PoliciesAndEnumBinding_EnforceRolesAndRejectInvalidPayloads()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id);
        Team team = await SeedTeamAsync(admin.Id, $"EnumTeam-{UniqueSuffix()}");

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, admin.Email, "ValidPass1!");

        using HttpClient memberClient = CreateClient();
        string memberCsrf = await LoginAsync(memberClient, member.Email, "ValidPass1!");

        // SuperAdminOnly blocks Admin & Standard
        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.GetAsync("/api/super-admin/admins")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.GetAsync("/api/super-admin/admins")).StatusCode);

        // AdminOrSuperAdmin blocks Standard
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.GetAsync("/api/users")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberClient.GetAsync($"/api/teams/{team.Id}/members")).StatusCode);

        // Numeric enum and empty JSON bodies return 400
        using HttpResponseMessage intRole = await SendRawWithCsrfAsync(
            adminClient, HttpMethod.Put, $"/api/teams/{team.Id}/members/{member.Id}", "{\"role\":1}", adminCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, intRole.StatusCode);

        using HttpResponseMessage strIntRole = await SendRawWithCsrfAsync(
            adminClient, HttpMethod.Put, $"/api/teams/{team.Id}/members/{member.Id}", "{\"role\":\"1\"}", adminCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, strIntRole.StatusCode);

        using HttpResponseMessage emptyRole = await SendRawWithCsrfAsync(
            adminClient, HttpMethod.Put, $"/api/teams/{team.Id}/members/{member.Id}", "{}", adminCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, emptyRole.StatusCode);

        using HttpResponseMessage emptyReassign = await SendRawWithCsrfAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/teams/{team.Id}/reassign", "{}", superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, emptyReassign.StatusCode);

        Assert.NotNull(memberCsrf);
    }

    [Fact]
    public async Task LoginAndMe_ReturnComputedIsTeamLeadAndDefaultRoute()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User lead = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id);
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id);
        Team team = await SeedTeamAsync(admin.Id, $"RouteTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(team.Id, lead.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(team.Id, member.Id, TeamRole.Member);

        await AssertLoginAndMeRouteAsync(superAdmin.Email, "ValidPass1!", false, "/super-admin");
        await AssertLoginAndMeRouteAsync(admin.Email, "ValidPass1!", false, "/admin");
        await AssertLoginAndMeRouteAsync(lead.Email, "ValidPass1!", true, "/team-lead");
        await AssertLoginAndMeRouteAsync(member.Email, "ValidPass1!", false, "/member");
    }

    [Fact]
    public async Task SuperAdmin_AdminsEndpoints_ValidateCreateAndListInactive()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);

        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, superAdmin.Email, "ValidPass1!");

        // Weak password -> 400
        using HttpResponseMessage weakResp = await PostWithCsrfAsync(
            client,
            "/api/super-admin/admins",
            new CreateAdminRequest { Email = $"weak-{UniqueSuffix()}@example.com", Password = "weak" },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, weakResp.StatusCode);

        // Valid create -> 201 with normalized email
        string rawEmail = $"  NewAdmin-{UniqueSuffix()}@Example.COM  ";
        string expectedEmail = rawEmail.Trim().ToLowerInvariant();
        using HttpResponseMessage createdResp = await PostWithCsrfAsync(
            client,
            "/api/super-admin/admins",
            new CreateAdminRequest { Email = rawEmail, Password = "ValidPass1!" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, createdResp.StatusCode);
        AdminDto? created = await createdResp.Content.ReadFromJsonAsync<AdminDto>();
        Assert.NotNull(created);
        Assert.Equal(expectedEmail, created.Email);
        Assert.True(created.IsActive);
        Assert.Equal(0, created.TeamCount);
        Assert.Equal(0, created.ActiveUserCount);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            User dbAdmin = await db.Users.AsNoTracking().FirstAsync(u => u.Id == created.Id);
            Assert.Null(dbAdmin.AdminId);
            Assert.True(dbAdmin.MustChangePassword);
            Assert.Equal(SystemRole.Admin, dbAdmin.Role);
        }

        // Duplicate email -> 409
        using HttpResponseMessage dupResp = await PostWithCsrfAsync(
            client,
            "/api/super-admin/admins",
            new CreateAdminRequest { Email = expectedEmail, Password = "ValidPass1!" },
            csrf);
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        // GET lists active and inactive Admins ordered by Email
        using HttpResponseMessage listResp = await client.GetAsync("/api/super-admin/admins");
        Assert.Equal(HttpStatusCode.OK, listResp.StatusCode);
        List<AdminDto>? admins = await listResp.Content.ReadFromJsonAsync<List<AdminDto>>();
        Assert.NotNull(admins);
        Assert.Contains(admins, a => a.Id == created.Id && a.IsActive);
        Assert.Contains(admins, a => a.Id == inactiveAdmin.Id && !a.IsActive);
        List<string> emails = admins.Select(a => a.Email).ToList();
        // Match SQL Server's default CI linguistic collation instead of ASCII/ordinal ordering (e.g. '-' vs letters)
        Assert.Equal(emails.OrderBy(e => e, StringComparer.InvariantCultureIgnoreCase).ToList(), emails);
    }

    [Fact]
    public async Task SuperAdmin_ReassignTeam_TransfersScopeAtomicallyAndHandlesErrors()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);

        string sharedTeamName = $"Alpha-{UniqueSuffix()}";
        Team team = await SeedTeamAsync(adminA.Id, sharedTeamName);
        Team conflictTeam = await SeedTeamAsync(adminB.Id, $"Conflict-{UniqueSuffix()}");
        Team sourceConflictTeam = await SeedTeamAsync(adminA.Id, conflictTeam.Name);
        await SeedMembershipAsync(team.Id, memberA.Id, TeamRole.TeamLead);

        TaskItem openActive = await SeedTaskAsync(adminA.Id, team.Id, memberA.Id, WorkStatus.InProgress, deleted: false);
        TaskItem doneActive = await SeedTaskAsync(adminA.Id, team.Id, memberA.Id, WorkStatus.Done, deleted: false);
        TaskItem openDeleted = await SeedTaskAsync(adminA.Id, team.Id, memberA.Id, WorkStatus.ToDo, deleted: true);
        TaskItem doneDeleted = await SeedTaskAsync(adminA.Id, team.Id, memberA.Id, WorkStatus.Done, deleted: true);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // Missing team -> 404
        using HttpResponseMessage missingResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{Guid.CreateVersion7()}/reassign",
            new ReassignTeamRequest { TargetAdminId = adminB.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.NotFound, missingResp.StatusCode);

        // Guid.Empty -> 400
        using HttpResponseMessage emptyIdResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{team.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = Guid.Empty },
            superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, emptyIdResp.StatusCode);

        // Same Admin -> 400
        using HttpResponseMessage sameResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{team.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = adminA.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, sameResp.StatusCode);

        // Inactive Admin -> 422
        using HttpResponseMessage inactiveResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{team.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = inactiveAdmin.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, inactiveResp.StatusCode);

        // Non-Admin target -> 422
        using HttpResponseMessage nonAdminResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{team.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = memberA.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nonAdminResp.StatusCode);

        // Duplicate team name under target Admin -> 409
        using HttpResponseMessage nameConflictResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{sourceConflictTeam.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = adminB.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.Conflict, nameConflictResp.StatusCode);

        // Valid reassign -> 200
        using HttpResponseMessage okResp = await PostWithCsrfAsync(
            superClient,
            $"/api/super-admin/teams/{team.Id}/reassign",
            new ReassignTeamRequest { TargetAdminId = adminB.Id },
            superCsrf);
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        ReassignTeamResultDto? result = await okResp.Content.ReadFromJsonAsync<ReassignTeamResultDto>();
        Assert.NotNull(result);
        Assert.Equal(team.Id, result.TeamId);
        Assert.Equal(adminB.Id, result.NewAdminId);
        Assert.Equal(4, result.TasksReassigned);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Team movedTeam = await db.Teams.IgnoreQueryFilters().FirstAsync(t => t.Id == team.Id);
            Assert.Equal(adminB.Id, movedTeam.AdminId);
            Assert.Equal(0, await db.TeamMemberships.CountAsync(m => m.TeamId == team.Id));

            List<TaskItem> movedTasks = await db.Tasks
                .IgnoreQueryFilters()
                .Where(t => t.TeamId == team.Id)
                .ToListAsync();
            Assert.All(movedTasks, t => Assert.Equal(adminB.Id, t.AdminId));
            Assert.Null(movedTasks.First(t => t.Id == openActive.Id).AssigneeId);
            Assert.Equal(memberA.Id, movedTasks.First(t => t.Id == doneActive.Id).AssigneeId);
            Assert.Null(movedTasks.First(t => t.Id == openDeleted.Id).AssigneeId);
            Assert.Equal(memberA.Id, movedTasks.First(t => t.Id == doneDeleted.Id).AssigneeId);
        }

        // Old Admin sees 404; new Admin sees team members endpoint 200
        using HttpClient adminAClient = CreateClient();
        await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        Assert.Equal(HttpStatusCode.NotFound, (await adminAClient.GetAsync($"/api/teams/{team.Id}/members")).StatusCode);

        using HttpClient adminBClient = CreateClient();
        await LoginAsync(adminBClient, adminB.Email, "ValidPass1!");
        Assert.Equal(HttpStatusCode.OK, (await adminBClient.GetAsync($"/api/teams/{team.Id}/members")).StatusCode);
    }

    [Fact]
    public async Task Users_GetAndCreate_EnforceScopingAndRules()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User inactiveUserA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");

        // Weak password -> 400
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(adminAClient, "/api/users",
                new CreateUserRequest { Email = $"weak-{UniqueSuffix()}@example.com", Password = "short" },
                adminACsrf)).StatusCode);

        // SuperAdmin missing adminId -> 400; missing/inactive/non-Admin -> 422
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(superClient, "/api/users",
                new CreateUserRequest { Email = $"u-{UniqueSuffix()}@example.com", Password = "ValidPass1!" },
                superCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/users",
                new CreateUserRequest { Email = $"u-{UniqueSuffix()}@example.com", Password = "ValidPass1!", AdminId = Guid.CreateVersion7() },
                superCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/users",
                new CreateUserRequest { Email = $"u-{UniqueSuffix()}@example.com", Password = "ValidPass1!", AdminId = inactiveAdmin.Id },
                superCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/users",
                new CreateUserRequest { Email = $"u-{UniqueSuffix()}@example.com", Password = "ValidPass1!", AdminId = inactiveUserA.Id },
                superCsrf)).StatusCode);

        // Admin auto-stamps own AdminId (ignores request.AdminId)
        using HttpResponseMessage createdAResp = await PostWithCsrfAsync(
            adminAClient,
            "/api/users",
            new CreateUserRequest
            {
                Email = $"usera-{UniqueSuffix()}@example.com",
                Password = "ValidPass1!",
                AdminId = adminB.Id
            },
            adminACsrf);
        Assert.Equal(HttpStatusCode.Created, createdAResp.StatusCode);
        ManagedUserDto? userA = await createdAResp.Content.ReadFromJsonAsync<ManagedUserDto>(JsonOptions);
        Assert.NotNull(userA);
        Assert.Equal(adminA.Id, userA.AdminId);
        Assert.True(userA.MustChangePassword);
        Assert.False(userA.IsTeamLead);

        // Duplicate email -> 409
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await PostWithCsrfAsync(adminAClient, "/api/users",
                new CreateUserRequest { Email = userA.Email, Password = "ValidPass1!" },
                adminACsrf)).StatusCode);

        // SuperAdmin creates user under Admin B
        using HttpResponseMessage createdBResp = await PostWithCsrfAsync(
            superClient,
            "/api/users",
            new CreateUserRequest
            {
                Email = $"userb-{UniqueSuffix()}@example.com",
                Password = "ValidPass1!",
                AdminId = adminB.Id
            },
            superCsrf);
        Assert.Equal(HttpStatusCode.Created, createdBResp.StatusCode);
        ManagedUserDto? userB = await createdBResp.Content.ReadFromJsonAsync<ManagedUserDto>(JsonOptions);
        Assert.NotNull(userB);

        // Admin A ignores ?adminId=adminB and still sees active + inactive users in own scope
        List<ManagedUserDto>? adminAUsers =
            await adminAClient.GetFromJsonAsync<List<ManagedUserDto>>($"/api/users?adminId={adminB.Id}", JsonOptions);
        Assert.NotNull(adminAUsers);
        Assert.Contains(adminAUsers, u => u.Id == userA.Id);
        Assert.Contains(adminAUsers, u => u.Id == inactiveUserA.Id && !u.IsActive);
        Assert.DoesNotContain(adminAUsers, u => u.Id == userB.Id);

        // SuperAdmin filters by unknown adminId -> 200 []
        List<ManagedUserDto>? unknownUsers =
            await superClient.GetFromJsonAsync<List<ManagedUserDto>>($"/api/users?adminId={Guid.CreateVersion7()}", JsonOptions);
        Assert.NotNull(unknownUsers);
        Assert.Empty(unknownUsers);
    }

    [Fact]
    public async Task Users_ResetPassword_EnforcesBoundariesAndEvictsOldCookie()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User userA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User userB = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminB.Id);
        User inactiveA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);
        Team teamA = await SeedTeamAsync(adminA.Id, $"ResetTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        PasswordResetOtp activeOtp = await SeedActiveOtpAsync(userA.Id);

        using HttpClient userAClient = CreateClient();
        await LoginAsync(userAClient, userA.Email, "ValidPass1!");
        Assert.Equal(HttpStatusCode.OK, (await userAClient.GetAsync("/api/auth/me")).StatusCode);

        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");

        // Admin gets 404 for missing user, self, cross-Admin user (even with weak password), Admin, or SuperAdmin
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{Guid.CreateVersion7()}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{adminA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{userB.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "weak" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{adminB.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{superAdmin.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);

        // Inactive target -> 422; weak password on valid active target -> 400
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{inactiveA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{userA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "weak" }, adminACsrf)).StatusCode);

        // Admin resets own Standard user -> 204, invalidates OTP, rotates stamp, sets MustChangePassword, evicts cookie
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{userA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await userAClient.GetAsync("/api/auth/me")).StatusCode);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            User dbUserA = await db.Users.IgnoreQueryFilters().AsNoTracking().FirstAsync(u => u.Id == userA.Id);
            PasswordResetOtp dbOtp = await db.PasswordResetOtps.AsNoTracking().FirstAsync(o => o.Id == activeOtp.Id);
            Assert.True(dbUserA.MustChangePassword);
            Assert.NotEqual(userA.SecurityStamp, dbUserA.SecurityStamp);
            Assert.NotNull(dbOtp.UsedAt);
        }

        // Old password fails 401; new password logs in 200 with mustChangePassword=true
        using HttpClient verifyLoginClient = CreateClient();
        AntiforgeryTokenDto preCsrf = (await verifyLoginClient.GetFromJsonAsync<AntiforgeryTokenDto>("/api/auth/antiforgery"))!;
        Assert.Equal(HttpStatusCode.Unauthorized,
            (await PostWithCsrfAsync(verifyLoginClient, "/api/auth/login",
                new LoginRequest { Email = userA.Email, Password = "ValidPass1!" }, preCsrf.Token)).StatusCode);
        using HttpResponseMessage newLoginResp = await PostWithCsrfAsync(
            verifyLoginClient,
            "/api/auth/login",
            new LoginRequest { Email = userA.Email, Password = "NewPass1!" },
            preCsrf.Token);
        Assert.Equal(HttpStatusCode.OK, newLoginResp.StatusCode);
        UserDto? loggedInUserA = await newLoginResp.Content.ReadFromJsonAsync<UserDto>(JsonOptions);
        Assert.NotNull(loggedInUserA);
        Assert.True(loggedInUserA.MustChangePassword);

        // Admin resets own TeamLead -> 204
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostWithCsrfAsync(adminAClient, $"/api/users/{leadA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass2!" }, adminACsrf)).StatusCode);

        // SuperAdmin self -> 400; inactive Admin -> 422; Standard -> 204; Admin (AdminId == null) -> 204
        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        Assert.Equal(HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(superClient, $"/api/users/{superAdmin.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, $"/api/users/{inactiveAdmin.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostWithCsrfAsync(superClient, $"/api/users/{userB.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await PostWithCsrfAsync(superClient, $"/api/users/{adminA.Id}/reset-password",
                new AdminResetPasswordRequest { NewPassword = "NewPass1!" }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await adminAClient.GetAsync("/api/auth/me")).StatusCode);
    }

    [Fact]
    public async Task Teams_CrudMembersAndRemoval_EnforceAllInvariants()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User member1 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User member2 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User member3 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User inactiveUser = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);
        User userB = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminB.Id);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");

        // SuperAdmin POST /api/teams omitted adminId -> 400; missing/inactive/non-Admin -> 422
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(superClient, "/api/teams",
                new CreateTeamRequest { Name = $"MissingAdmin-{UniqueSuffix()}" }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/teams",
                new CreateTeamRequest { Name = $"UnknownAdmin-{UniqueSuffix()}", AdminId = Guid.CreateVersion7() }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/teams",
                new CreateTeamRequest { Name = $"InactiveAdmin-{UniqueSuffix()}", AdminId = inactiveAdmin.Id }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, "/api/teams",
                new CreateTeamRequest { Name = $"NonAdmin-{UniqueSuffix()}", AdminId = member1.Id }, superCsrf)).StatusCode);

        // SuperAdmin GET /api/teams?adminId={unknown} -> 200 []
        List<TeamDto>? unknownTeams =
            await superClient.GetFromJsonAsync<List<TeamDto>>($"/api/teams?adminId={Guid.CreateVersion7()}");
        Assert.NotNull(unknownTeams);
        Assert.Empty(unknownTeams);

        // Whitespace-only team name -> 400
        Assert.Equal(HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(adminAClient, "/api/teams",
                new CreateTeamRequest { Name = "   " }, adminACsrf)).StatusCode);

        // Create team (trimmed) -> 201
        string teamName = $"Core-{UniqueSuffix()}";
        using HttpResponseMessage createResp = await PostWithCsrfAsync(
            adminAClient, "/api/teams", new CreateTeamRequest { Name = $"  {teamName}  " }, adminACsrf);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        TeamDto? team = await createResp.Content.ReadFromJsonAsync<TeamDto>();
        Assert.NotNull(team);
        Assert.Equal(teamName, team.Name);

        // Duplicate name under same Admin -> 409
        Assert.Equal(HttpStatusCode.Conflict,
            (await PostWithCsrfAsync(adminAClient, "/api/teams",
                new CreateTeamRequest { Name = teamName.ToUpperInvariant() }, adminACsrf)).StatusCode);

        // Admin probing Admin/SuperAdmin/cross-Admin/missing user or missing team -> 404
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{userB.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{adminB.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{superAdmin.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{Guid.CreateVersion7()}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{Guid.CreateVersion7()}/members/{member1.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);

        // SuperAdmin probing cross-Admin Standard user -> 404; Admin/SuperAdmin UUID -> 422
        Assert.Equal(HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{team.Id}/members/{userB.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{team.Id}/members/{adminB.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{team.Id}/members/{superAdmin.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, superCsrf)).StatusCode);

        // Inactive user -> 422
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{inactiveUser.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);

        // Add Lead -> 200
        using HttpResponseMessage leadResp = await PutWithCsrfAsync(
            adminAClient, $"/api/teams/{team.Id}/members/{member1.Id}",
            new UpsertTeamMemberRequest { Role = TeamRole.TeamLead }, adminACsrf);
        Assert.Equal(HttpStatusCode.OK, leadResp.StatusCode);
        TeamMemberDto? leadDto = await leadResp.Content.ReadFromJsonAsync<TeamMemberDto>(JsonOptions);
        Assert.NotNull(leadDto);

        // Second TeamLead -> 409
        using HttpResponseMessage secondLeadResp = await PutWithCsrfAsync(
            adminAClient, $"/api/teams/{team.Id}/members/{member2.Id}",
            new UpsertTeamMemberRequest { Role = TeamRole.TeamLead }, adminACsrf);
        Assert.Equal(HttpStatusCode.Conflict, secondLeadResp.StatusCode);
        string secondLeadBody = await secondLeadResp.Content.ReadAsStringAsync();
        Assert.Contains("Team already has a Team Lead", secondLeadBody);

        // Add member2 and member3 as Members -> 200, then verify roster ordering (TeamLead first, then Email)
        Assert.Equal(HttpStatusCode.OK,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{member2.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{member3.Id}",
                new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf)).StatusCode);

        // Roster orders TeamLead first, then non-Lead members alphabetically by Email
        List<TeamMemberDto>? roster = await adminAClient.GetFromJsonAsync<List<TeamMemberDto>>($"/api/teams/{team.Id}/members", JsonOptions);
        Assert.NotNull(roster);
        Assert.Equal(3, roster.Count);
        Assert.Equal(TeamRole.TeamLead, roster[0].Role);
        Assert.Equal(member1.Id, roster[0].UserId);
        List<string> expectedMemberEmails = new[] { member2.Email, member3.Email }
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Assert.Equal(expectedMemberEmails, new[] { roster[1].Email, roster[2].Email }.ToList());

        using HttpResponseMessage demoteResp = await PutWithCsrfAsync(
            adminAClient, $"/api/teams/{team.Id}/members/{member1.Id}",
            new UpsertTeamMemberRequest { Role = TeamRole.Member }, adminACsrf);
        Assert.Equal(HttpStatusCode.OK, demoteResp.StatusCode);
        TeamMemberDto? demoted = await demoteResp.Content.ReadFromJsonAsync<TeamMemberDto>(JsonOptions);
        Assert.NotNull(demoted);
        Assert.Equal(leadDto.JoinedAt, demoted.JoinedAt);

        // Seed active open, active Done, and soft-deleted open tasks for member1
        TaskItem openTask = await SeedTaskAsync(adminA.Id, team.Id, member1.Id, WorkStatus.ToDo, deleted: false);
        TaskItem doneTask = await SeedTaskAsync(adminA.Id, team.Id, member1.Id, WorkStatus.Done, deleted: false);
        TaskItem deletedOpenTask = await SeedTaskAsync(adminA.Id, team.Id, member1.Id, WorkStatus.ToDo, deleted: true);

        // DELETE missing/non-member/cross-Admin team -> 404
        Team otherAdminTeam = await SeedTeamAsync(adminB.Id, $"Other-{UniqueSuffix()}");
        Assert.Equal(HttpStatusCode.NotFound,
            (await DeleteWithCsrfAsync(adminAClient, $"/api/teams/{team.Id}/members/{Guid.CreateVersion7()}", adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await DeleteWithCsrfAsync(adminAClient, $"/api/teams/{Guid.CreateVersion7()}/members/{member1.Id}", adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await DeleteWithCsrfAsync(adminAClient, $"/api/teams/{otherAdminTeam.Id}/members/{member1.Id}", adminACsrf)).StatusCode);

        using HttpResponseMessage deleteResp = await DeleteWithCsrfAsync(
            adminAClient, $"/api/teams/{team.Id}/members/{member1.Id}", adminACsrf);
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            TaskItem dbOpen = await db.Tasks.IgnoreQueryFilters().FirstAsync(t => t.Id == openTask.Id);
            TaskItem dbDone = await db.Tasks.IgnoreQueryFilters().FirstAsync(t => t.Id == doneTask.Id);
            TaskItem dbDeletedOpen = await db.Tasks.IgnoreQueryFilters().FirstAsync(t => t.Id == deletedOpenTask.Id);
            Assert.Null(dbOpen.AssigneeId);
            Assert.Equal(member1.Id, dbDone.AssigneeId);
            Assert.Equal(member1.Id, dbDeletedOpen.AssigneeId);
        }

        // Standard user GET /api/teams sees only joined team (member2)
        using HttpClient member2Client = CreateClient();
        await LoginAsync(member2Client, member2.Email, "ValidPass1!");
        List<TeamDto>? joinedTeams = await member2Client.GetFromJsonAsync<List<TeamDto>>("/api/teams");
        Assert.NotNull(joinedTeams);
        Assert.Single(joinedTeams);
        Assert.Equal(team.Id, joinedTeams[0].Id);
    }

    [Fact]
    public async Task Teams_ConcurrentSecondTeamLead_ReturnsOne200AndOne409()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User member1 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id);
        User member2 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id);
        Team team = await SeedTeamAsync(admin.Id, $"RaceTeam-{UniqueSuffix()}");

        using HttpClient client1 = CreateClient();
        string csrf1 = await LoginAsync(client1, admin.Email, "ValidPass1!");
        using HttpClient client2 = CreateClient();
        string csrf2 = await LoginAsync(client2, admin.Email, "ValidPass1!");

        Task<HttpResponseMessage> req1 = PutWithCsrfAsync(
            client1,
            $"/api/teams/{team.Id}/members/{member1.Id}",
            new UpsertTeamMemberRequest { Role = TeamRole.TeamLead },
            csrf1);
        Task<HttpResponseMessage> req2 = PutWithCsrfAsync(
            client2,
            $"/api/teams/{team.Id}/members/{member2.Id}",
            new UpsertTeamMemberRequest { Role = TeamRole.TeamLead },
            csrf2);

        HttpResponseMessage[] responses = await Task.WhenAll(req1, req2);
        try
        {
            HttpResponseMessage[] okResponses = responses.Where(r => r.StatusCode == HttpStatusCode.OK).ToArray();
            HttpResponseMessage[] conflictResponses = responses.Where(r => r.StatusCode == HttpStatusCode.Conflict).ToArray();
            Assert.Single(okResponses);
            Assert.Single(conflictResponses);

            string conflictBody = await conflictResponses[0].Content.ReadAsStringAsync();
            Assert.Contains("Team already has a Team Lead", conflictBody);

            using IServiceScope scope = _factory.Services.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            int leadCount = await db.TeamMemberships.CountAsync(m => m.TeamId == team.Id && m.Role == TeamRole.TeamLead);
            Assert.Equal(1, leadCount);
        }
        finally
        {
            foreach (HttpResponseMessage response in responses)
            {
                response.Dispose();
            }
        }
    }

    private async Task AssertLoginAndMeRouteAsync(string email, string password, bool isTeamLead, string defaultRoute)
    {
        using HttpClient client = CreateClient();
        AntiforgeryTokenDto csrfDto = (await client.GetFromJsonAsync<AntiforgeryTokenDto>("/api/auth/antiforgery"))!;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        req.Headers.Add("X-CSRF-TOKEN", csrfDto.Token);
        req.Content = JsonContent.Create(new LoginRequest { Email = email, Password = password });
        using HttpResponseMessage loginResp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        UserDto? loginUser = await loginResp.Content.ReadFromJsonAsync<UserDto>(JsonOptions);
        Assert.NotNull(loginUser);
        Assert.Equal(isTeamLead, loginUser.IsTeamLead);
        Assert.Equal(defaultRoute, loginUser.DefaultRoute);

        UserDto? meUser = await client.GetFromJsonAsync<UserDto>("/api/auth/me", JsonOptions);
        Assert.NotNull(meUser);
        Assert.Equal(isTeamLead, meUser.IsTeamLead);
        Assert.Equal(defaultRoute, meUser.DefaultRoute);
    }

    private HttpClient CreateClient()
    {
        int next = Interlocked.Increment(ref _ipCounter);
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        client.DefaultRequestHeaders.Add("X-Test-Ip", $"10.2.{(next / 250) % 250}.{next % 250 + 1}");
        return client;
    }

    private async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        AntiforgeryTokenDto preCsrf = (await client.GetFromJsonAsync<AntiforgeryTokenDto>("/api/auth/antiforgery"))!;
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        req.Headers.Add("X-CSRF-TOKEN", preCsrf.Token);
        req.Content = JsonContent.Create(new LoginRequest { Email = email, Password = password });
        using HttpResponseMessage resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        AntiforgeryTokenDto postCsrf = (await client.GetFromJsonAsync<AntiforgeryTokenDto>("/api/auth/antiforgery"))!;
        return postCsrf.Token;
    }

    private static async Task<HttpResponseMessage> PostWithCsrfAsync<T>(HttpClient client, string url, T body, string csrf)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        req.Content = JsonContent.Create(body, options: JsonOptions);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PutWithCsrfAsync<T>(HttpClient client, string url, T body, string csrf)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        req.Content = JsonContent.Create(body, options: JsonOptions);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> DeleteWithCsrfAsync(HttpClient client, string url, string csrf)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> SendRawWithCsrfAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string json,
        string csrf)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        return await client.SendAsync(req);
    }

    private async Task<User> SeedUserAsync(
        string password,
        SystemRole role,
        Guid? adminId = null,
        bool isActive = true)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        if (role == SystemRole.SuperAdmin)
        {
            User? existing = await db.Users
                .FirstOrDefaultAsync(u => u.Role == SystemRole.SuperAdmin);
            if (existing != null)
            {
                existing.PasswordHash = hasher.HashPassword(existing, password);
                existing.IsActive = isActive;
                existing.MustChangePassword = false;
                existing.SecurityStamp = Guid.NewGuid();
                await db.SaveChangesAsync();
                scope.ServiceProvider.GetRequiredService<SecurityStampValidator>().Evict(existing.Id);
                return existing;
            }
        }

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"{role.ToString().ToLowerInvariant()}-{UniqueSuffix()}@example.com",
            PasswordHash = string.Empty,
            Role = role,
            AdminId = adminId,
            IsActive = isActive,
            MustChangePassword = false,
            SecurityStamp = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, password);

        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<Team> SeedTeamAsync(Guid adminId, string name)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var team = new Team
        {
            Id = Guid.CreateVersion7(),
            AdminId = adminId,
            Name = name,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    private async Task SeedMembershipAsync(Guid teamId, Guid userId, TeamRole role)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        db.TeamMemberships.Add(new TeamMembership
        {
            TeamId = teamId,
            UserId = userId,
            Role = role,
            JoinedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private async Task<TaskItem> SeedTaskAsync(
        Guid adminId,
        Guid teamId,
        Guid? assigneeId,
        WorkStatus status,
        bool deleted)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var task = new TaskItem
        {
            Id = Guid.CreateVersion7(),
            AdminId = adminId,
            TeamId = teamId,
            Title = $"Task-{UniqueSuffix()}",
            Status = status,
            Priority = TaskPriority.Medium,
            AssigneeId = assigneeId,
            CreatedById = adminId,
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = deleted ? now : null,
            DeletedById = deleted ? adminId : null
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    private async Task<PasswordResetOtp> SeedActiveOtpAsync(Guid userId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var otp = new PasswordResetOtp
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            OtpHash = "test-otp-hash",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.PasswordResetOtps.Add(otp);
        await db.SaveChangesAsync();
        return otp;
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..10];
    }
}

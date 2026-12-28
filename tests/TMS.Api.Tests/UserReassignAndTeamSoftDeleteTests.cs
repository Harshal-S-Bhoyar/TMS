using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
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
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Auth;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class UserReassignAndTeamSoftDeleteTests : IAsyncLifetime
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
    private int _ipCounter = 240;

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
    public async Task ReassignUser_ValidatesRulesAndAtomicallyMovesActiveStandardUser()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User worker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User inactiveWorker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);
        Team team = await SeedTeamAsync(adminA.Id, $"ReassignTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(team.Id, worker.Id, TeamRole.TeamLead);

        TaskItem openTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.InProgress);
        TaskItem doneTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.Done);
        TaskItem deletedTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.ToDo, deletedAt: DateTimeOffset.UtcNow, deletedById: adminA.Id);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");

        using HttpClient workerClient = CreateClient();
        await LoginAsync(workerClient, worker.Email, "ValidPass1!");

        // Open real SignalR WebSockets for Admin A (receives TaskUpdated) and worker (gets aborted)
        string adminCookie = await GetCookieHeaderAsync(adminClient);
        string workerCookie = await GetCookieHeaderAsync(workerClient);
        await using HubTestConnection adminHub = await ConnectHubAsync(adminCookie);
        await using HubTestConnection workerHub = await ConnectHubAsync(workerCookie);

        // Record baseline activeUserCount for Admin A and Admin B
        List<AdminDto> adminsBefore = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        int adminACountBefore = adminsBefore.Single(a => a.Id == adminA.Id).ActiveUserCount;
        int adminBCountBefore = adminsBefore.Single(a => a.Id == adminB.Id).ActiveUserCount;

        // Non-SuperAdmin blocked with 403
        HttpResponseMessage forbidden = await SendJsonAsync(
            adminClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, adminCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        // Missing/null and Guid.Empty targetAdminId -> 400
        using var emptyBodyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
        emptyBodyReq.Headers.Add("X-CSRF-TOKEN", superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, (await superClient.SendAsync(emptyBodyReq)).StatusCode);

        HttpResponseMessage emptyGuidReq = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = Guid.Empty }, superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, emptyGuidReq.StatusCode);

        // Same Admin -> 400
        HttpResponseMessage sameAdmin = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminA.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, sameAdmin.StatusCode);

        // Missing or Admin role user -> 404
        HttpResponseMessage missingUser = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{Guid.CreateVersion7()}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.NotFound, missingUser.StatusCode);

        HttpResponseMessage adminAsUser = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{adminA.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.NotFound, adminAsUser.StatusCode);

        // Inactive user -> 409
        HttpResponseMessage inactiveTarget = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{inactiveWorker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.Conflict, inactiveTarget.StatusCode);

        // Inactive/Standard/missing targetAdmin -> 422
        HttpResponseMessage badTarget1 = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = inactiveAdmin.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badTarget1.StatusCode);

        HttpResponseMessage badTarget2 = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = worker.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, badTarget2.StatusCode);

        // Happy path -> 200 OK
        HttpResponseMessage ok = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        ReassignUserResultDto? result = await ok.Content.ReadFromJsonAsync<ReassignUserResultDto>(JsonOptions);
        Assert.NotNull(result);
        Assert.Equal(worker.Id, result.UserId);
        Assert.Equal(adminA.Id, result.OldAdminId);
        Assert.Equal(adminB.Id, result.NewAdminId);
        Assert.Equal(1, result.TasksUnassigned);

        // Worker WebSocket aborted server-side and Admin A receives TaskUpdated for openTask only
        Assert.True(await workerHub.WaitForCloseAsync(TimeSpan.FromSeconds(5)));
        JsonElement updatedEvent = await adminHub.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        JsonElement updatedPayload = updatedEvent.GetProperty("arguments")[0];
        Assert.Equal(openTask.Id, updatedPayload.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, updatedPayload.GetProperty("assigneeId").ValueKind);
        Assert.False(await adminHub.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350)));

        // Verify activeUserCount moved from Admin A to Admin B
        List<AdminDto> adminsAfter = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        Assert.Equal(adminACountBefore - 1, adminsAfter.Single(a => a.Id == adminA.Id).ActiveUserCount);
        Assert.Equal(adminBCountBefore + 1, adminsAfter.Single(a => a.Id == adminB.Id).ActiveUserCount);

        // Old worker session cookie rejected with 401 after SecurityStamp rotation
        Assert.Equal(HttpStatusCode.Unauthorized, (await workerClient.GetAsync("/api/auth/me")).StatusCode);

        // Verify DB state: membership cleared, open + trashed non-Done unassigned, Done history untouched
        using IServiceScope verifyScope = _factory.Services.CreateScope();
        AppDbContext db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        User updatedWorker = await db.Users.SingleAsync(u => u.Id == worker.Id);
        Assert.Equal(adminB.Id, updatedWorker.AdminId);
        Assert.True(updatedWorker.IsActive);
        Assert.False(await db.TeamMemberships.AnyAsync(m => m.UserId == worker.Id));

        TaskItem dbOpen = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == openTask.Id);
        TaskItem dbDone = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == doneTask.Id);
        TaskItem dbDeleted = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == deletedTask.Id);
        Assert.Null(dbOpen.AssigneeId);
        Assert.Equal(worker.Id, dbDone.AssigneeId);
        Assert.Null(dbDeleted.AssigneeId);

        // Edge cases: reassign SuperAdmin -> 404; nonexistent targetAdminId -> 422
        HttpResponseMessage reassignSuper = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{superAdmin.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.NotFound, reassignSuper.StatusCode);

        HttpResponseMessage missingTarget = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/super-admin/users/{worker.Id}/reassign",
            new ReassignUserRequest { TargetAdminId = Guid.CreateVersion7() }, superCsrf);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingTarget.StatusCode);
    }

    [Fact]
    public async Task TeamSoftDelete_TrashAndRestore_EnforcesRulesAndMovesTasksWhenOwnerInactive()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User worker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        string teamName = $"SoftDel-{UniqueSuffix()}";
        Team team = await SeedTeamAsync(adminA.Id, teamName);
        await SeedMembershipAsync(team.Id, worker.Id, TeamRole.Member);
        TaskItem openTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.ToDo);
        TaskItem doneTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.Done);
        TaskItem trashedTask = await SeedTaskAsync(adminA.Id, team.Id, adminA.Id, worker.Id, WorkStatus.InProgress, deletedAt: DateTimeOffset.UtcNow, deletedById: adminA.Id);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");

        // Admin blocked with 403 on delete/trash/restore
        Assert.Equal(HttpStatusCode.Forbidden, (await SendEmptyAsync(adminClient, HttpMethod.Delete, $"/api/teams/{team.Id}", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.GetAsync("/api/teams/trash")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendJsonAsync(adminClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore", new RestoreTeamRequest(), adminCsrf)).StatusCode);

        // Blocked while memberCount > 0 -> 409
        Assert.Equal(HttpStatusCode.Conflict, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{team.Id}", superCsrf)).StatusCode);

        // Remove member, still blocked by active open task -> 409
        await RemoveMembershipAsync(team.Id, worker.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{team.Id}", superCsrf)).StatusCode);

        // Soft-delete the open task so only Done + trashed remain
        await SoftDeleteTaskAsync(openTask.Id, adminA.Id);

        // Track SuperAdmin SignalR connection to verify eviction on soft-delete
        ConnectionTracker tracker = _factory.Services.GetRequiredService<ConnectionTracker>();
        tracker.Track("sa-conn-1", superAdmin.Id, SystemRole.SuperAdmin, () => { });
        tracker.TryAddConnectionToTeam("sa-conn-1", team.Id);

        // Soft-delete succeeds -> 204
        HttpResponseMessage deleted = await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{team.Id}", superCsrf);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.False(tracker.HasConnectionInTeam("sa-conn-1", team.Id));

        // Second delete -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{team.Id}", superCsrf)).StatusCode);

        // Hidden from GET /api/teams and returns 404 on tasks, members, assignees, and task trash
        List<TeamDto> superTeams = (await superClient.GetFromJsonAsync<List<TeamDto>>("/api/teams", JsonOptions))!;
        Assert.DoesNotContain(superTeams, t => t.Id == team.Id);
        List<TeamDto> adminTeams = (await adminClient.GetFromJsonAsync<List<TeamDto>>("/api/teams", JsonOptions))!;
        Assert.DoesNotContain(adminTeams, t => t.Id == team.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await superClient.GetAsync($"/api/teams/{team.Id}/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await superClient.GetAsync($"/api/teams/{team.Id}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await superClient.GetAsync($"/api/teams/{team.Id}/assignees")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await superClient.GetAsync($"/api/teams/{team.Id}/tasks/trash")).StatusCode);

        // Owning Admin still sees active Standard users via GET /api/users
        HttpResponseMessage adminUsersResp = await adminClient.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, adminUsersResp.StatusCode);
        string adminUsersJson = await adminUsersResp.Content.ReadAsStringAsync();
        Assert.Contains(worker.Email, adminUsersJson, StringComparison.OrdinalIgnoreCase);

        // Filtered unique index allows reusing team name under Admin A
        Team replacementTeam = await SeedTeamAsync(adminA.Id, teamName);

        // Team Trash lists the deleted team with total TaskCount = 3 (Done + 2 trashed)
        HttpResponseMessage trashResp = await superClient.GetAsync($"/api/teams/trash?adminId={adminA.Id}");
        Assert.Equal(HttpStatusCode.OK, trashResp.StatusCode);
        List<DeletedTeamDto>? trashList = await trashResp.Content.ReadFromJsonAsync<List<DeletedTeamDto>>(JsonOptions);
        Assert.NotNull(trashList);
        DeletedTeamDto trashedTeam = Assert.Single(trashList, t => t.Id == team.Id);
        Assert.True(trashedTeam.AdminIsActive);
        Assert.Equal(3, trashedTeam.TaskCount);

        // Unknown adminId returns 200 []
        HttpResponseMessage unknownTrash = await superClient.GetAsync($"/api/teams/trash?adminId={Guid.CreateVersion7()}");
        Assert.Equal(HttpStatusCode.OK, unknownTrash.StatusCode);
        Assert.Empty((await unknownTrash.Content.ReadFromJsonAsync<List<DeletedTeamDto>>(JsonOptions))!);

        // Restore with different targetAdminId while owner Admin is active -> 400
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore", new RestoreTeamRequest { TargetAdminId = adminB.Id }, superCsrf)).StatusCode);

        // In-place restore collides with replacementTeam name -> 409
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore", new RestoreTeamRequest(), superCsrf)).StatusCode);

        // Soft-delete replacementTeam and deactivate worker; verify teamCount == 0 before Admin deactivation
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{replacementTeam.Id}", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/deactivate", superCsrf)).StatusCode);
        List<AdminDto> adminsBeforeDeact = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        Assert.Equal(0, adminsBeforeDeact.Single(a => a.Id == adminA.Id).TeamCount);
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{adminA.Id}/deactivate", superCsrf)).StatusCode);

        // Restore missing or active team -> 404
        Team activeAdminBTeam = await SeedTeamAsync(adminB.Id, $"ActiveB-{UniqueSuffix()}");
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{Guid.CreateVersion7()}/restore", new RestoreTeamRequest(), superCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{activeAdminBTeam.Id}/restore", new RestoreTeamRequest(), superCsrf)).StatusCode);

        // Restore under inactive owner without TargetAdminId -> 409
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore", new RestoreTeamRequest(), superCsrf)).StatusCode);

        // Restore under inactive owner with invalid target -> 422
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await SendJsonAsync(superClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore", new RestoreTeamRequest { TargetAdminId = adminA.Id }, superCsrf)).StatusCode);

        // Track Admin B connection to verify re-subscription on restore
        tracker.Track("adminB-conn-1", adminB.Id, SystemRole.Admin, () => { });

        // Restore under active Admin B -> 200 OK
        HttpResponseMessage restoredResp = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/teams/{team.Id}/restore",
            new RestoreTeamRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.OK, restoredResp.StatusCode);
        TeamDto? restored = await restoredResp.Content.ReadFromJsonAsync<TeamDto>(JsonOptions);
        Assert.NotNull(restored);
        Assert.Equal(adminB.Id, restored.AdminId);
        Assert.True(tracker.HasConnectionInTeam("adminB-conn-1", team.Id));
        Assert.True(tracker.HasConnectionInTeam("sa-conn-1", team.Id));

        // Verify all tasks moved to Admin B; non-Done assignees (incl. trashed) cleared; Done history kept
        using IServiceScope verifyScope = _factory.Services.CreateScope();
        AppDbContext db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
        TaskItem dbDone = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == doneTask.Id);
        TaskItem dbTrashed = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == trashedTask.Id);
        Assert.Equal(adminB.Id, dbDone.AdminId);
        Assert.Equal(worker.Id, dbDone.AssigneeId);
        Assert.Equal(adminB.Id, dbTrashed.AdminId);
        Assert.Null(dbTrashed.AssigneeId);
    }

    [Fact]
    public async Task RestoreTeam_ActiveOwnerInPlace_AndTargetAdminCollision_WorkCorrectly()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        string sharedName = $"InPlace-{UniqueSuffix()}";
        Team teamA = await SeedTeamAsync(adminA.Id, sharedName);
        Team teamB = await SeedTeamAsync(adminB.Id, sharedName);
        TaskItem doneTask = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, adminA.Id, WorkStatus.Done);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // DELETE missing team -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{Guid.CreateVersion7()}", superCsrf)).StatusCode);

        // Soft-delete teamA (0 members, Done task only)
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{teamA.Id}", superCsrf)).StatusCode);

        // In-place restore with null body (EmptyBodyBehavior.Allow) -> 200 OK
        using var emptyRestoreReq = new HttpRequestMessage(HttpMethod.Post, $"/api/teams/{teamA.Id}/restore")
        {
            Content = null
        };
        emptyRestoreReq.Headers.Add("X-CSRF-TOKEN", superCsrf);
        HttpResponseMessage restoreOk = await superClient.SendAsync(emptyRestoreReq);
        Assert.Equal(HttpStatusCode.OK, restoreOk.StatusCode);

        TeamDto? restored = await restoreOk.Content.ReadFromJsonAsync<TeamDto>(JsonOptions);
        Assert.NotNull(restored);
        Assert.Equal(adminA.Id, restored.AdminId);
        Assert.Equal(sharedName, restored.Name);

        // Team reappears in GET /api/teams and Done task stays intact
        List<TeamDto> activeTeams = (await superClient.GetFromJsonAsync<List<TeamDto>>("/api/teams", JsonOptions))!;
        Assert.Contains(activeTeams, t => t.Id == teamA.Id);

        using (IServiceScope verifyScope = _factory.Services.CreateScope())
        {
            AppDbContext db = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            Team dbTeam = await db.Teams.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == teamA.Id);
            Assert.Null(dbTeam.DeletedAt);
            Assert.Null(dbTeam.DeletedById);
            TaskItem dbDone = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).SingleAsync(t => t.Id == doneTask.Id);
            Assert.Equal(adminA.Id, dbDone.AdminId);
            Assert.Equal(adminA.Id, dbDone.AssigneeId);
        }

        // Delete teamA again, deactivate adminA, then attempt move to adminB (who already owns sharedName) -> 409
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{teamA.Id}", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{adminA.Id}/deactivate", superCsrf)).StatusCode);
        Assert.NotNull(teamB);

        HttpResponseMessage collision = await SendJsonAsync(
            superClient, HttpMethod.Post, $"/api/teams/{teamA.Id}/restore",
            new RestoreTeamRequest { TargetAdminId = adminB.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
    }

    [Fact]
    public async Task TaskHub_SuperAdminConnect_ExcludesSoftDeletedTeam()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        Team activeTeam = await SeedTeamAsync(adminA.Id, $"HubActive-{UniqueSuffix()}");
        Team deletedTeam = await SeedTeamAsync(adminA.Id, $"HubDeleted-{UniqueSuffix()}");

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        Assert.Equal(HttpStatusCode.NoContent, (await SendEmptyAsync(superClient, HttpMethod.Delete, $"/api/teams/{deletedTeam.Id}", superCsrf)).StatusCode);

        string cookieHeader = await GetCookieHeaderAsync(superClient);
        await using HubTestConnection superHub = await ConnectHubAsync(cookieHeader);

        ConnectionTracker tracker = _factory.Services.GetRequiredService<ConnectionTracker>();
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (tracker.GetAllTeamConnectionIds(activeTeam.Id).Count == 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(25);
        }

        Assert.Contains(tracker.GetAllTeamConnectionIds(activeTeam.Id), id => tracker.HasConnectionInTeam(id, activeTeam.Id));
        Assert.DoesNotContain(tracker.GetAllTeamConnectionIds(deletedTeam.Id), id => tracker.HasConnectionInTeam(id, deletedTeam.Id));
        Assert.NotNull(superHub);
    }

    private async Task<string> GetCookieHeaderAsync(HttpClient client)
    {
        HttpResponseMessage resp = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        IEnumerable<string> setCookies = _authCookies[client];
        return string.Join("; ", setCookies);
    }

    private readonly Dictionary<HttpClient, List<string>> _authCookies = new Dictionary<HttpClient, List<string>>();

    private async Task<HubTestConnection> ConnectHubAsync(string cookieHeader)
    {
        WebSocketClient wsClient = _factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req =>
        {
            req.Headers.Cookie = cookieHeader;
            req.Headers.Origin = AllowedOrigin;
        };
        WebSocket socket = await wsClient.ConnectAsync(new Uri("wss://localhost/hubs/tasks"), CancellationToken.None);
        var conn = new HubTestConnection(socket);
        Assert.True(await conn.SendHandshakeAsync(TimeSpan.FromSeconds(5)));
        return conn;
    }

    private sealed class HubTestConnection : IAsyncDisposable
    {
        private const char RecordSeparator = '\x1e';
        private readonly WebSocket _socket;
        private readonly StringBuilder _buffer = new StringBuilder();

        public HubTestConnection(WebSocket socket)
        {
            _socket = socket;
        }

        public async Task<bool> SendHandshakeAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            byte[] payload = Encoding.UTF8.GetBytes($"{{\"protocol\":\"json\",\"version\":1}}{RecordSeparator}");
            await _socket.SendAsync(payload, WebSocketMessageType.Text, true, cts.Token);
            string? frame = await ReadNextFrameAsync(cts.Token);
            return frame != null && frame.Trim() == "{}";
        }

        public async Task<JsonElement> ReceiveInvocationAsync(string targetName, TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            while (true)
            {
                string? frame = await ReadNextFrameAsync(cts.Token);
                if (frame == null)
                {
                    throw new InvalidOperationException($"WebSocket closed before receiving '{targetName}'.");
                }

                using JsonDocument doc = JsonDocument.Parse(frame);
                JsonElement root = doc.RootElement;
                if (root.TryGetProperty("type", out JsonElement typeProp) && typeProp.GetInt32() == 6)
                {
                    continue;
                }

                if (root.TryGetProperty("target", out JsonElement targetProp) &&
                    string.Equals(targetProp.GetString(), targetName, StringComparison.Ordinal))
                {
                    return root.Clone();
                }
            }
        }

        public async Task<bool> HasAnyInvocationAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                while (true)
                {
                    string? frame = await ReadNextFrameAsync(cts.Token);
                    if (frame == null)
                    {
                        return false;
                    }

                    using JsonDocument doc = JsonDocument.Parse(frame);
                    if (doc.RootElement.TryGetProperty("type", out JsonElement typeProp) && typeProp.GetInt32() == 6)
                    {
                        continue;
                    }

                    if (doc.RootElement.TryGetProperty("target", out _))
                    {
                        return true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        public async Task<bool> WaitForCloseAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                while (_socket.State == WebSocketState.Open)
                {
                    string? frame = await ReadNextFrameAsync(cts.Token);
                    if (frame == null)
                    {
                        return true;
                    }
                }

                return true;
            }
            catch (Exception ex) when (ex is WebSocketException || ex is IOException)
            {
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        private async Task<string?> ReadNextFrameAsync(CancellationToken ct)
        {
            var chunk = new byte[4096];
            while (true)
            {
                string current = _buffer.ToString();
                int separatorIndex = current.IndexOf(RecordSeparator);
                if (separatorIndex >= 0)
                {
                    string frame = current[..separatorIndex];
                    _buffer.Remove(0, separatorIndex + 1);
                    return frame;
                }

                WebSocketReceiveResult result = await _socket.ReceiveAsync(chunk, ct);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return null;
                }

                _buffer.Append(Encoding.UTF8.GetString(chunk, 0, result.Count));
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                if (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseReceived)
                {
                    await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is WebSocketException || ex is IOException || ex is ObjectDisposedException)
            {
                // Ignore close errors during test teardown
            }

            _socket.Dispose();
        }
    }

    private HttpClient CreateClient()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        int octet = Interlocked.Increment(ref _ipCounter) % 250 + 1;
        client.DefaultRequestHeaders.Add("X-Test-Client-Ip", $"10.77.0.{octet}");
        client.DefaultRequestHeaders.Add("Origin", AllowedOrigin);
        return client;
    }

    private async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        string csrf = await FetchCsrfAsync(client);
        HttpResponseMessage response = await SendJsonAsync(
            client, HttpMethod.Post, "/api/auth/login",
            new LoginRequest { Email = email, Password = password }, csrf);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        if (response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            _authCookies[client] = cookies.Select(c => c.Split(';', 2)[0]).ToList();
        }
        return await FetchCsrfAsync(client);
    }

    private static async Task<string> FetchCsrfAsync(HttpClient client)
    {
        AntiforgeryTokenDto? dto = await client.GetFromJsonAsync<AntiforgeryTokenDto>("/api/auth/antiforgery", JsonOptions);
        Assert.NotNull(dto);
        return dto.Token;
    }

    private static async Task<HttpResponseMessage> SendJsonAsync<T>(
        HttpClient client, HttpMethod method, string url, T payload, string csrf)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = JsonContent.Create(payload, options: JsonOptions)
        };
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendEmptyAsync(
        HttpClient client, HttpMethod method, string url, string csrf)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(request);
    }

    private async Task<User> EnsureSuperAdminAsync(string password)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        User? existing = await db.Users.FirstOrDefaultAsync(u => u.Role == SystemRole.SuperAdmin);
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        if (existing != null)
        {
            existing.PasswordHash = hasher.HashPassword(existing, password);
            existing.IsActive = true;
            existing.MustChangePassword = false;
            await db.SaveChangesAsync();
            return existing;
        }
        return await SeedUserAsync(password, SystemRole.SuperAdmin);
    }

    private async Task<User> SeedUserAsync(string password, SystemRole role, Guid? adminId = null, bool isActive = true)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var user = new User
        {
            Email = $"p7-{UniqueSuffix()}@tms.test",
            PasswordHash = string.Empty,
            Role = role,
            AdminId = adminId,
            IsActive = isActive,
            MustChangePassword = false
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
        var team = new Team { AdminId = adminId, Name = name };
        db.Teams.Add(team);
        await db.SaveChangesAsync();
        return team;
    }

    private async Task SeedMembershipAsync(Guid teamId, Guid userId, TeamRole role)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.TeamMemberships.Add(new TeamMembership { TeamId = teamId, UserId = userId, Role = role });
        await db.SaveChangesAsync();
    }

    private async Task RemoveMembershipAsync(Guid teamId, Guid userId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.TeamMemberships.Where(m => m.TeamId == teamId && m.UserId == userId).ExecuteDeleteAsync();
    }

    private async Task<TaskItem> SeedTaskAsync(
        Guid adminId,
        Guid teamId,
        Guid createdById,
        Guid? assigneeId,
        WorkStatus status,
        DateTimeOffset? deletedAt = null,
        Guid? deletedById = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var task = new TaskItem
        {
            AdminId = adminId,
            TeamId = teamId,
            CreatedById = createdById,
            AssigneeId = assigneeId,
            Title = $"P7Task-{UniqueSuffix()}",
            Status = status,
            Priority = TaskPriority.Medium,
            DeletedAt = deletedAt,
            DeletedById = deletedById
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    private async Task SoftDeleteTaskAsync(Guid taskId, Guid deletedById)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Tasks
            .IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter])
            .Where(t => t.Id == taskId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.DeletedAt, DateTimeOffset.UtcNow)
                .SetProperty(t => t.DeletedById, deletedById));
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..10];
    }
}

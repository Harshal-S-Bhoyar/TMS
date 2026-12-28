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
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class LifecycleIntegrationTests : IAsyncLifetime
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    private const string AllowedOrigin = "https://localhost:5173";
    private const char RecordSeparator = '\x1e';

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(null, allowIntegerValues: false) }
    };

    private readonly FakeEmailSender _fakeEmailSender = new FakeEmailSender();
    private readonly Dictionary<HttpClient, string> _authCookies = new Dictionary<HttpClient, string>();
    private WebApplicationFactory<Program> _factory = null!;
    private int _ipCounter = 120;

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
    public async Task DeleteTask_SoftDeletesNonDone_BlocksDone_EnforcesCrossSilo404_AndBroadcastsTaskDeleted()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "del-adm");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "del-admb");
        User lead = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "del-lead");
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "del-mem");
        Team team = await SeedTeamAsync(admin.Id, $"DelTeam-{UniqueSuffix()}");
        Team teamB = await SeedTeamAsync(adminB.Id, $"DelTeamB-{UniqueSuffix()}");
        await SeedMembershipAsync(team.Id, lead.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(team.Id, member.Id, TeamRole.Member);

        TaskItem todoTask = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.ToDo, TaskPriority.Medium, title: "Delete Me");
        TaskItem leadDeleteTask = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.InProgress, TaskPriority.Low, title: "Lead Delete Me");
        TaskItem doneTask = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.Done, TaskPriority.High, title: "Keep Done");
        TaskItem otherSiloTask = await SeedTaskAsync(adminB.Id, teamB.Id, adminB.Id, WorkStatus.ToDo, TaskPriority.Low, title: "Other Silo");

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, admin.Email, "ValidPass1!");
        using HttpClient leadClient = CreateClient();
        string leadCsrf = await LoginAsync(leadClient, lead.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        string memberCsrf = await LoginAsync(memberClient, member.Email, "ValidPass1!");

        await using HubSocket adminSock = await ConnectHubAsync(await GetCookieHeaderAsync(adminClient));
        await WaitForTeamSubscriptionAsync(admin.Id, team.Id, TimeSpan.FromSeconds(5));

        // Cross-silo and mismatched teamId/taskId must return 404 (never 403)
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminClient, HttpMethod.Delete, $"/api/teams/{teamB.Id}/tasks/{otherSiloTask.Id}", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminClient, HttpMethod.Delete, $"/api/teams/{teamB.Id}/tasks/{todoTask.Id}", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminClient, HttpMethod.Delete, $"/api/teams/{team.Id}/tasks/{otherSiloTask.Id}", adminCsrf)).StatusCode);

        // Member cannot delete tasks (403)
        HttpResponseMessage memberDelResp = await SendWithCsrfAsync(
            memberClient,
            HttpMethod.Delete,
            $"/api/teams/{team.Id}/tasks/{todoTask.Id}",
            memberCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, memberDelResp.StatusCode);

        // Done task cannot be deleted (409)
        HttpResponseMessage doneDelResp = await SendWithCsrfAsync(
            adminClient,
            HttpMethod.Delete,
            $"/api/teams/{team.Id}/tasks/{doneTask.Id}",
            adminCsrf);
        Assert.Equal(HttpStatusCode.Conflict, doneDelResp.StatusCode);

        // Soft-delete non-Done task -> 204, hidden from GET /tasks, TaskDeleted broadcast
        HttpResponseMessage delResp = await SendWithCsrfAsync(
            adminClient,
            HttpMethod.Delete,
            $"/api/teams/{team.Id}/tasks/{todoTask.Id}",
            adminCsrf);
        Assert.Equal(HttpStatusCode.NoContent, delResp.StatusCode);

        JsonElement ev = await adminSock.ReceiveInvocationAsync("TaskDeleted", TimeSpan.FromSeconds(5));
        JsonElement payload = ev.GetProperty("arguments")[0];
        Assert.Equal(todoTask.Id, payload.GetProperty("taskId").GetGuid());
        Assert.Equal(team.Id, payload.GetProperty("teamId").GetGuid());

        // TeamLead (non-Admin) can soft-delete non-Done task -> 204
        HttpResponseMessage leadDelResp = await SendWithCsrfAsync(
            leadClient,
            HttpMethod.Delete,
            $"/api/teams/{team.Id}/tasks/{leadDeleteTask.Id}",
            leadCsrf);
        Assert.Equal(HttpStatusCode.NoContent, leadDelResp.StatusCode);

        PagedTasksDto list = (await adminClient.GetFromJsonAsync<PagedTasksDto>($"/api/teams/{team.Id}/tasks", JsonOptions))!;
        Assert.DoesNotContain(list.Items, t => t.Id == todoTask.Id);
        Assert.DoesNotContain(list.Items, t => t.Id == leadDeleteTask.Id);
        Assert.Contains(list.Items, t => t.Id == doneTask.Id);

        // Deleted task metadata persisted in DB and visible in GET /trash
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            TaskItem? dbTodo = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == todoTask.Id);
            TaskItem? dbLeadDel = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == leadDeleteTask.Id);
            Assert.NotNull(dbTodo!.DeletedAt);
            Assert.Equal(admin.Id, dbTodo.DeletedById);
            Assert.NotNull(dbLeadDel!.DeletedAt);
            Assert.Equal(lead.Id, dbLeadDel.DeletedById);
        }

        List<DeletedTaskDto> trash = (await adminClient.GetFromJsonAsync<List<DeletedTaskDto>>($"/api/teams/{team.Id}/tasks/trash", JsonOptions))!;
        Assert.Contains(trash, t => t.Id == todoTask.Id && t.DeletedById == admin.Id && t.DeletedByEmail == admin.Email);
        Assert.Contains(trash, t => t.Id == leadDeleteTask.Id && t.DeletedById == lead.Id && t.DeletedByEmail == lead.Email);

        // Deleting already-deleted task returns 404
        HttpResponseMessage secondDelResp = await SendWithCsrfAsync(
            adminClient,
            HttpMethod.Delete,
            $"/api/teams/{team.Id}/tasks/{todoTask.Id}",
            adminCsrf);
        Assert.Equal(HttpStatusCode.NotFound, secondDelResp.StatusCode);
    }

    [Fact]
    public async Task TrashAndRestore_EnforceIsolation_AutoClearInvalidAssignee_AndBroadcastTaskCreated()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "tr-sa");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "tr-aa");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "tr-ab");
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "tr-la");
        User inactiveA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false, emailPrefix: "tr-in");
        User removedActiveA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: true, emailPrefix: "tr-rm");
        Team teamA = await SeedTeamAsync(adminA.Id, $"TrashTeamA-{UniqueSuffix()}");
        Team teamB = await SeedTeamAsync(adminB.Id, $"TrashTeamB-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(teamA.Id, inactiveA.Id, TeamRole.Member);

        DateTimeOffset now = DateTimeOffset.UtcNow;
        TaskItem activeTask = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Low, title: "Active Not In Trash");
        TaskItem deletedValid = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Low, title: "Valid Restore", assigneeId: leadA.Id, deleted: true, deletedById: adminA.Id, deletedAt: now.AddMinutes(-30));
        TaskItem deletedInactive = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.InProgress, TaskPriority.High, title: "Inactive Assignee Restore", assigneeId: inactiveA.Id, deleted: true, deletedById: adminA.Id, deletedAt: now.AddMinutes(-20));
        TaskItem deletedRemovedActive = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Medium, title: "Removed Active Assignee Restore", assigneeId: removedActiveA.Id, deleted: true, deletedById: adminA.Id, deletedAt: now.AddMinutes(-10));
        TaskItem deletedAdminOwned = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Medium, title: "Owning Admin Restore", assigneeId: adminA.Id, deleted: true, deletedById: adminA.Id, deletedAt: now.AddMinutes(-5));
        TaskItem deletedUnassigned = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Low, title: "Unassigned Restore", assigneeId: null, deleted: true, deletedById: adminA.Id, deletedAt: now.AddMinutes(-1));
        TaskItem deletedTeamB = await SeedTaskAsync(adminB.Id, teamB.Id, adminB.Id, WorkStatus.ToDo, TaskPriority.Medium, title: "Other Silo", deleted: true, deletedById: adminB.Id);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        using HttpClient leadAClient = CreateClient();
        string leadACsrf = await LoginAsync(leadAClient, leadA.Email, "ValidPass1!");

        // TeamLead forbidden from Trash and Restore (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await leadAClient.GetAsync($"/api/teams/{teamA.Id}/tasks/trash")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(leadAClient, HttpMethod.Post, $"/api/teams/{teamA.Id}/tasks/{deletedValid.Id}/restore", leadACsrf)).StatusCode);

        // Cross-Admin Trash and Restore return 404 (not 403)
        Assert.Equal(HttpStatusCode.NotFound, (await adminAClient.GetAsync($"/api/teams/{teamB.Id}/tasks/trash")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Post, $"/api/teams/{teamB.Id}/tasks/{deletedTeamB.Id}/restore", adminACsrf)).StatusCode);

        // Restoring an already-active task returns 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Post, $"/api/teams/{teamA.Id}/tasks/{activeTask.Id}/restore", adminACsrf)).StatusCode);

        // Admin A sees only deleted tasks in Team A ordered by DeletedAt descending, with DeletedBy fields
        List<DeletedTaskDto> trash = (await adminAClient.GetFromJsonAsync<List<DeletedTaskDto>>($"/api/teams/{teamA.Id}/tasks/trash", JsonOptions))!;
        Assert.Equal(5, trash.Count);
        Assert.DoesNotContain(trash, t => t.Id == activeTask.Id);
        Assert.Equal(
            new[] { deletedUnassigned.Id, deletedAdminOwned.Id, deletedRemovedActive.Id, deletedInactive.Id, deletedValid.Id },
            trash.Select(t => t.Id).ToArray());
        Assert.Equal(adminA.Id, trash[0].DeletedById);
        Assert.Equal(adminA.Email, trash[0].DeletedByEmail);
        Assert.Null(trash[0].AssigneeId);
        Assert.False(trash.Single(t => t.Id == deletedInactive.Id).AssigneeIsActive);
        Assert.True(trash.Single(t => t.Id == deletedValid.Id).AssigneeIsActive);

        await using HubSocket adminASock = await ConnectHubAsync(await GetCookieHeaderAsync(adminAClient));
        await WaitForTeamSubscriptionAsync(adminA.Id, teamA.Id, TimeSpan.FromSeconds(5));

        // Restoring task with inactive assignee auto-clears AssigneeId to null and broadcasts TaskCreated
        HttpResponseMessage restoreInactiveResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks/{deletedInactive.Id}/restore",
            adminACsrf);
        Assert.Equal(HttpStatusCode.OK, restoreInactiveResp.StatusCode);
        TaskDto restoredInactive = (await restoreInactiveResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(restoredInactive.AssigneeId);

        JsonElement createdEv = await adminASock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        Assert.Equal(deletedInactive.Id, createdEv.GetProperty("arguments")[0].GetProperty("id").GetGuid());

        // Restoring already-restored task returns 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Post, $"/api/teams/{teamA.Id}/tasks/{deletedInactive.Id}/restore", adminACsrf)).StatusCode);

        // Restoring task whose active assignee was removed from the team auto-clears AssigneeId to null
        HttpResponseMessage restoreRemovedResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks/{deletedRemovedActive.Id}/restore",
            adminACsrf);
        Assert.Equal(HttpStatusCode.OK, restoreRemovedResp.StatusCode);
        TaskDto restoredRemoved = (await restoreRemovedResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(restoredRemoved.AssigneeId);

        // Restoring task assigned to owning Admin preserves AssigneeId
        HttpResponseMessage restoreAdminResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks/{deletedAdminOwned.Id}/restore",
            adminACsrf);
        Assert.Equal(HttpStatusCode.OK, restoreAdminResp.StatusCode);
        TaskDto restoredAdmin = (await restoreAdminResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(adminA.Id, restoredAdmin.AssigneeId);

        // Restoring task with valid assignee preserves AssigneeId
        HttpResponseMessage restoreValidResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks/{deletedValid.Id}/restore",
            adminACsrf);
        Assert.Equal(HttpStatusCode.OK, restoreValidResp.StatusCode);
        TaskDto restoredValid = (await restoreValidResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(leadA.Id, restoredValid.AssigneeId);

        // Restored task appears in GET /tasks, leaves GET /trash, and clears DeletedAt/DeletedById in DB
        PagedTasksDto activeList = (await adminAClient.GetFromJsonAsync<PagedTasksDto>($"/api/teams/{teamA.Id}/tasks", JsonOptions))!;
        Assert.Contains(activeList.Items, t => t.Id == deletedValid.Id);
        List<DeletedTaskDto> afterTrash = (await adminAClient.GetFromJsonAsync<List<DeletedTaskDto>>($"/api/teams/{teamA.Id}/tasks/trash", JsonOptions))!;
        Assert.DoesNotContain(afterTrash, t => t.Id == deletedValid.Id);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            TaskItem? dbRestored = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == deletedValid.Id);
            Assert.Null(dbRestored!.DeletedAt);
            Assert.Null(dbRestored.DeletedById);
        }

        // SuperAdmin can view Trash and restore across Admin scopes
        List<DeletedTaskDto> trashB = (await superClient.GetFromJsonAsync<List<DeletedTaskDto>>($"/api/teams/{teamB.Id}/tasks/trash", JsonOptions))!;
        Assert.Single(trashB);
        Assert.Equal(deletedTeamB.Id, trashB[0].Id);
        Assert.Equal(HttpStatusCode.OK, (await SendWithCsrfAsync(superClient, HttpMethod.Post, $"/api/teams/{teamB.Id}/tasks/{deletedTeamB.Id}/restore", superCsrf)).StatusCode);
    }

    [Fact]
    public async Task DeactivateUser_UnassignsOpenTasks_FreesLeadSlot_RevokesHttpAndSignalR_AndIsIdempotent()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "du-sa");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "du-aa");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "du-ab");
        User cleanAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "du-cln");
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "du-la");
        Guid originalLeadStamp = leadA.SecurityStamp;
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "du-ma");
        User userB = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminB.Id, emailPrefix: "du-ub");

        Team teamA = await SeedTeamAsync(adminA.Id, $"DeactTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);

        TaskItem openTask = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.InProgress, TaskPriority.High, title: "Open Lead Task", assigneeId: leadA.Id);
        TaskItem doneTask = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.Done, TaskPriority.Low, title: "Done Lead Task", assigneeId: leadA.Id);
        TaskItem deletedOpenTask = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.ToDo, TaskPriority.Medium, title: "Deleted Lead Task", assigneeId: leadA.Id, deleted: true, deletedById: adminA.Id);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        using HttpClient memberAClient = CreateClient();
        string memberACsrf = await LoginAsync(memberAClient, memberA.Email, "ValidPass1!");
        using HttpClient leadAClient = CreateClient();
        await LoginAsync(leadAClient, leadA.Email, "ValidPass1!");

        await using HubSocket adminASock = await ConnectHubAsync(await GetCookieHeaderAsync(adminAClient));
        await using HubSocket leadASock = await ConnectHubAsync(await GetCookieHeaderAsync(leadAClient));
        await WaitForTeamSubscriptionAsync(adminA.Id, teamA.Id, TimeSpan.FromSeconds(5));
        await WaitForTeamSubscriptionAsync(leadA.Id, teamA.Id, TimeSpan.FromSeconds(5));

        // Standard caller forbidden (403)
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(memberAClient, HttpMethod.Patch, $"/api/users/{leadA.Id}/deactivate", memberACsrf)).StatusCode);

        // Non-existent user -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Patch, $"/api/users/{Guid.CreateVersion7()}/deactivate", adminACsrf)).StatusCode);

        // Self-deactivation -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(adminAClient, HttpMethod.Patch, $"/api/users/{adminA.Id}/deactivate", adminACsrf)).StatusCode);

        // Admin probing SuperAdmin GUID must return 404 (prevents cross-silo / SuperAdmin enumeration)
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Patch, $"/api/users/{superAdmin.Id}/deactivate", adminACsrf)).StatusCode);

        // Cross-silo user and Admin targeting Admin -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Patch, $"/api/users/{userB.Id}/deactivate", adminACsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(adminAClient, HttpMethod.Patch, $"/api/users/{adminB.Id}/deactivate", adminACsrf)).StatusCode);

        // Deactivate Team Lead -> 204
        HttpResponseMessage deactResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Patch,
            $"/api/users/{leadA.Id}/deactivate",
            adminACsrf);
        Assert.Equal(HttpStatusCode.NoContent, deactResp.StatusCode);

        // Idempotent second call -> 204
        HttpResponseMessage secondResp = await SendWithCsrfAsync(
            adminAClient,
            HttpMethod.Patch,
            $"/api/users/{leadA.Id}/deactivate",
            adminACsrf);
        Assert.Equal(HttpStatusCode.NoContent, secondResp.StatusCode);

        // Active SignalR connection aborted
        bool closed = await leadASock.WaitForCloseAsync(TimeSpan.FromSeconds(5));
        Assert.True(closed);

        // Admin receives TaskUpdated with AssigneeId == null for open task
        JsonElement updatedEv = await adminASock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        JsonElement updatedPayload = updatedEv.GetProperty("arguments")[0];
        Assert.Equal(openTask.Id, updatedPayload.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, updatedPayload.GetProperty("assigneeId").ValueKind);

        // Next HTTP call by deactivated Lead returns 401
        HttpResponseMessage afterDeactHttp = await leadAClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, afterDeactHttp.StatusCode);

        // Verify Done task and soft-deleted open task kept assignee, SecurityStamp rotated, and TeamLead slot freed
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            User? dbLead = await db.Users.FirstOrDefaultAsync(u => u.Id == leadA.Id);
            TaskItem? dbOpen = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == openTask.Id);
            TaskItem? dbDone = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == doneTask.Id);
            TaskItem? dbDeletedOpen = await db.Tasks.IgnoreQueryFilters([AppDbContext.AdminFilter, AppDbContext.SoftDeleteFilter]).FirstOrDefaultAsync(t => t.Id == deletedOpenTask.Id);
            bool anyMembership = await db.TeamMemberships.AnyAsync(m => m.TeamId == teamA.Id && m.UserId == leadA.Id);
            Assert.False(dbLead!.IsActive);
            Assert.NotEqual(originalLeadStamp, dbLead.SecurityStamp);
            Assert.Null(dbOpen!.AssigneeId);
            Assert.Equal(leadA.Id, dbDone!.AssigneeId);
            Assert.Equal(leadA.Id, dbDeletedOpen!.AssigneeId);
            Assert.False(anyMembership);
        }

        // Promoting member to TeamLead succeeds immediately because slot was freed
        using var promoteReq = new HttpRequestMessage(HttpMethod.Put, $"/api/teams/{teamA.Id}/members/{memberA.Id}")
        {
            Content = JsonContent.Create(new { role = "TeamLead" }, options: JsonOptions)
        };
        promoteReq.Headers.Add("X-CSRF-TOKEN", adminACsrf);
        HttpResponseMessage promoteResp = await adminAClient.SendAsync(promoteReq);
        Assert.Equal(HttpStatusCode.OK, promoteResp.StatusCode);

        // SuperAdmin can deactivate a clean Admin through the shared /api/users/{adminId}/deactivate route
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/users/{cleanAdmin.Id}/deactivate", superCsrf)).StatusCode);
    }

    [Fact]
    public async Task DeactivateAdmin_BlocksNonEmpty_SucceedsWhenClean_AndRevokesAuthAndSignalR()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "da-sa");
        User busyAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "da-busy");
        User usersOnlyAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "da-usr");
        User inactiveUsersOnlyAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "da-inu");
        User cleanAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "da-clean");
        User stdUser = await SeedUserAsync("ValidPass1!", SystemRole.Standard, usersOnlyAdmin.Id, isActive: true, emailPrefix: "da-std");
        await SeedUserAsync("ValidPass1!", SystemRole.Standard, inactiveUsersOnlyAdmin.Id, isActive: false, emailPrefix: "da-inact");
        await SeedTeamAsync(busyAdmin.Id, $"BusyTeam-{UniqueSuffix()}");

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient busyAdminClient = CreateClient();
        string busyAdminCsrf = await LoginAsync(busyAdminClient, busyAdmin.Email, "ValidPass1!");
        using HttpClient cleanClient = CreateClient();
        await LoginAsync(cleanClient, cleanAdmin.Email, "ValidPass1!");

        await using HubSocket cleanSock = await ConnectHubAsync(await GetCookieHeaderAsync(cleanClient));

        // Non-SuperAdmin caller -> 403
        Assert.Equal(HttpStatusCode.Forbidden, (await SendWithCsrfAsync(busyAdminClient, HttpMethod.Patch, $"/api/super-admin/admins/{cleanAdmin.Id}/deactivate", busyAdminCsrf)).StatusCode);

        // Missing ID or non-Admin target -> 404
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{Guid.CreateVersion7()}/deactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{stdUser.Id}/deactivate", superCsrf)).StatusCode);

        // Self-deactivation -> 400
        Assert.Equal(HttpStatusCode.BadRequest, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{superAdmin.Id}/deactivate", superCsrf)).StatusCode);

        // Busy admin (teamCount > 0) -> 409 on both routes
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{busyAdmin.Id}/deactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/users/{busyAdmin.Id}/deactivate", superCsrf)).StatusCode);

        // Admin with teamCount == 0 && activeUserCount > 0 -> 409 on both routes (|| boundary)
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{usersOnlyAdmin.Id}/deactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/users/{usersOnlyAdmin.Id}/deactivate", superCsrf)).StatusCode);

        // Admin with teamCount == 0 && activeUserCount == 0 (inactive user remaining) -> 204
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{inactiveUsersOnlyAdmin.Id}/deactivate", superCsrf)).StatusCode);

        // Clean admin -> 204, idempotent second call -> 204, SignalR aborted, next HTTP 401
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{cleanAdmin.Id}/deactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SendWithCsrfAsync(superClient, HttpMethod.Patch, $"/api/super-admin/admins/{cleanAdmin.Id}/deactivate", superCsrf)).StatusCode);
        Assert.True(await cleanSock.WaitForCloseAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(HttpStatusCode.Unauthorized, (await cleanClient.GetAsync("/api/auth/me")).StatusCode);
    }

    private HttpClient CreateClient()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        int ipOctet = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add("X-Test-Client-IP", $"10.2.0.{ipOctet % 250 + 1}");
        return client;
    }

    private async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        string csrf = await FetchAntiforgeryAsync(client);
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new LoginRequest { Email = email, Password = password }, options: JsonOptions)
        };
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        HttpResponseMessage resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        if (resp.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            string? authCookie = cookies
                .Select(c => c.Split(';', 2)[0])
                .FirstOrDefault(c => c.StartsWith(".AspNetCore.Cookies=", StringComparison.Ordinal));
            if (!string.IsNullOrWhiteSpace(authCookie))
            {
                _authCookies[client] = authCookie;
            }
        }

        return await FetchAntiforgeryAsync(client);
    }

    private async Task<string> FetchAntiforgeryAsync(HttpClient client)
    {
        HttpResponseMessage resp = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private Task<string> GetCookieHeaderAsync(HttpClient client)
    {
        if (!_authCookies.TryGetValue(client, out string? cookie))
        {
            throw new InvalidOperationException("Client has no auth cookie recorded.");
        }

        return Task.FromResult(cookie);
    }

    private static async Task<HttpResponseMessage> SendWithCsrfAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string csrf)
    {
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        return await client.SendAsync(req);
    }

    private async Task<HubSocket> ConnectHubAsync(string cookieHeader)
    {
        WebSocketClient wsClient = _factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = req =>
        {
            req.Headers["Cookie"] = cookieHeader;
        };

        WebSocket socket = await wsClient.ConnectAsync(new Uri("wss://localhost/hubs/tasks"), CancellationToken.None);
        var hub = new HubSocket(socket);
        await hub.HandshakeAsync();
        return hub;
    }

    private async Task WaitForTeamSubscriptionAsync(Guid userId, Guid teamId, TimeSpan timeout)
    {
        ConnectionTracker tracker = _factory.Services.GetRequiredService<ConnectionTracker>();
        DateTimeOffset deadline = DateTimeOffset.UtcNow + timeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (tracker.GetUserTeamConnectionIds(userId, teamId).Count > 0)
            {
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"Timed out waiting for user {userId} subscription to team {teamId}.");
    }

    private async Task<User> SeedUserAsync(
        string password,
        SystemRole role,
        Guid? adminId = null,
        bool isActive = true,
        string emailPrefix = "lc")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        if (role == SystemRole.SuperAdmin)
        {
            User? existing = await db.Users.FirstOrDefaultAsync(u => u.Role == SystemRole.SuperAdmin);
            if (existing != null)
            {
                existing.Email = $"{emailPrefix}-{UniqueSuffix()}@example.com";
                existing.PasswordHash = hasher.HashPassword(existing, password);
                existing.IsActive = isActive;
                existing.MustChangePassword = false;
                existing.SecurityStamp = Guid.NewGuid();
                await db.SaveChangesAsync();
                return existing;
            }
        }

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"{emailPrefix}-{UniqueSuffix()}@example.com",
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
        Guid createdById,
        WorkStatus status,
        TaskPriority priority,
        string title = "Seed Task",
        Guid? assigneeId = null,
        bool deleted = false,
        Guid? deletedById = null,
        DateTimeOffset? deletedAt = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        DateTimeOffset? resolvedDeletedAt = null;
        if (deleted)
        {
            resolvedDeletedAt = deletedAt ?? DateTimeOffset.UtcNow;
        }

        var task = new TaskItem
        {
            Id = Guid.CreateVersion7(),
            AdminId = adminId,
            TeamId = teamId,
            Title = title,
            Status = status,
            Priority = priority,
            AssigneeId = assigneeId,
            CreatedById = createdById,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            DeletedAt = resolvedDeletedAt,
            DeletedById = deleted ? deletedById : null
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..8];
    }

    private sealed class HubSocket : IAsyncDisposable
    {
        private readonly WebSocket _socket;
        private readonly StringBuilder _buffer = new StringBuilder();

        public HubSocket(WebSocket socket)
        {
            _socket = socket;
        }

        public async Task HandshakeAsync()
        {
            byte[] payload = Encoding.UTF8.GetBytes("{\"protocol\":\"json\",\"version\":1}\x1e");
            await _socket.SendAsync(payload, WebSocketMessageType.Text, true, CancellationToken.None);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string? response = await ReadNextFrameAsync(cts.Token);
            if (response == null)
            {
                throw new InvalidOperationException("WebSocket closed during SignalR handshake.");
            }

            using JsonDocument doc = JsonDocument.Parse(response);
            if (doc.RootElement.TryGetProperty("error", out JsonElement errorProp) &&
                !string.IsNullOrEmpty(errorProp.GetString()))
            {
                throw new InvalidOperationException($"SignalR handshake failed: {errorProp.GetString()}");
            }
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
}

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authorization;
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
using TMS.Api.DTOs.Tasks;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class TasksIntegrationTests : IAsyncLifetime
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    private const string AllowedOrigin = "https://localhost:5173";

    private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(null, allowIntegerValues: false) }
    };

    private readonly FakeEmailSender _fakeEmailSender = new FakeEmailSender();
    private WebApplicationFactory<Program> _factory = null!;
    private int _ipCounter = 50;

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
    public async Task BaselinePolicies_RequireAdminIdOnlyForStandard()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IAuthorizationService auth = scope.ServiceProvider.GetRequiredService<IAuthorizationService>();

        ClaimsPrincipal adminWithoutAdminId = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "admin@example.com",
            SystemRole.Admin,
            adminId: null,
            Guid.NewGuid());
        ClaimsPrincipal standardWithoutAdminId = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "std@example.com",
            SystemRole.Standard,
            adminId: null,
            Guid.NewGuid());
        ClaimsPrincipal superAdmin = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "sa@example.com",
            SystemRole.SuperAdmin,
            adminId: null,
            Guid.NewGuid());
        ClaimsPrincipal standardWithAdminId = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "std2@example.com",
            SystemRole.Standard,
            adminId: Guid.CreateVersion7(),
            Guid.NewGuid());
        ClaimsPrincipal invalidRole = new ClaimsPrincipal(
            new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.CreateVersion7().ToString("D")), new Claim(ClaimTypes.Role, "Bogus")],
                "Test"));

        Assert.True((await auth.AuthorizeAsync(adminWithoutAdminId, Policies.TeamParticipant)).Succeeded);
        Assert.True((await auth.AuthorizeAsync(adminWithoutAdminId, Policies.TeamLeadOrHigher)).Succeeded);
        Assert.True((await auth.AuthorizeAsync(adminWithoutAdminId, Policies.TaskAssigneeOnly)).Succeeded);
        Assert.True((await auth.AuthorizeAsync(superAdmin, Policies.TeamParticipant)).Succeeded);
        Assert.True((await auth.AuthorizeAsync(standardWithAdminId, Policies.TeamParticipant)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(standardWithoutAdminId, Policies.TeamParticipant)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(standardWithoutAdminId, Policies.TeamLeadOrHigher)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(standardWithoutAdminId, Policies.TaskAssigneeOnly)).Succeeded);
        Assert.False((await auth.AuthorizeAsync(invalidRole, Policies.TeamParticipant)).Succeeded);
    }

    [Fact]
    public async Task AssigneesAndIsolation_EnforcePrecedenceOrderingAndMembersLock()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "sa");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "admin-a");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "admin-b");
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "lead-a");
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "member-a");
        User inactiveA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false, emailPrefix: "inactive-a");
        User outsiderA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "outsider-a");

        Team teamA = await SeedTeamAsync(adminA.Id, $"TeamA-{UniqueSuffix()}");
        Team teamB = await SeedTeamAsync(adminB.Id, $"TeamB-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);
        await SeedMembershipAsync(teamA.Id, inactiveA.Id, TeamRole.Member);

        TaskItem deletedTask = await SeedTaskAsync(adminA.Id, teamA.Id, leadA.Id, WorkStatus.ToDo, TaskPriority.Low, deleted: true);
        TaskItem teamBTask = await SeedTaskAsync(adminB.Id, teamB.Id, adminB.Id, WorkStatus.ToDo, TaskPriority.Low);

        using HttpClient anonClient = CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonClient.GetAsync($"/api/teams/{teamA.Id}/tasks")).StatusCode);

        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        using HttpClient leadAClient = CreateClient();
        string leadACsrf = await LoginAsync(leadAClient, leadA.Email, "ValidPass1!");
        using HttpClient memberAClient = CreateClient();
        string memberACsrf = await LoginAsync(memberAClient, memberA.Email, "ValidPass1!");
        using HttpClient outsiderAClient = CreateClient();
        string outsiderACsrf = await LoginAsync(outsiderAClient, outsiderA.Email, "ValidPass1!");

        // TeamLead gets 200 on /assignees (no Admin, no SuperAdmin) while ?forFilter=true adds Admin and /members remains 403
        HttpResponseMessage assigneesResp = await leadAClient.GetAsync($"/api/teams/{teamA.Id}/assignees");
        Assert.Equal(HttpStatusCode.OK, assigneesResp.StatusCode);
        List<AssigneeOptionDto> assignees = (await assigneesResp.Content.ReadFromJsonAsync<List<AssigneeOptionDto>>(JsonOptions))!;
        Assert.DoesNotContain(assignees, a => a.UserId == inactiveA.Id);
        Assert.DoesNotContain(assignees, a => a.UserId == adminB.Id);
        Assert.DoesNotContain(assignees, a => a.UserId == adminA.Id);
        Assert.DoesNotContain(assignees, a => a.UserId == superAdmin.Id);
        Assert.Equal(leadA.Id, assignees[0].UserId);
        Assert.Equal("TeamLead", assignees[0].RoleLabel);
        int memberIdx = assignees.FindIndex(a => a.UserId == memberA.Id);
        Assert.True(0 < memberIdx);

        HttpResponseMessage filterResp = await leadAClient.GetAsync($"/api/teams/{teamA.Id}/assignees?forFilter=true");
        Assert.Equal(HttpStatusCode.OK, filterResp.StatusCode);
        List<AssigneeOptionDto> filterAssignees = (await filterResp.Content.ReadFromJsonAsync<List<AssigneeOptionDto>>(JsonOptions))!;
        Assert.DoesNotContain(filterAssignees, a => a.UserId == superAdmin.Id);
        Assert.Contains(filterAssignees, a => a.UserId == adminA.Id && a.RoleLabel == "Admin");
        int filterMemberIdx = filterAssignees.FindIndex(a => a.UserId == memberA.Id);
        int filterAdminIdx = filterAssignees.FindIndex(a => a.UserId == adminA.Id);
        Assert.True(0 < filterMemberIdx && filterMemberIdx < filterAdminIdx);

        Assert.Equal(HttpStatusCode.Forbidden, (await leadAClient.GetAsync($"/api/teams/{teamA.Id}/members")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberAClient.GetAsync($"/api/teams/{teamA.Id}/members")).StatusCode);

        // Cross-Admin team returns 404 across all task/assignee endpoints
        byte[] dummyRv = new byte[8];
        HttpResponseMessage crossAdminResp = await adminAClient.GetAsync($"/api/teams/{teamB.Id}/assignees");
        Assert.Equal(HttpStatusCode.NotFound, crossAdminResp.StatusCode);
        Assert.Equal("application/problem+json", crossAdminResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(HttpStatusCode.NotFound, (await adminAClient.GetAsync($"/api/teams/{teamB.Id}/tasks")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PostWithCsrfAsync(adminAClient, $"/api/teams/{teamB.Id}/tasks", new CreateTaskRequest { Title = "X", Priority = TaskPriority.Low }, adminACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(adminAClient, $"/api/teams/{teamB.Id}/tasks/{teamBTask.Id}", new UpdateTaskRequest { Title = "X", Priority = TaskPriority.Low, RowVersion = dummyRv }, adminACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PatchWithCsrfAsync(adminAClient, $"/api/teams/{teamB.Id}/tasks/{teamBTask.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = dummyRv }, adminACsrf)).StatusCode);

        // Non-member Standard and Member write receive 403 before task lookup
        Guid missingTaskId = Guid.CreateVersion7();
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderAClient.GetAsync($"/api/teams/{teamA.Id}/assignees")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsiderAClient.GetAsync($"/api/teams/{teamA.Id}/tasks")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await memberAClient.GetAsync($"/api/teams/{teamA.Id}/assignees")).StatusCode);
        HttpResponseMessage outsiderPatchResp = await outsiderAClient.SendAsync(CreateJsonRequest(HttpMethod.Patch, $"/api/teams/{teamA.Id}/tasks/{missingTaskId}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = dummyRv }, outsiderACsrf));
        Assert.Equal(HttpStatusCode.Forbidden, outsiderPatchResp.StatusCode);
        Assert.Equal("application/problem+json", outsiderPatchResp.Content.Headers.ContentType?.MediaType);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostWithCsrfAsync(outsiderAClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "Nope", Priority = TaskPriority.Low }, outsiderACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PutWithCsrfAsync(outsiderAClient, $"/api/teams/{teamA.Id}/tasks/{missingTaskId}", new UpdateTaskRequest { Title = "Nope", Priority = TaskPriority.Low, RowVersion = dummyRv }, outsiderACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PostWithCsrfAsync(memberAClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "Nope", Priority = TaskPriority.Low }, memberACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PutWithCsrfAsync(memberAClient, $"/api/teams/{teamA.Id}/tasks/{missingTaskId}", new UpdateTaskRequest { Title = "Nope", Priority = TaskPriority.Low, RowVersion = dummyRv }, memberACsrf)).StatusCode);

        // Soft-deleted and wrong-team taskId return 404 on PUT and PATCH /status
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(leadAClient, $"/api/teams/{teamA.Id}/tasks/{deletedTask.Id}", new UpdateTaskRequest { Title = "Nope", Priority = TaskPriority.Low, RowVersion = deletedTask.RowVersion }, leadACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PutWithCsrfAsync(leadAClient, $"/api/teams/{teamA.Id}/tasks/{teamBTask.Id}", new UpdateTaskRequest { Title = "Nope", Priority = TaskPriority.Low, RowVersion = teamBTask.RowVersion }, leadACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PatchWithCsrfAsync(leadAClient, $"/api/teams/{teamA.Id}/tasks/{deletedTask.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = deletedTask.RowVersion }, leadACsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await PatchWithCsrfAsync(leadAClient, $"/api/teams/{teamA.Id}/tasks/{teamBTask.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = teamBTask.RowVersion }, leadACsrf)).StatusCode);
    }

    [Fact]
    public async Task GetTeamTasks_SupportsFiltersSemanticSortNullLastStatusCountsAndPagination()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        Team team = await SeedTeamAsync(admin.Id, $"SortTeam-{UniqueSuffix()}");

        DateTimeOffset d1 = new DateTimeOffset(2026, 12, 25, 0, 0, 0, TimeSpan.Zero);
        DateTimeOffset d2 = new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero);

        TaskItem lowNull = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.ToDo, TaskPriority.Low, title: "Alpha match", description: "hidden-word", dueDate: null);
        TaskItem highEarly = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.Done, TaskPriority.High, title: "Beta task", description: "search-only-desc", dueDate: d1);
        TaskItem medLate = await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.InProgress, TaskPriority.Medium, title: "Gamma match", dueDate: d2);
        await SeedTaskAsync(admin.Id, team.Id, admin.Id, WorkStatus.ToDo, TaskPriority.High, title: "Deleted task", deleted: true);

        using HttpClient client = CreateClient();
        await LoginAsync(client, admin.Email, "ValidPass1!");

        // Invalid sortBy/sortDir fall back to dueDate asc with NULL last; ?adminId ignored
        PagedTasksDto defaultSort = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=bogus&sortDir=sideways&adminId={Guid.CreateVersion7()}",
            JsonOptions))!;
        Assert.Equal(3, defaultSort.TotalCount);
        Assert.Equal([highEarly.Id, medLate.Id, lowNull.Id], defaultSort.Items.Select(t => t.Id).ToArray());
        Assert.Equal(1, defaultSort.StatusCounts.ToDo);
        Assert.Equal(1, defaultSort.StatusCounts.InProgress);
        Assert.Equal(1, defaultSort.StatusCounts.Done);

        // NULL DueDate still sorts last on desc
        PagedTasksDto descDue = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=dueDate&sortDir=desc",
            JsonOptions))!;
        Assert.Equal([medLate.Id, highEarly.Id, lowNull.Id], descDue.Items.Select(t => t.Id).ToArray());

        // Semantic priority desc + pagination leaves whole-team statusCounts intact
        PagedTasksDto prioPage2 = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=priority&sortDir=desc&page=2&pageSize=1",
            JsonOptions))!;
        Assert.Single(prioPage2.Items);
        Assert.Equal(medLate.Id, prioPage2.Items[0].Id);
        Assert.Equal(1, prioPage2.StatusCounts.ToDo);
        Assert.Equal(1, prioPage2.StatusCounts.InProgress);
        Assert.Equal(1, prioPage2.StatusCounts.Done);

        // Title-only search excludes Description matches
        PagedTasksDto searchDesc = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?search=search-only-desc",
            JsonOptions))!;
        Assert.Equal(0, searchDesc.TotalCount);
        Assert.Equal(1, searchDesc.StatusCounts.Done);

        // Status filter leaves whole-team counts intact
        PagedTasksDto doneOnly = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?status=Done",
            JsonOptions))!;
        Assert.Single(doneOnly.Items);
        Assert.Equal(highEarly.Id, doneOnly.Items[0].Id);
        Assert.Equal(1, doneOnly.StatusCounts.ToDo);
        Assert.Equal(1, doneOnly.StatusCounts.InProgress);
        Assert.Equal(1, doneOnly.StatusCounts.Done);

        // Semantic status sort (ToDo < InProgress < Done) and title sort
        PagedTasksDto statusAsc = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=status&sortDir=asc",
            JsonOptions))!;
        Assert.Equal([lowNull.Id, medLate.Id, highEarly.Id], statusAsc.Items.Select(t => t.Id).ToArray());

        PagedTasksDto statusDesc = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=STATUS&sortDir=DESC",
            JsonOptions))!;
        Assert.Equal([highEarly.Id, medLate.Id, lowNull.Id], statusDesc.Items.Select(t => t.Id).ToArray());

        PagedTasksDto prioAsc = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=priority&sortDir=asc",
            JsonOptions))!;
        Assert.Equal([lowNull.Id, medLate.Id, highEarly.Id], prioAsc.Items.Select(t => t.Id).ToArray());

        PagedTasksDto titleAsc = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?sortBy=title&sortDir=asc",
            JsonOptions))!;
        Assert.Equal([lowNull.Id, highEarly.Id, medLate.Id], titleAsc.Items.Select(t => t.Id).ToArray());

        // priority and assigneeId filters
        PagedTasksDto highOnly = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?priority=High",
            JsonOptions))!;
        Assert.Single(highOnly.Items);
        Assert.Equal(highEarly.Id, highOnly.Items[0].Id);

        PagedTasksDto assigneeFiltered = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?assigneeId={admin.Id}",
            JsonOptions))!;
        Assert.Equal(3, assigneeFiltered.TotalCount);

        PagedTasksDto otherAssignee = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?assigneeId={Guid.CreateVersion7()}",
            JsonOptions))!;
        Assert.Equal(0, otherAssignee.TotalCount);

        // Undefined numeric enum filters return 400
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/teams/{team.Id}/tasks?status=99")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/teams/{team.Id}/tasks?priority=99")).StatusCode);

        // Search query longer than 200 characters returns 400
        string tooLongSearch = new string('a', 201);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/teams/{team.Id}/tasks?search={tooLongSearch}")).StatusCode);

        // pageSize clamped to [1..100] and huge page overflows safely to empty items
        PagedTasksDto clampedLow = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?page=0&pageSize=0",
            JsonOptions))!;
        Assert.Equal(1, clampedLow.Page);
        Assert.Equal(1, clampedLow.PageSize);
        Assert.Single(clampedLow.Items);

        PagedTasksDto clampedHigh = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?page=1&pageSize=200",
            JsonOptions))!;
        Assert.Equal(100, clampedHigh.PageSize);

        PagedTasksDto hugePage = (await client.GetFromJsonAsync<PagedTasksDto>(
            $"/api/teams/{team.Id}/tasks?page=2147483647&pageSize=100",
            JsonOptions))!;
        Assert.Empty(hugePage.Items);
        Assert.Equal(3, hugePage.TotalCount);
    }

    [Fact]
    public async Task CreateUpdateAndStatus_EnforceValidationConcurrencyAssigneeOnlyAndAttribution()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        User inactiveHistorical = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);

        Team teamA = await SeedTeamAsync(adminA.Id, $"CrudTeam-{UniqueSuffix()}");
        Team otherTeamA = await SeedTeamAsync(adminA.Id, $"OtherTeam-{UniqueSuffix()}");
        User otherTeamUser = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id);
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);
        await SeedMembershipAsync(otherTeamA.Id, otherTeamUser.Id, TeamRole.Member);

        TaskItem historicalDone = await SeedTaskAsync(adminA.Id, teamA.Id, inactiveHistorical.Id, WorkStatus.Done, TaskPriority.Low, title: "Old Done");

        using HttpClient leadClient = CreateClient();
        string leadCsrf = await LoginAsync(leadClient, leadA.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        string memberCsrf = await LoginAsync(memberClient, memberA.Email, "ValidPass1!");
        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");
        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // Whitespace Title -> 400; invalid/other-team/cross-Admin/inactive assignee -> 422
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "   ", Priority = TaskPriority.High }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "T", Priority = TaskPriority.High, AssigneeId = adminB.Id }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "T", Priority = TaskPriority.High, AssigneeId = otherTeamUser.Id }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks", new CreateTaskRequest { Title = "T", Priority = TaskPriority.High, AssigneeId = inactiveHistorical.Id }, leadCsrf)).StatusCode);

        // Create forces ToDo (even with extra status JSON) and trims Description
        string postWithStatusJson = JsonSerializer.Serialize(new
        {
            title = "  Build Task Hub  ",
            description = "   ",
            priority = "High",
            status = "Done",
            assigneeId = memberA.Id,
            dueDate = "2026-12-31T00:00:00Z"
        });
        HttpResponseMessage createResp = await SendRawWithCsrfAsync(
            leadClient,
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks",
            postWithStatusJson,
            leadCsrf);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        TaskDto created = (await createResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal("Build Task Hub", created.Title);
        Assert.Null(created.Description);
        Assert.Equal(WorkStatus.ToDo, created.Status);
        Assert.Equal(8, created.RowVersion.Length);

        // Create allows AssigneeId = null
        HttpResponseMessage unassignedCreateResp = await PostWithCsrfAsync(
            leadClient,
            $"/api/teams/{teamA.Id}/tasks",
            new CreateTaskRequest { Title = "Backlog item", Priority = TaskPriority.Low, AssigneeId = null },
            leadCsrf);
        Assert.Equal(HttpStatusCode.Created, unassignedCreateResp.StatusCode);
        TaskDto createdUnassigned = (await unassignedCreateResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(createdUnassigned.AssigneeId);

        // Unchanged Done task with historical inactive assignee stays editable and preserves email
        HttpResponseMessage editHistResp = await PutWithCsrfAsync(
            leadClient,
            $"/api/teams/{teamA.Id}/tasks/{historicalDone.Id}",
            new UpdateTaskRequest
            {
                Title = "Old Done Updated",
                Priority = TaskPriority.Low,
                AssigneeId = inactiveHistorical.Id,
                RowVersion = historicalDone.RowVersion
            },
            leadCsrf);
        Assert.Equal(HttpStatusCode.OK, editHistResp.StatusCode);
        TaskDto editedHist = (await editHistResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(inactiveHistorical.Email, editedHist.AssigneeEmail);

        // PUT ignores extra status JSON field and allows clearing assigneeId/dueDate to null
        string putWithStatusJson = JsonSerializer.Serialize(new
        {
            title = "Build Task Hub v2",
            description = "Trimmed desc",
            priority = "Medium",
            assigneeId = memberA.Id,
            dueDate = (string?)null,
            status = "Done",
            rowVersion = Convert.ToBase64String(created.RowVersion)
        });
        HttpResponseMessage putResp = await SendRawWithCsrfAsync(
            leadClient,
            HttpMethod.Put,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}",
            putWithStatusJson,
            leadCsrf);
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        TaskDto updated = (await putResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(WorkStatus.ToDo, updated.Status);
        Assert.Null(updated.DueDate);

        // Bad RowVersion -> 400; stale RowVersion -> 409 (including unchanged fields)
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendRawWithCsrfAsync(leadClient, HttpMethod.Put, $"/api/teams/{teamA.Id}/tasks/{created.Id}", "{\"title\":\"T\",\"priority\":\"Low\",\"rowVersion\":\"not-base64!!!\"}", leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}", new UpdateTaskRequest { Title = "T", Priority = TaskPriority.Low, RowVersion = [1, 2, 3] }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}", new UpdateTaskRequest { Title = updated.Title, Description = updated.Description, Priority = updated.Priority, AssigneeId = updated.AssigneeId, DueDate = updated.DueDate, RowVersion = created.RowVersion }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}", new UpdateTaskRequest { Title = "   ", Priority = TaskPriority.Low, RowVersion = updated.RowVersion }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}", new UpdateTaskRequest { Title = "X", Priority = TaskPriority.Low, AssigneeId = adminB.Id, RowVersion = updated.RowVersion }, leadCsrf)).StatusCode);

        // Strict assignee-only PATCH /status across all 4 roles
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PatchWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.InProgress, RowVersion = updated.RowVersion }, leadCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PatchWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.InProgress, RowVersion = updated.RowVersion }, adminCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PatchWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.InProgress, RowVersion = updated.RowVersion }, superCsrf)).StatusCode);

        // Stale RowVersion checked BEFORE no-op short-circuit
        Assert.Equal(
            HttpStatusCode.Conflict,
            (await PatchWithCsrfAsync(memberClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.ToDo, RowVersion = created.RowVersion }, memberCsrf)).StatusCode);

        // Identical status with current RowVersion returns 200 without modifying attribution or RowVersion
        HttpResponseMessage noopResp = await PatchWithCsrfAsync(
            memberClient,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}/status",
            new UpdateTaskStatusRequest { Status = WorkStatus.ToDo, RowVersion = updated.RowVersion },
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, noopResp.StatusCode);
        TaskDto noopDto = (await noopResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(noopDto.LastStatusChangedAt);
        Assert.Equal(updated.RowVersion, noopDto.RowVersion);
        Assert.Equal(updated.UpdatedAt, noopDto.UpdatedAt);

        // Real transition persists LastStatusChanged*
        HttpResponseMessage transitionResp = await PatchWithCsrfAsync(
            memberClient,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}/status",
            new UpdateTaskStatusRequest { Status = WorkStatus.InProgress, RowVersion = updated.RowVersion },
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, transitionResp.StatusCode);
        TaskDto transitioned = (await transitionResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(WorkStatus.InProgress, transitioned.Status);
        Assert.Equal(WorkStatus.ToDo, transitioned.LastStatusChangedFrom);
        Assert.Equal(memberA.Id, transitioned.LastStatusChangedById);
        Assert.Equal(memberA.Email, transitioned.LastStatusChangedByEmail);
        Assert.NotNull(transitioned.LastStatusChangedAt);

        // Invalid enum and bad rowVersion on PATCH /status -> 400
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await SendRawWithCsrfAsync(memberClient, HttpMethod.Patch, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", "{\"status\":99,\"rowVersion\":\"" + Convert.ToBase64String(transitioned.RowVersion) + "\"}", memberCsrf)).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await PatchWithCsrfAsync(memberClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = [1, 2] }, memberCsrf)).StatusCode);

        // Clearing assigneeId makes PATCH /status return 403 even for TeamLead/Admin/SuperAdmin
        HttpResponseMessage unassignResp = await PutWithCsrfAsync(
            leadClient,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}",
            new UpdateTaskRequest { Title = "Unassigned Task", Priority = TaskPriority.Low, AssigneeId = null, RowVersion = transitioned.RowVersion },
            leadCsrf);
        Assert.Equal(HttpStatusCode.OK, unassignResp.StatusCode);
        TaskDto unassigned = (await unassignResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(unassigned.AssigneeId);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await PatchWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{created.Id}/status", new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = unassigned.RowVersion }, leadCsrf)).StatusCode);

        // Reassigning to TeamLead allows TeamLead to change status and overwrites LastStatusChangedFrom
        HttpResponseMessage reassignResp = await PutWithCsrfAsync(
            leadClient,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}",
            new UpdateTaskRequest { Title = "Lead Task", Priority = TaskPriority.Low, AssigneeId = leadA.Id, RowVersion = unassigned.RowVersion },
            leadCsrf);
        Assert.Equal(HttpStatusCode.OK, reassignResp.StatusCode);
        TaskDto reassigned = (await reassignResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(leadA.Id, reassigned.AssigneeId);

        HttpResponseMessage leadTransitionResp = await PatchWithCsrfAsync(
            leadClient,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}/status",
            new UpdateTaskStatusRequest { Status = WorkStatus.Done, RowVersion = reassigned.RowVersion },
            leadCsrf);
        Assert.Equal(HttpStatusCode.OK, leadTransitionResp.StatusCode);
        TaskDto leadTransitioned = (await leadTransitionResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(WorkStatus.Done, leadTransitioned.Status);
        Assert.Equal(WorkStatus.InProgress, leadTransitioned.LastStatusChangedFrom);
        Assert.Equal(leadA.Id, leadTransitioned.LastStatusChangedById);
        Assert.Equal(leadA.Email, leadTransitioned.LastStatusChangedByEmail);
    }

    [Fact]
    public async Task AssigneeHierarchy_EnforcesRoleScopeFilterAndUnchangedEdit()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "sa-hier");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "admin-hier");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "adminb-hier");
        User leadA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "lead-hier");
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "member-hier");
        Team teamA = await SeedTeamAsync(adminA.Id, $"HierTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, leadA.Id, TeamRole.TeamLead);
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);

        User inactiveAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false, emailPrefix: "inactive-admin-hier");
        User inactiveLead = await SeedUserAsync("ValidPass1!", SystemRole.Standard, inactiveAdmin.Id, emailPrefix: "inactive-lead-hier");
        Team inactiveTeam = await SeedTeamAsync(inactiveAdmin.Id, $"InactiveHierTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(inactiveTeam.Id, inactiveLead.Id, TeamRole.TeamLead);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");
        using HttpClient leadClient = CreateClient();
        string leadCsrf = await LoginAsync(leadClient, leadA.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        await LoginAsync(memberClient, memberA.Email, "ValidPass1!");
        using HttpClient inactiveLeadClient = CreateClient();
        await LoginAsync(inactiveLeadClient, inactiveLead.Email, "ValidPass1!");

        // Default assignees: Admin/SuperAdmin include owning Admin (no SuperAdmin or other Admin); TeamLead/Member exclude Admin & SuperAdmin
        List<AssigneeOptionDto> adminDefault = (await adminClient.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{teamA.Id}/assignees", JsonOptions))!;
        Assert.Contains(adminDefault, a => a.UserId == adminA.Id);
        Assert.DoesNotContain(adminDefault, a => a.UserId == adminB.Id);
        Assert.DoesNotContain(adminDefault, a => a.UserId == superAdmin.Id);

        List<AssigneeOptionDto> superDefault = (await superClient.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{teamA.Id}/assignees", JsonOptions))!;
        Assert.Contains(superDefault, a => a.UserId == adminA.Id);
        Assert.DoesNotContain(superDefault, a => a.UserId == adminB.Id);
        Assert.DoesNotContain(superDefault, a => a.UserId == superAdmin.Id);

        List<AssigneeOptionDto> leadDefault = (await leadClient.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{teamA.Id}/assignees", JsonOptions))!;
        Assert.DoesNotContain(leadDefault, a => a.UserId == adminA.Id);
        Assert.DoesNotContain(leadDefault, a => a.UserId == adminB.Id);
        Assert.DoesNotContain(leadDefault, a => a.UserId == superAdmin.Id);

        List<AssigneeOptionDto> memberDefault = (await memberClient.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{teamA.Id}/assignees", JsonOptions))!;
        Assert.DoesNotContain(memberDefault, a => a.UserId == adminA.Id);
        Assert.DoesNotContain(memberDefault, a => a.UserId == adminB.Id);
        Assert.DoesNotContain(memberDefault, a => a.UserId == superAdmin.Id);

        // ?forFilter=true: all participants receive owning Admin, never SuperAdmin or cross-Admin
        foreach (HttpClient client in new[] { adminClient, superClient, leadClient, memberClient })
        {
            List<AssigneeOptionDto> filterList = (await client.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{teamA.Id}/assignees?forFilter=true", JsonOptions))!;
            Assert.Contains(filterList, a => a.UserId == adminA.Id && a.RoleLabel == "Admin");
            Assert.DoesNotContain(filterList, a => a.UserId == adminB.Id);
            Assert.DoesNotContain(filterList, a => a.UserId == superAdmin.Id);
        }

        // Inactive owning Admin is excluded from default and ?forFilter=true assignee lists
        List<AssigneeOptionDto> inactiveAdminDefault = (await superClient.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{inactiveTeam.Id}/assignees", JsonOptions))!;
        Assert.DoesNotContain(inactiveAdminDefault, a => a.UserId == inactiveAdmin.Id);
        foreach (HttpClient client in new[] { superClient, inactiveLeadClient })
        {
            List<AssigneeOptionDto> inactiveFilterList = (await client.GetFromJsonAsync<List<AssigneeOptionDto>>($"/api/teams/{inactiveTeam.Id}/assignees?forFilter=true", JsonOptions))!;
            Assert.DoesNotContain(inactiveFilterList, a => a.UserId == inactiveAdmin.Id);
        }

        // Cross-Admin Admin target is rejected (422) for SuperAdmin, owning Admin, and TeamLead on POST
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "Cross admin task", Priority = TaskPriority.Low, AssigneeId = adminB.Id }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "Cross admin task", Priority = TaskPriority.Low, AssigneeId = adminB.Id }, adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "Cross admin task", Priority = TaskPriority.Low, AssigneeId = adminB.Id }, leadCsrf)).StatusCode);

        // Inactive owning Admin is rejected (422) on POST and PUT
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, $"/api/teams/{inactiveTeam.Id}/tasks",
                new CreateTaskRequest { Title = "Inactive admin task", Priority = TaskPriority.Low, AssigneeId = inactiveAdmin.Id }, superCsrf)).StatusCode);
        HttpResponseMessage inactiveTeamTaskResp = await PostWithCsrfAsync(superClient, $"/api/teams/{inactiveTeam.Id}/tasks",
            new CreateTaskRequest { Title = "Inactive team unassigned task", Priority = TaskPriority.Low, AssigneeId = null }, superCsrf);
        Assert.Equal(HttpStatusCode.Created, inactiveTeamTaskResp.StatusCode);
        TaskDto inactiveTeamTask = (await inactiveTeamTaskResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{inactiveTeam.Id}/tasks/{inactiveTeamTask.Id}",
                new UpdateTaskRequest { Title = "Assign inactive admin", Priority = TaskPriority.Low, AssigneeId = inactiveAdmin.Id, RowVersion = inactiveTeamTask.RowVersion }, superCsrf)).StatusCode);

        // SuperAdmin is rejected (422) for ALL callers on POST
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "SA task", Priority = TaskPriority.Low, AssigneeId = superAdmin.Id }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "SA task", Priority = TaskPriority.Low, AssigneeId = superAdmin.Id }, adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "SA task", Priority = TaskPriority.Low, AssigneeId = superAdmin.Id }, leadCsrf)).StatusCode);

        // TeamLead cannot assign to Admin (422); Admin and SuperAdmin can (201)
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks",
                new CreateTaskRequest { Title = "Admin task", Priority = TaskPriority.Low, AssigneeId = adminA.Id }, leadCsrf)).StatusCode);

        HttpResponseMessage adminCreateResp = await PostWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks",
            new CreateTaskRequest { Title = "Owned by Admin", Priority = TaskPriority.Medium, AssigneeId = adminA.Id }, adminCsrf);
        Assert.Equal(HttpStatusCode.Created, adminCreateResp.StatusCode);
        TaskDto adminTask = (await adminCreateResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        HttpResponseMessage superCreateResp = await PostWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks",
            new CreateTaskRequest { Title = "Created by SA for Admin", Priority = TaskPriority.Low, AssigneeId = adminA.Id }, superCsrf);
        Assert.Equal(HttpStatusCode.Created, superCreateResp.StatusCode);

        // SuperAdmin and cross-Admin rejected (422) on PUT; TeamLead reassigning Member task to Admin rejected (422)
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
                new UpdateTaskRequest { Title = "SA assign", Priority = TaskPriority.Medium, AssigneeId = superAdmin.Id, RowVersion = adminTask.RowVersion }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
                new UpdateTaskRequest { Title = "SA assign", Priority = TaskPriority.Medium, AssigneeId = superAdmin.Id, RowVersion = adminTask.RowVersion }, adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
                new UpdateTaskRequest { Title = "SA assign", Priority = TaskPriority.Medium, AssigneeId = superAdmin.Id, RowVersion = adminTask.RowVersion }, leadCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
                new UpdateTaskRequest { Title = "Cross admin assign", Priority = TaskPriority.Medium, AssigneeId = adminB.Id, RowVersion = adminTask.RowVersion }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
                new UpdateTaskRequest { Title = "Cross admin assign", Priority = TaskPriority.Medium, AssigneeId = adminB.Id, RowVersion = adminTask.RowVersion }, adminCsrf)).StatusCode);

        HttpResponseMessage memberTaskResp = await PostWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks",
            new CreateTaskRequest { Title = "Member task", Priority = TaskPriority.Low, AssigneeId = memberA.Id }, leadCsrf);
        Assert.Equal(HttpStatusCode.Created, memberTaskResp.StatusCode);
        TaskDto memberTask = (await memberTaskResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{memberTask.Id}",
                new UpdateTaskRequest { Title = "Escalate", Priority = TaskPriority.Low, AssigneeId = adminA.Id, RowVersion = memberTask.RowVersion }, leadCsrf)).StatusCode);

        // TeamLead can edit title of unchanged Admin-assigned task (200)
        HttpResponseMessage editAdminTaskResp = await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{adminTask.Id}",
            new UpdateTaskRequest { Title = "Owned by Admin v2", Priority = TaskPriority.Medium, AssigneeId = adminA.Id, RowVersion = adminTask.RowVersion }, leadCsrf);
        Assert.Equal(HttpStatusCode.OK, editAdminTaskResp.StatusCode);
        TaskDto editedAdminTask = (await editAdminTaskResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Equal(adminA.Id, editedAdminTask.AssigneeId);

        // Stale rowVersion checked BEFORE assignee validation (409, not 422)
        Assert.Equal(HttpStatusCode.Conflict,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{memberTask.Id}",
                new UpdateTaskRequest { Title = "Stale", Priority = TaskPriority.Low, AssigneeId = adminA.Id, RowVersion = new byte[8] }, leadCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{editedAdminTask.Id}",
                new UpdateTaskRequest { Title = "Stale admin task", Priority = TaskPriority.Medium, AssigneeId = superAdmin.Id, RowVersion = new byte[8] }, leadCsrf)).StatusCode);

        // TeamLead can reassign Admin-assigned task away to Member (200) or null (200)
        HttpResponseMessage toMemberResp = await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{editedAdminTask.Id}",
            new UpdateTaskRequest { Title = "Now Member", Priority = TaskPriority.Medium, AssigneeId = memberA.Id, RowVersion = editedAdminTask.RowVersion }, leadCsrf);
        Assert.Equal(HttpStatusCode.OK, toMemberResp.StatusCode);
        TaskDto toMemberTask = (await toMemberResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        HttpResponseMessage toNullResp = await PutWithCsrfAsync(leadClient, $"/api/teams/{teamA.Id}/tasks/{toMemberTask.Id}",
            new UpdateTaskRequest { Title = "Now Unassigned", Priority = TaskPriority.Medium, AssigneeId = null, RowVersion = toMemberTask.RowVersion }, leadCsrf);
        Assert.Equal(HttpStatusCode.OK, toNullResp.StatusCode);
        TaskDto toNullTask = (await toNullResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;
        Assert.Null(toNullTask.AssigneeId);

        // Admin and SuperAdmin can reassign back to owning Admin (200)
        HttpResponseMessage adminReassignResp = await PutWithCsrfAsync(adminClient, $"/api/teams/{teamA.Id}/tasks/{toNullTask.Id}",
            new UpdateTaskRequest { Title = "Back to Admin", Priority = TaskPriority.Medium, AssigneeId = adminA.Id, RowVersion = toNullTask.RowVersion }, adminCsrf);
        Assert.Equal(HttpStatusCode.OK, adminReassignResp.StatusCode);
        TaskDto adminReassignedTask = (await adminReassignResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        HttpResponseMessage superToNullResp = await PutWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks/{adminReassignedTask.Id}",
            new UpdateTaskRequest { Title = "SA Unassign", Priority = TaskPriority.Medium, AssigneeId = null, RowVersion = adminReassignedTask.RowVersion }, superCsrf);
        Assert.Equal(HttpStatusCode.OK, superToNullResp.StatusCode);
        TaskDto superUnassignedTask = (await superToNullResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        Assert.Equal(HttpStatusCode.OK,
            (await PutWithCsrfAsync(superClient, $"/api/teams/{teamA.Id}/tasks/{superUnassignedTask.Id}",
                new UpdateTaskRequest { Title = "SA to Admin", Priority = TaskPriority.Medium, AssigneeId = adminA.Id, RowVersion = superUnassignedTask.RowVersion }, superCsrf)).StatusCode);
    }

    private HttpClient CreateClient()
    {
        int next = Interlocked.Increment(ref _ipCounter);
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        client.DefaultRequestHeaders.Add("X-Test-Ip", $"10.3.{(next / 250) % 250}.{next % 250 + 1}");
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

    private static HttpRequestMessage CreateJsonRequest<T>(HttpMethod method, string url, T body, string csrf)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        req.Content = JsonContent.Create(body, options: JsonOptions);
        return req;
    }

    private static async Task<HttpResponseMessage> PostWithCsrfAsync<T>(HttpClient client, string url, T body, string csrf)
    {
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Post, url, body, csrf);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PutWithCsrfAsync<T>(HttpClient client, string url, T body, string csrf)
    {
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Put, url, body, csrf);
        return await client.SendAsync(req);
    }

    private static async Task<HttpResponseMessage> PatchWithCsrfAsync<T>(HttpClient client, string url, T body, string csrf)
    {
        using HttpRequestMessage req = CreateJsonRequest(HttpMethod.Patch, url, body, csrf);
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
        bool isActive = true,
        string? emailPrefix = null)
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

        string prefix = emailPrefix ?? role.ToString().ToLowerInvariant();
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"{prefix}-{UniqueSuffix()}@example.com",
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
        TaskPriority priority,
        string? title = null,
        string? description = null,
        DateTimeOffset? dueDate = null,
        bool deleted = false)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        DateTimeOffset now = DateTimeOffset.UtcNow;
        var task = new TaskItem
        {
            Id = Guid.CreateVersion7(),
            AdminId = adminId,
            TeamId = teamId,
            Title = title ?? $"Task-{UniqueSuffix()}",
            Description = description,
            Status = status,
            Priority = priority,
            AssigneeId = assigneeId,
            CreatedById = adminId,
            DueDate = dueDate,
            CreatedAt = now,
            UpdatedAt = now,
            DeletedAt = deleted ? now : null,
            DeletedById = deleted ? adminId : null
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..10];
    }
}

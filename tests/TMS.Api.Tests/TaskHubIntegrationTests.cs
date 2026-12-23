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
using TMS.Api.DTOs.Auth;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Tasks;
using TMS.Api.DTOs.Teams;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class TaskHubIntegrationTests : IAsyncLifetime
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
    private int _ipCounter = 80;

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
    public async Task Negotiate_EnforcesAuthCsrfAndMustChangePassword()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-neg");

        using HttpClient anonClient = CreateClient();
        HttpResponseMessage anonResp = await anonClient.PostAsync("/hubs/tasks/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, anonResp.StatusCode);

        using HttpClient authClient = CreateClient();
        await LoginAsync(authClient, admin.Email, "ValidPass1!");
        HttpResponseMessage noCsrfResp = await authClient.PostAsync("/hubs/tasks/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.BadRequest, noCsrfResp.StatusCode);

        string adminCsrf = await FetchAntiforgeryAsync(authClient);
        using var okReq = new HttpRequestMessage(HttpMethod.Post, "/hubs/tasks/negotiate?negotiateVersion=1");
        okReq.Headers.Add("X-CSRF-TOKEN", adminCsrf);
        HttpResponseMessage authResp = await authClient.SendAsync(okReq);
        Assert.Equal(HttpStatusCode.OK, authResp.StatusCode);

        User forcedUser = await SeedUserAsync(
            "ValidPass1!",
            SystemRole.Admin,
            mustChangePassword: true,
            emailPrefix: "hub-neg-mcp");
        using HttpClient mcpClient = CreateClient();
        await LoginAsync(mcpClient, forcedUser.Email, "ValidPass1!");
        string mcpCsrf = await FetchAntiforgeryAsync(mcpClient);
        using var mcpReq = new HttpRequestMessage(HttpMethod.Post, "/hubs/tasks/negotiate?negotiateVersion=1");
        mcpReq.Headers.Add("X-CSRF-TOKEN", mcpCsrf);
        HttpResponseMessage mcpResp = await mcpClient.SendAsync(mcpReq);
        Assert.Equal(HttpStatusCode.Forbidden, mcpResp.StatusCode);
        string mcpBody = await mcpResp.Content.ReadAsStringAsync();
        Assert.Contains("PASSWORD_CHANGE_REQUIRED", mcpBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Logout_AbortsActiveConnectionServerSide()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-logout");
        using HttpClient client = CreateClient();
        await LoginAsync(client, admin.Email, "ValidPass1!");
        string csrf = await FetchAntiforgeryAsync(client);
        string cookieHeader = await GetCookieHeaderAsync(client);

        await using HubTestConnection? conn = await ConnectHubAsync(cookieHeader);
        Assert.NotNull(conn);

        using var logoutReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logoutReq.Headers.Add("X-CSRF-TOKEN", csrf);
        HttpResponseMessage logoutResp = await client.SendAsync(logoutReq);
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);

        bool closed = await conn!.WaitForCloseAsync(TimeSpan.FromSeconds(5));
        Assert.True(closed);
    }

    [Fact]
    public async Task Connect_UnauthenticatedOrMustChangePassword_IsRejectedOrAborted()
    {
        WebSocketClient wsClient = _factory.Server.CreateWebSocketClient();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using WebSocket unauthSocket = await wsClient.ConnectAsync(
                new Uri("wss://localhost/hubs/tasks"),
                CancellationToken.None);
        });

        User forcedUser = await SeedUserAsync(
            "ValidPass1!",
            SystemRole.Admin,
            mustChangePassword: true,
            emailPrefix: "hub-mcp");

        using HttpClient client = CreateClient();
        await LoginAsync(client, forcedUser.Email, "ValidPass1!");
        string cookieHeader = await GetCookieHeaderAsync(client);

        await using HubTestConnection? conn = await ConnectHubAsync(cookieHeader, expectClose: true);
        if (conn != null)
        {
            bool closed = await conn.WaitForCloseAsync(TimeSpan.FromSeconds(5));
            Assert.True(closed);
        }
    }

    [Fact]
    public async Task TaskEvents_EnforceIsolation_StringEnums_AndSkipNoOpStatus()
    {
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-aa");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-ab");
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "hub-sa");
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "hub-ma");

        Team teamA = await SeedTeamAsync(adminA.Id, $"TeamA-{UniqueSuffix()}");
        Team teamB = await SeedTeamAsync(adminB.Id, $"TeamB-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);

        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        using HttpClient adminBClient = CreateClient();
        await LoginAsync(adminBClient, adminB.Email, "ValidPass1!");
        using HttpClient superClient = CreateClient();
        await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        string memberCsrf = await LoginAsync(memberClient, memberA.Email, "ValidPass1!");

        await using HubTestConnection adminASock = (await ConnectHubAsync(await GetCookieHeaderAsync(adminAClient)))!;
        await using HubTestConnection adminBSock = (await ConnectHubAsync(await GetCookieHeaderAsync(adminBClient)))!;
        await using HubTestConnection superSock = (await ConnectHubAsync(await GetCookieHeaderAsync(superClient)))!;
        await using HubTestConnection memberSock = (await ConnectHubAsync(await GetCookieHeaderAsync(memberClient)))!;

        // SignalR sends the handshake response before OnConnectedAsync finishes Groups.AddToGroupAsync
        await WaitForTeamSubscriptionAsync(adminA.Id, teamA.Id, TimeSpan.FromSeconds(5));
        await WaitForTeamSubscriptionAsync(superAdmin.Id, teamA.Id, TimeSpan.FromSeconds(5));
        await WaitForTeamSubscriptionAsync(memberA.Id, teamA.Id, TimeSpan.FromSeconds(5));

        HttpRequestMessage createReq = BuildJsonRequest(
            HttpMethod.Post,
            $"/api/teams/{teamA.Id}/tasks",
            adminACsrf,
            new CreateTaskRequest
            {
                Title = "Live Task",
                Priority = TaskPriority.Medium,
                AssigneeId = memberA.Id
            });
        HttpResponseMessage createResp = await adminAClient.SendAsync(createReq);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        TaskDto created = (await createResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        JsonElement adminAEv = await adminASock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        JsonElement memberEv = await memberSock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        JsonElement superEv = await superSock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));

        JsonElement createdPayload = adminAEv.GetProperty("arguments")[0];
        Assert.Equal(created.Id, createdPayload.GetProperty("id").GetGuid());
        Assert.Equal("ToDo", createdPayload.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.String, createdPayload.GetProperty("status").ValueKind);
        Assert.Equal("Medium", createdPayload.GetProperty("priority").GetString());
        Assert.Equal(JsonValueKind.String, createdPayload.GetProperty("priority").ValueKind);
        Assert.Equal(created.Id, memberEv.GetProperty("arguments")[0].GetProperty("id").GetGuid());
        Assert.Equal(created.Id, superEv.GetProperty("arguments")[0].GetProperty("id").GetGuid());

        // Cross-Admin isolation: Admin B must not receive Admin A's event
        bool adminBReceived = await adminBSock.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350));
        Assert.False(adminBReceived);

        // No-op status update must NOT emit TaskUpdated
        HttpRequestMessage noopReq = BuildJsonRequest(
            HttpMethod.Patch,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}/status",
            memberCsrf,
            new UpdateTaskStatusRequest
            {
                Status = WorkStatus.ToDo,
                RowVersion = created.RowVersion
            });
        HttpResponseMessage noopResp = await memberClient.SendAsync(noopReq);
        Assert.Equal(HttpStatusCode.OK, noopResp.StatusCode);
        Assert.False(await adminASock.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350)));

        // Real status update MUST emit TaskUpdated with fresh rowVersion and string enums
        HttpRequestMessage statusReq = BuildJsonRequest(
            HttpMethod.Patch,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}/status",
            memberCsrf,
            new UpdateTaskStatusRequest
            {
                Status = WorkStatus.InProgress,
                RowVersion = created.RowVersion
            });
        HttpResponseMessage statusResp = await memberClient.SendAsync(statusReq);
        Assert.Equal(HttpStatusCode.OK, statusResp.StatusCode);
        TaskDto statusUpdated = (await statusResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        JsonElement statusEv = await adminASock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        JsonElement statusPayload = statusEv.GetProperty("arguments")[0];
        Assert.Equal("InProgress", statusPayload.GetProperty("status").GetString());
        Assert.Equal(Convert.ToBase64String(statusUpdated.RowVersion), statusPayload.GetProperty("rowVersion").GetString());
        Assert.NotEqual(Convert.ToBase64String(created.RowVersion), statusPayload.GetProperty("rowVersion").GetString());

        JsonElement memberStatusEv = await memberSock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        Assert.Equal("InProgress", memberStatusEv.GetProperty("arguments")[0].GetProperty("status").GetString());

        // PUT update emits TaskUpdated
        HttpRequestMessage putReq = BuildJsonRequest(
            HttpMethod.Put,
            $"/api/teams/{teamA.Id}/tasks/{created.Id}",
            adminACsrf,
            new UpdateTaskRequest
            {
                Title = "Live Task Updated",
                Priority = TaskPriority.High,
                AssigneeId = memberA.Id,
                RowVersion = statusUpdated.RowVersion
            });
        HttpResponseMessage putResp = await adminAClient.SendAsync(putReq);
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);
        TaskDto putUpdated = (await putResp.Content.ReadFromJsonAsync<TaskDto>(JsonOptions))!;

        JsonElement putEv = await memberSock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        Assert.Equal("Live Task Updated", putEv.GetProperty("arguments")[0].GetProperty("title").GetString());
        Assert.Equal("High", putEv.GetProperty("arguments")[0].GetProperty("priority").GetString());
        Assert.Equal(Convert.ToBase64String(putUpdated.RowVersion), putEv.GetProperty("arguments")[0].GetProperty("rowVersion").GetString());
    }

    [Fact]
    public async Task RemoveTeamMember_EvictsFromRemovedTeamOnly_AndBroadcastsFreshTaskUpdated()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-rm-a");
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "hub-rm-m");

        Team team1 = await SeedTeamAsync(admin.Id, $"RmTeam1-{UniqueSuffix()}");
        Team team2 = await SeedTeamAsync(admin.Id, $"RmTeam2-{UniqueSuffix()}");
        await SeedMembershipAsync(team1.Id, member.Id, TeamRole.Member);
        await SeedMembershipAsync(team2.Id, member.Id, TeamRole.Member);

        TaskItem openTask = await SeedTaskAsync(admin.Id, team1.Id, member.Id, WorkStatus.InProgress, TaskPriority.Medium);
        byte[] oldRowVersion = openTask.RowVersion;

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, admin.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        await LoginAsync(memberClient, member.Email, "ValidPass1!");

        await using HubTestConnection adminSock = (await ConnectHubAsync(await GetCookieHeaderAsync(adminClient)))!;
        await using HubTestConnection memberSock = (await ConnectHubAsync(await GetCookieHeaderAsync(memberClient)))!;

        HttpRequestMessage removeReq = new HttpRequestMessage(HttpMethod.Delete, $"/api/teams/{team1.Id}/members/{member.Id}");
        removeReq.Headers.Add("X-CSRF-TOKEN", adminCsrf);
        HttpResponseMessage removeResp = await adminClient.SendAsync(removeReq);
        Assert.Equal(HttpStatusCode.NoContent, removeResp.StatusCode);

        JsonElement adminEv = await adminSock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        JsonElement payload = adminEv.GetProperty("arguments")[0];
        Assert.Equal(openTask.Id, payload.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("assigneeId").ValueKind);
        Assert.NotEqual(Convert.ToBase64String(oldRowVersion), payload.GetProperty("rowVersion").GetString());

        // Removed user must NOT receive TaskUpdated for team1
        Assert.False(await memberSock.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350)));

        // Removed user MUST still receive events for team2
        HttpRequestMessage team2Req = BuildJsonRequest(
            HttpMethod.Post,
            $"/api/teams/{team2.Id}/tasks",
            adminCsrf,
            new CreateTaskRequest
            {
                Title = "Team2 Alive",
                Priority = TaskPriority.Low
            });
        Assert.Equal(HttpStatusCode.Created, (await adminClient.SendAsync(team2Req)).StatusCode);

        JsonElement memberTeam2Ev = await memberSock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        Assert.Equal(team2.Id, memberTeam2Ev.GetProperty("arguments")[0].GetProperty("teamId").GetGuid());
    }

    [Fact]
    public async Task ReassignOrphanedTeam_EvictsOldScopeAddsNewAdmin_AndBroadcastsActiveOnly()
    {
        User superAdmin = await SeedUserAsync("ValidPass1!", SystemRole.SuperAdmin, emailPrefix: "hub-re-sa");
        User oldAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-re-old");
        User newAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-re-new");
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, oldAdmin.Id, emailPrefix: "hub-re-m");

        Team team = await SeedTeamAsync(oldAdmin.Id, $"ReTeam-{UniqueSuffix()}");
        await SeedMembershipAsync(team.Id, member.Id, TeamRole.Member);
        TaskItem activeTask = await SeedTaskAsync(oldAdmin.Id, team.Id, member.Id, WorkStatus.ToDo, TaskPriority.High);
        TaskItem deletedTask = await SeedTaskAsync(oldAdmin.Id, team.Id, member.Id, WorkStatus.ToDo, TaskPriority.Low, deleted: true);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        using HttpClient oldAdminClient = CreateClient();
        await LoginAsync(oldAdminClient, oldAdmin.Email, "ValidPass1!");
        using HttpClient newAdminClient = CreateClient();
        await LoginAsync(newAdminClient, newAdmin.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        await LoginAsync(memberClient, member.Email, "ValidPass1!");

        await using HubTestConnection superSock = (await ConnectHubAsync(await GetCookieHeaderAsync(superClient)))!;
        await using HubTestConnection oldAdminSock = (await ConnectHubAsync(await GetCookieHeaderAsync(oldAdminClient)))!;
        await using HubTestConnection newAdminSock = (await ConnectHubAsync(await GetCookieHeaderAsync(newAdminClient)))!;
        await using HubTestConnection memberSock = (await ConnectHubAsync(await GetCookieHeaderAsync(memberClient)))!;

        HttpRequestMessage reassignReq = BuildJsonRequest(
            HttpMethod.Post,
            $"/api/super-admin/teams/{team.Id}/reassign",
            superCsrf,
            new ReassignTeamRequest { TargetAdminId = newAdmin.Id });
        HttpResponseMessage reassignResp = await superClient.SendAsync(reassignReq);
        Assert.Equal(HttpStatusCode.OK, reassignResp.StatusCode);

        JsonElement newAdminEv = await newAdminSock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        JsonElement superEv = await superSock.ReceiveInvocationAsync("TaskUpdated", TimeSpan.FromSeconds(5));
        Assert.Equal(activeTask.Id, newAdminEv.GetProperty("arguments")[0].GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, newAdminEv.GetProperty("arguments")[0].GetProperty("assigneeId").ValueKind);
        Assert.Equal(activeTask.Id, superEv.GetProperty("arguments")[0].GetProperty("id").GetGuid());

        // Soft-deleted task must never be broadcast
        Assert.False(await newAdminSock.HasInvocationForTaskAsync(deletedTask.Id, TimeSpan.FromMilliseconds(350)));
        Assert.False(await oldAdminSock.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350)));
        Assert.False(await memberSock.HasAnyInvocationAsync(TimeSpan.FromMilliseconds(350)));
    }

    [Fact]
    public async Task CreateTeamAndUpsertMember_SyncActiveConnectionsToNewGroup()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-ct-a");
        User member = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "hub-ct-m");

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, admin.Email, "ValidPass1!");
        using HttpClient memberClient = CreateClient();
        await LoginAsync(memberClient, member.Email, "ValidPass1!");

        await using HubTestConnection adminSock = (await ConnectHubAsync(await GetCookieHeaderAsync(adminClient)))!;
        await using HubTestConnection memberSock = (await ConnectHubAsync(await GetCookieHeaderAsync(memberClient)))!;

        HttpRequestMessage teamReq = BuildJsonRequest(
            HttpMethod.Post,
            "/api/teams",
            adminCsrf,
            new CreateTeamRequest { Name = $"LiveNew-{UniqueSuffix()}" });
        HttpResponseMessage teamResp = await adminClient.SendAsync(teamReq);
        Assert.Equal(HttpStatusCode.Created, teamResp.StatusCode);
        TeamDto createdTeam = (await teamResp.Content.ReadFromJsonAsync<TeamDto>(JsonOptions))!;

        HttpRequestMessage memberReq = BuildJsonRequest(
            HttpMethod.Put,
            $"/api/teams/{createdTeam.Id}/members/{member.Id}",
            adminCsrf,
            new UpsertTeamMemberRequest { Role = TeamRole.Member });
        Assert.Equal(HttpStatusCode.OK, (await adminClient.SendAsync(memberReq)).StatusCode);

        HttpRequestMessage taskReq = BuildJsonRequest(
            HttpMethod.Post,
            $"/api/teams/{createdTeam.Id}/tasks",
            adminCsrf,
            new CreateTaskRequest
            {
                Title = "First Task",
                Priority = TaskPriority.Low,
                AssigneeId = member.Id
            });
        Assert.Equal(HttpStatusCode.Created, (await adminClient.SendAsync(taskReq)).StatusCode);

        JsonElement adminEv = await adminSock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        JsonElement memberEv = await memberSock.ReceiveInvocationAsync("TaskCreated", TimeSpan.FromSeconds(5));
        Assert.Equal(createdTeam.Id, adminEv.GetProperty("arguments")[0].GetProperty("teamId").GetGuid());
        Assert.Equal(createdTeam.Id, memberEv.GetProperty("arguments")[0].GetProperty("teamId").GetGuid());
    }

    [Fact]
    public async Task PasswordChangesAndResets_AbortActiveWebSocketConnections()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hub-pw-a");
        User member1 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "hub-pw-m1");
        User member2 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, admin.Id, emailPrefix: "hub-pw-m2");

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, admin.Email, "ValidPass1!");
        using HttpClient m1Client = CreateClient();
        string m1Csrf = await LoginAsync(m1Client, member1.Email, "ValidPass1!");
        using HttpClient m2Client = CreateClient();
        await LoginAsync(m2Client, member2.Email, "ValidPass1!");

        await using HubTestConnection m1Sock = (await ConnectHubAsync(await GetCookieHeaderAsync(m1Client)))!;
        await using HubTestConnection m2Sock = (await ConnectHubAsync(await GetCookieHeaderAsync(m2Client)))!;

        // 1. AdminResetPassword aborts member2's connection
        HttpRequestMessage adminResetReq = BuildJsonRequest(
            HttpMethod.Post,
            $"/api/users/{member2.Id}/reset-password",
            adminCsrf,
            new AdminResetPasswordRequest { NewPassword = "NewPass1!" });
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.SendAsync(adminResetReq)).StatusCode);
        Assert.True(await m2Sock.WaitForCloseAsync(TimeSpan.FromSeconds(5)));

        // 2. ChangePassword aborts member1's old connection
        HttpRequestMessage changeReq = BuildJsonRequest(
            HttpMethod.Post,
            "/api/auth/change-password",
            m1Csrf,
            new ChangePasswordRequest
            {
                CurrentPassword = "ValidPass1!",
                NewPassword = "ChangedPass1!"
            });
        Assert.Equal(HttpStatusCode.NoContent, (await m1Client.SendAsync(changeReq)).StatusCode);
        Assert.True(await m1Sock.WaitForCloseAsync(TimeSpan.FromSeconds(5)));

        // 3. Forgot/Verify/ResetPassword aborts active connection
        using HttpClient m1NewClient = CreateClient();
        await LoginAsync(m1NewClient, member1.Email, "ChangedPass1!");
        await using HubTestConnection m1ResetSock = (await ConnectHubAsync(await GetCookieHeaderAsync(m1NewClient)))!;

        using HttpClient anonClient = CreateClient();
        string anonCsrf = await FetchAntiforgeryAsync(anonClient);
        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        HttpRequestMessage forgotReq = BuildJsonRequest(
            HttpMethod.Post,
            "/api/auth/forgot-password",
            anonCsrf,
            new ForgotPasswordRequest { Email = member1.Email });
        Assert.Equal(HttpStatusCode.OK, (await anonClient.SendAsync(forgotReq)).StatusCode);

        FakeEmailSender.SentEmail sentEmail = await emailTask;
        string otp = sentEmail.OtpCode;
        Assert.False(string.IsNullOrWhiteSpace(otp));

        HttpRequestMessage verifyReq = BuildJsonRequest(
            HttpMethod.Post,
            "/api/auth/verify-reset-otp",
            anonCsrf,
            new VerifyResetOtpRequest { Email = member1.Email, Otp = otp });
        HttpResponseMessage verifyResp = await anonClient.SendAsync(verifyReq);
        Assert.Equal(HttpStatusCode.OK, verifyResp.StatusCode);
        using JsonDocument verifyDoc = JsonDocument.Parse(await verifyResp.Content.ReadAsStringAsync());
        string resetToken = verifyDoc.RootElement.GetProperty("resetToken").GetString()!;

        HttpRequestMessage resetReq = BuildJsonRequest(
            HttpMethod.Post,
            "/api/auth/reset-password",
            anonCsrf,
            new ResetPasswordRequest
            {
                Email = member1.Email,
                ResetToken = resetToken,
                NewPassword = "ResetPass2!"
            });
        Assert.Equal(HttpStatusCode.NoContent, (await anonClient.SendAsync(resetReq)).StatusCode);
        Assert.True(await m1ResetSock.WaitForCloseAsync(TimeSpan.FromSeconds(5)));
    }

    private HttpClient CreateClient()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        int ipOctet = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add("X-Test-Ip", $"10.4.0.{ipOctet}");
        return client;
    }

    private static async Task<string> FetchAntiforgeryAsync(HttpClient client)
    {
        HttpResponseMessage resp = await client.GetAsync("/api/auth/antiforgery");
        resp.EnsureSuccessStatusCode();
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        string csrf = await FetchAntiforgeryAsync(client);
        HttpRequestMessage req = BuildJsonRequest(
            HttpMethod.Post,
            "/api/auth/login",
            csrf,
            new LoginRequest { Email = email, Password = password });
        HttpResponseMessage resp = await client.SendAsync(req);
        resp.EnsureSuccessStatusCode();

        if (resp.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? setCookies))
        {
            var pairs = new List<string>();
            foreach (string raw in setCookies)
            {
                pairs.Add(raw.Split(';', 2)[0]);
            }

            _authCookies[client] = string.Join("; ", pairs);
        }

        return await FetchAntiforgeryAsync(client);
    }

    private Task<string> GetCookieHeaderAsync(HttpClient client)
    {
        _authCookies.TryGetValue(client, out string? cookieHeader);
        return Task.FromResult(cookieHeader ?? string.Empty);
    }

    private async Task<HubTestConnection?> ConnectHubAsync(string cookieHeader, bool expectClose = false)
    {
        WebSocketClient wsClient = _factory.Server.CreateWebSocketClient();
        wsClient.ConfigureRequest = request =>
        {
            if (!string.IsNullOrWhiteSpace(cookieHeader))
            {
                request.Headers["Cookie"] = cookieHeader;
            }
        };

        try
        {
            WebSocket socket = await wsClient.ConnectAsync(new Uri("wss://localhost/hubs/tasks"), CancellationToken.None);
            var conn = new HubTestConnection(socket);
            HandshakeResult handshake = await conn.SendHandshakeAsync(TimeSpan.FromSeconds(5));
            if (handshake == HandshakeResult.Closed && expectClose)
            {
                await conn.DisposeAsync();
                return null;
            }

            Assert.True(handshake != HandshakeResult.TimedOut, "SignalR JSON handshake timed out.");
            Assert.Equal(HandshakeResult.Succeeded, handshake);
            return conn;
        }
        catch (Exception ex) when (expectClose && (ex is WebSocketException || ex is IOException || ex is InvalidOperationException))
        {
            return null;
        }
    }

    private async Task WaitForTeamSubscriptionAsync(Guid userId, Guid teamId, TimeSpan timeout)
    {
        TMS.Api.Common.Realtime.ConnectionTracker tracker =
            _factory.Services.GetRequiredService<TMS.Api.Common.Realtime.ConnectionTracker>();
        DateTime deadline = DateTime.UtcNow.Add(timeout);

        while (DateTime.UtcNow < deadline)
        {
            if (tracker.GetUserTeamConnectionIds(userId, teamId).Count > 0)
            {
                // Acquiring and releasing the per-team lock ensures Groups.AddToGroupAsync has finished
                SemaphoreSlim teamLock = tracker.GetTeamLock(teamId);
                await teamLock.WaitAsync();
                teamLock.Release();
                return;
            }

            await Task.Delay(25);
        }

        throw new TimeoutException($"User {userId} was not subscribed to team {teamId} within {timeout.TotalSeconds}s.");
    }

    private static HttpRequestMessage BuildJsonRequest<T>(HttpMethod method, string url, string csrf, T body)
    {
        var req = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body, JsonOptions), Encoding.UTF8, "application/json")
        };
        req.Headers.Add("X-CSRF-TOKEN", csrf);
        return req;
    }

    private async Task<User> SeedUserAsync(
        string password,
        SystemRole role,
        Guid? adminId = null,
        bool mustChangePassword = false,
        string emailPrefix = "hub")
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
                existing.IsActive = true;
                existing.MustChangePassword = mustChangePassword;
                existing.SecurityStamp = Guid.NewGuid();
                await db.SaveChangesAsync();
                scope.ServiceProvider.GetRequiredService<TMS.Api.Common.Auth.SecurityStampValidator>().Evict(existing.Id);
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
            IsActive = true,
            MustChangePassword = mustChangePassword,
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
            Title = $"Seed-{UniqueSuffix()}",
            Status = status,
            Priority = priority,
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

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..8];
    }

    private enum HandshakeResult
    {
        Succeeded,
        Closed,
        TimedOut
    }

    private sealed class HubTestConnection : IAsyncDisposable
    {
        private readonly WebSocket _socket;
        private readonly StringBuilder _buffer = new StringBuilder();

        public HubTestConnection(WebSocket socket)
        {
            _socket = socket;
        }

        public async Task<HandshakeResult> SendHandshakeAsync(TimeSpan timeout)
        {
            using var cts = new CancellationTokenSource(timeout);
            byte[] payload = Encoding.UTF8.GetBytes($"{{\"protocol\":\"json\",\"version\":1}}{RecordSeparator}");
            await _socket.SendAsync(payload, WebSocketMessageType.Text, true, cts.Token);

            try
            {
                string? frame = await ReadNextFrameAsync(cts.Token);
                if (frame == null)
                {
                    return HandshakeResult.Closed;
                }

                return frame.Trim() == "{}" ? HandshakeResult.Succeeded : HandshakeResult.Closed;
            }
            catch (Exception ex) when (ex is WebSocketException || ex is IOException)
            {
                return HandshakeResult.Closed;
            }
            catch (OperationCanceledException)
            {
                return HandshakeResult.TimedOut;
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

        public async Task<bool> HasInvocationForTaskAsync(Guid taskId, TimeSpan timeout)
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
                    JsonElement root = doc.RootElement;
                    if (root.TryGetProperty("type", out JsonElement typeProp) && typeProp.GetInt32() == 6)
                    {
                        continue;
                    }

                    if (root.TryGetProperty("arguments", out JsonElement args) &&
                        args.GetArrayLength() > 0 &&
                        args[0].TryGetProperty("id", out JsonElement idProp) &&
                        idProp.GetGuid() == taskId)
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
}

using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.DTOs.Auth;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class HardeningAndVerificationTests : IAsyncLifetime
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
    private int _ipCounter = 160;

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
    public async Task CoveringIndex_ExistsAndIsUsedWithoutKeyLookups()
    {
        User admin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "idx-adm");
        Team team = await SeedTeamAsync(admin.Id, $"IdxTeam-{UniqueSuffix()}");

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var tasks = new List<TaskItem>(220);
            for (int i = 0; i < 220; i++)
            {
                WorkStatus status;
                if (i < 40)
                {
                    status = WorkStatus.ToDo;
                }
                else if (i < 130)
                {
                    status = WorkStatus.InProgress;
                }
                else
                {
                    status = WorkStatus.Done;
                }

                tasks.Add(new TaskItem
                {
                    Id = Guid.CreateVersion7(),
                    AdminId = admin.Id,
                    TeamId = team.Id,
                    Title = $"Plan Task {i}",
                    Status = status,
                    Priority = TaskPriority.Medium,
                    CreatedById = admin.Id,
                    DueDate = DateTimeOffset.UtcNow.AddDays(i % 30),
                    CreatedAt = DateTimeOffset.UtcNow,
                    UpdatedAt = DateTimeOffset.UtcNow
                });
            }

            db.Tasks.AddRange(tasks);
            await db.SaveChangesAsync();
        }

        await using var conn = new SqlConnection(TestConnectionString);
        await conn.OpenAsync();

        // 1. Verify covering index definition, key order, and INCLUDE columns in sys.indexes / sys.index_columns
        await using (var metaCmd = new SqlCommand(
            """
            SELECT i.filter_definition
            FROM sys.indexes i
            WHERE i.object_id = OBJECT_ID('dbo.Tasks')
              AND i.name = 'IX_Tasks_Team_Status_DueDate';
            """,
            conn))
        {
            object? filterObj = await metaCmd.ExecuteScalarAsync();
            Assert.NotNull(filterObj);
            string filter = filterObj!.ToString()!;
            Assert.Contains("DeletedAt", filter, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("IS NULL", filter, StringComparison.OrdinalIgnoreCase);
        }

        var keyColumns = new List<string>();
        var includeColumns = new List<string>();
        await using (var colCmd = new SqlCommand(
            """
            SELECT c.name, ic.is_included_column, ic.key_ordinal
            FROM sys.indexes i
            INNER JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            INNER JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID('dbo.Tasks')
              AND i.name = 'IX_Tasks_Team_Status_DueDate'
            ORDER BY ic.is_included_column ASC, ic.key_ordinal ASC, c.name ASC;
            """,
            conn))
        await using (SqlDataReader reader = await colCmd.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                string name = reader.GetString(0);
                bool isIncluded = reader.GetBoolean(1);
                if (isIncluded)
                {
                    includeColumns.Add(name);
                }
                else
                {
                    keyColumns.Add(name);
                }
            }
        }

        Assert.Equal(["AdminId", "TeamId", "Status", "DueDate"], keyColumns);
        Assert.Contains("Title", includeColumns);
        Assert.Contains("Priority", includeColumns);
        Assert.Contains("AssigneeId", includeColumns);
        Assert.Contains("RowVersion", includeColumns);

        // 2. Verify parameterized SHOWPLAN_XML performs an Index Seek on IX_Tasks_Team_Status_DueDate with zero Key Lookups or Sorts
        await using (var onCmd = new SqlCommand("SET SHOWPLAN_XML ON;", conn))
        {
            await onCmd.ExecuteNonQueryAsync();
        }

        string planXml;
        try
        {
            // Use explicit SQL batch literals (no sp_executesql) so SET SHOWPLAN_XML ON returns the plan row.
            // Use the index hint because the 220-row test table is small enough for SQL Server to prefer a clustered scan.
            await using var queryCmd = new SqlCommand(
                $"""
                SELECT TOP (20) Id, Title, Priority, AssigneeId, RowVersion
                FROM dbo.Tasks WITH (INDEX(IX_Tasks_Team_Status_DueDate))
                WHERE AdminId = '{admin.Id:D}'
                  AND TeamId = '{team.Id:D}'
                  AND Status = N'ToDo'
                  AND DeletedAt IS NULL
                ORDER BY DueDate ASC;
                """,
                conn);
            object? xmlObj = await queryCmd.ExecuteScalarAsync();
            Assert.NotNull(xmlObj);
            planXml = xmlObj!.ToString()!;
        }
        finally
        {
            await using var offCmd = new SqlCommand("SET SHOWPLAN_XML OFF;", conn);
            await offCmd.ExecuteNonQueryAsync();
        }

        XDocument doc = XDocument.Parse(planXml);
        bool usesIndexSeek = doc.Descendants()
            .Where(e => e.Name.LocalName == "RelOp" &&
                        string.Equals(e.Attribute("PhysicalOp")?.Value, "Index Seek", StringComparison.Ordinal))
            .Any(relOp => relOp.Descendants()
                .Any(e => e.Name.LocalName == "Object" &&
                          string.Equals(e.Attribute("Index")?.Value, "[IX_Tasks_Team_Status_DueDate]", StringComparison.Ordinal)));
        bool hasKeyLookup = doc.Descendants()
            .Any(e => e.Name.LocalName == "IndexScan" &&
                      string.Equals(e.Attribute("Lookup")?.Value, "true", StringComparison.OrdinalIgnoreCase));
        bool hasSort = doc.Descendants()
            .Any(e => e.Name.LocalName == "RelOp" &&
                      string.Equals(e.Attribute("PhysicalOp")?.Value, "Sort", StringComparison.Ordinal));

        Assert.True(usesIndexSeek, $"Expected plan to perform Index Seek on IX_Tasks_Team_Status_DueDate. Plan:\n{planXml}");
        Assert.False(hasKeyLookup, $"Expected no Key Lookup in covering index plan. Plan:\n{planXml}");
        Assert.False(hasSort, $"Expected no Sort operator in covering index plan. Plan:\n{planXml}");
    }

    [Fact]
    public async Task ProblemDetailsAndPayloads_MatchRfc9457_AndLeakNoSecretsOrCrossAdminIds()
    {
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hd-aa");
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, emailPrefix: "hd-ab");
        User memberA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, emailPrefix: "hd-ma");
        Team teamA = await SeedTeamAsync(adminA.Id, $"HdTeamA-{UniqueSuffix()}");
        Team teamB = await SeedTeamAsync(adminB.Id, $"HdTeamB-{UniqueSuffix()}");
        await SeedMembershipAsync(teamA.Id, memberA.Id, TeamRole.Member);
        TaskItem doneTaskA = await SeedTaskAsync(adminA.Id, teamA.Id, adminA.Id, WorkStatus.Done, TaskPriority.Low);

        using HttpClient anonClient = CreateClient();
        using HttpClient adminAClient = CreateClient();
        string adminACsrf = await LoginAsync(adminAClient, adminA.Email, "ValidPass1!");
        using HttpClient memberAClient = CreateClient();
        string memberACsrf = await LoginAsync(memberAClient, memberA.Email, "ValidPass1!");

        // 400: Missing CSRF token on POST
        HttpResponseMessage r400 = await adminAClient.PostAsJsonAsync(
            $"/api/teams/{teamA.Id}/tasks",
            new CreateTaskRequest { Title = "No CSRF", Priority = TaskPriority.Low },
            JsonOptions);
        await AssertProblemDetailsNoLeaksAsync(r400, HttpStatusCode.BadRequest, adminB.Id, teamB.Id);

        // 401: Unauthenticated GET /api/teams
        HttpResponseMessage r401 = await anonClient.GetAsync("/api/teams");
        await AssertProblemDetailsNoLeaksAsync(r401, HttpStatusCode.Unauthorized, adminB.Id, teamB.Id);

        // 403: Member deleting task
        using var req403 = new HttpRequestMessage(HttpMethod.Delete, $"/api/teams/{teamA.Id}/tasks/{doneTaskA.Id}");
        req403.Headers.Add("X-CSRF-TOKEN", memberACsrf);
        HttpResponseMessage r403 = await memberAClient.SendAsync(req403);
        await AssertProblemDetailsNoLeaksAsync(r403, HttpStatusCode.Forbidden, adminB.Id, teamB.Id);

        // 404: Cross-Admin team trash lookup
        HttpResponseMessage r404 = await adminAClient.GetAsync($"/api/teams/{teamB.Id}/tasks/trash");
        await AssertProblemDetailsNoLeaksAsync(r404, HttpStatusCode.NotFound, adminB.Id, teamB.Id);

        // 409: Deleting Done task
        using var req409 = new HttpRequestMessage(HttpMethod.Delete, $"/api/teams/{teamA.Id}/tasks/{doneTaskA.Id}");
        req409.Headers.Add("X-CSRF-TOKEN", adminACsrf);
        HttpResponseMessage r409 = await adminAClient.SendAsync(req409);
        await AssertProblemDetailsNoLeaksAsync(r409, HttpStatusCode.Conflict, adminB.Id, teamB.Id);

        // 422: Assigning task to cross-Admin user
        using var req422 = new HttpRequestMessage(HttpMethod.Post, $"/api/teams/{teamA.Id}/tasks")
        {
            Content = JsonContent.Create(
                new CreateTaskRequest { Title = "Bad Assignee", Priority = TaskPriority.Low, AssigneeId = adminB.Id },
                options: JsonOptions)
        };
        req422.Headers.Add("X-CSRF-TOKEN", adminACsrf);
        HttpResponseMessage r422 = await adminAClient.SendAsync(req422);
        await AssertProblemDetailsNoLeaksAsync(r422, HttpStatusCode.UnprocessableEntity, adminB.Id, teamB.Id);

        // Normal 200 payload leak check
        HttpResponseMessage okResp = await adminAClient.GetAsync($"/api/teams/{teamA.Id}/tasks");
        Assert.Equal(HttpStatusCode.OK, okResp.StatusCode);
        string okBody = await okResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", okBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("securityStamp", okBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(adminB.Id.ToString(), okBody, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(teamB.Id.ToString(), okBody, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task AssertProblemDetailsNoLeaksAsync(
        HttpResponseMessage response,
        HttpStatusCode expectedStatus,
        Guid forbiddenAdminId,
        Guid forbiddenTeamId)
    {
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        string body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("passwordHash", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("securityStamp", body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbiddenAdminId.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(forbiddenTeamId.ToString(), body, StringComparison.OrdinalIgnoreCase);

        using JsonDocument doc = JsonDocument.Parse(body);
        Assert.Equal((int)expectedStatus, doc.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("title").GetString()));
    }

    private HttpClient CreateClient()
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            AllowAutoRedirect = false
        });
        int ipOctet = Interlocked.Increment(ref _ipCounter);
        client.DefaultRequestHeaders.Add("X-Test-Client-IP", $"10.3.0.{ipOctet % 250 + 1}");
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
        return await FetchAntiforgeryAsync(client);
    }

    private async Task<string> FetchAntiforgeryAsync(HttpClient client)
    {
        HttpResponseMessage resp = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        using JsonDocument doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("token").GetString()!;
    }

    private async Task<User> SeedUserAsync(
        string password,
        SystemRole role,
        Guid? adminId = null,
        string emailPrefix = "hd")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"{emailPrefix}-{UniqueSuffix()}@example.com",
            PasswordHash = string.Empty,
            Role = role,
            AdminId = adminId,
            IsActive = true,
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
        TaskPriority priority)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var task = new TaskItem
        {
            Id = Guid.CreateVersion7(),
            AdminId = adminId,
            TeamId = teamId,
            Title = "Seed Hardening Task",
            Status = status,
            Priority = priority,
            CreatedById = createdById,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task;
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..8];
    }
}

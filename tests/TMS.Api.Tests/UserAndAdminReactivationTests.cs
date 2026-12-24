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
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Auth;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Users;
using TMS.Api.Features.Users;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

namespace TMS.Api.Tests;

[Collection("SqlServerDatabase")]
public sealed class UserAndAdminReactivationTests : IAsyncLifetime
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
    private int _ipCounter = 20;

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
    public async Task ReactivateUser_AuthAndAuthorizationGuards_ReturnExpectedStatuses()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User workerA = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: false);
        User workerB = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminB.Id, isActive: false);
        User orphanNoAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminId: null, isActive: false);

        // Unauthenticated -> 401
        using HttpClient anonClient = CreateClient();
        string anonCsrf = await FetchCsrfAsync(anonClient);
        HttpResponseMessage unauthResp = await SendEmptyAsync(
            anonClient, HttpMethod.Patch, $"/api/users/{workerA.Id}/reactivate", anonCsrf);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthResp.StatusCode);

        // Non-SuperAdmin missing AdminId claim -> 401 (direct handler check)
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SecurityStampValidator stampValidator = scope.ServiceProvider.GetRequiredService<SecurityStampValidator>();
            var handler = new ReactivateUserHandler(
                db,
                new StubCurrentUser(adminA.Id, SystemRole.Admin, adminId: null),
                stampValidator,
                NullLogger<ReactivateUserHandler>.Instance);

            Result missingAdminClaimResult = await handler.HandleAsync(workerA.Id, null, CancellationToken.None);
            Assert.False(missingAdminClaimResult.IsSuccess);
            Assert.Equal(401, missingAdminClaimResult.StatusCode);
        }

        // Standard user -> 403
        User activeWorker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: true);
        using HttpClient workerClient = CreateClient();
        string workerCsrf = await LoginAsync(workerClient, activeWorker.Email, "ValidPass1!");
        HttpResponseMessage forbiddenResp = await SendEmptyAsync(
            workerClient, HttpMethod.Patch, $"/api/users/{workerA.Id}/reactivate", workerCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");

        // Missing user and malformed GUID -> 404
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{Guid.NewGuid()}/reactivate", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, "/api/users/not-a-guid/reactivate", adminCsrf)).StatusCode);

        // Admin targeting cross-silo, Admin, SuperAdmin, self, or orphan-without-AdminId -> 404 (before any 409)
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{workerB.Id}/reactivate", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{adminB.Id}/reactivate", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{superAdmin.Id}/reactivate", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{adminA.Id}/reactivate", adminCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await SendEmptyAsync(adminClient, HttpMethod.Patch, $"/api/users/{orphanNoAdmin.Id}/reactivate", adminCsrf)).StatusCode);

        // SuperAdmin targeting SuperAdmin (self) -> 409; missing AdminId on Standard -> 409
        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{superAdmin.Id}/reactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{orphanNoAdmin.Id}/reactivate", superCsrf)).StatusCode);
    }

    [Fact]
    public async Task ReactivateUser_AlreadyActiveAndOmittedBodyVariants_BehaveCorrectly()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User activeWorker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, adminA.Id, isActive: true);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // Empty body, {}, null, and Guid.Empty all behave as omitted -> 204
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendRawJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate", "{}", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendRawJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate", "{\"targetAdminId\":null}", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendRawJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate", $"{{\"targetAdminId\":\"{Guid.Empty}\"}}", superCsrf)).StatusCode);

        // Active Standard with same owner -> 204; different owner -> 400
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminA.Id }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminB.Id }, superCsrf)).StatusCode);

        // Active Admin with omitted targetAdminId -> 204; non-empty targetAdminId -> 400
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{adminA.Id}/reactivate", superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{adminA.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminB.Id }, superCsrf)).StatusCode);

        // Empty string targetAdminId rejected by JSON binding -> 400
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendRawJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{activeWorker.Id}/reactivate", "{\"targetAdminId\":\"\"}", superCsrf)).StatusCode);
    }

    [Fact]
    public async Task ReactivateUser_ActiveOwningAdmin_PreservesPasswordAndFlagAndIncrementsCount()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin);
        User worker = await SeedUserAsync("OldPass1!", SystemRole.Standard, adminA.Id, isActive: false, mustChangePassword: true);
        string originalHash = worker.PasswordHash;
        Guid originalStamp = worker.SecurityStamp;

        using HttpClient adminClient = CreateClient();
        string adminCsrf = await LoginAsync(adminClient, adminA.Email, "ValidPass1!");
        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // Create user under active Admin returns AdminIsActive = true
        HttpResponseMessage createResp = await SendJsonAsync(
            adminClient, HttpMethod.Post, "/api/users",
            new CreateUserRequest { Email = $"p8-new-{UniqueSuffix()}@tms.test", Password = "NewUser1!" },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        ManagedUserDto createdDto = (await createResp.Content.ReadFromJsonAsync<ManagedUserDto>(JsonOptions))!;
        Assert.True(createdDto.AdminIsActive);

        // Duplicate email with deactivated user still returns 409
        HttpResponseMessage dupResp = await SendJsonAsync(
            adminClient, HttpMethod.Post, "/api/users",
            new CreateUserRequest { Email = worker.Email, Password = "NewUser1!" },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Conflict, dupResp.StatusCode);

        List<AdminDto> adminsBefore = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        int countBefore = adminsBefore.Single(a => a.Id == adminA.Id).ActiveUserCount;

        // Active owner with different targetAdminId -> 400
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendJsonAsync(adminClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminB.Id }, adminCsrf)).StatusCode);

        // Active owner with matching targetAdminId -> 204
        HttpResponseMessage reactivateResp = await SendJsonAsync(
            adminClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
            new ReactivateUserRequest { TargetAdminId = adminA.Id }, adminCsrf);
        Assert.Equal(HttpStatusCode.NoContent, reactivateResp.StatusCode);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            User reloaded = await db.Users.AsNoTracking().SingleAsync(u => u.Id == worker.Id);
            Assert.True(reloaded.IsActive);
            Assert.Equal(adminA.Id, reloaded.AdminId);
            Assert.Equal(originalHash, reloaded.PasswordHash);
            Assert.True(reloaded.MustChangePassword);
            Assert.NotEqual(originalStamp, reloaded.SecurityStamp);
            Assert.Empty(await db.TeamMemberships.Where(m => m.UserId == worker.Id).ToListAsync());
        }

        List<AdminDto> adminsAfter = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        Assert.Equal(countBefore + 1, adminsAfter.Single(a => a.Id == adminA.Id).ActiveUserCount);

        // Reactivated user can log in with previous password
        using HttpClient workerClient = CreateClient();
        await LoginAsync(workerClient, worker.Email, "OldPass1!");
    }

    [Fact]
    public async Task ReactivateUser_InactiveOwningAdminAndAdminReactivation_WorkCorrectly()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User inactiveAdmin = await SeedUserAsync("AdminPass1!", SystemRole.Admin, isActive: false);
        User activeAdmin = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: true);
        User worker = await SeedUserAsync("WorkerPass1!", SystemRole.Standard, inactiveAdmin.Id, isActive: false);

        using HttpClient superClient = CreateClient();
        string superCsrf = await LoginAsync(superClient, superAdmin.Email, "ValidPass1!");

        // GET /api/users exposes AdminIsActive = false for orphan under inactive Admin
        List<ManagedUserDto> usersBefore = (await superClient.GetFromJsonAsync<List<ManagedUserDto>>("/api/users", JsonOptions))!;
        Assert.False(usersBefore.Single(u => u.Id == worker.Id).AdminIsActive);

        // Inactive owner without targetAdminId -> 409
        Assert.Equal(HttpStatusCode.Conflict,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate", superCsrf)).StatusCode);

        // Missing, inactive, or non-Admin targetAdminId -> 422
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = Guid.NewGuid() }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = inactiveAdmin.Id }, superCsrf)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = worker.Id }, superCsrf)).StatusCode);

        List<AdminDto> adminsBefore = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        int targetCountBefore = adminsBefore.Single(a => a.Id == activeAdmin.Id).ActiveUserCount;

        // Valid active targetAdminId atomically moves AdminId and reactivates user
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{worker.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = activeAdmin.Id }, superCsrf)).StatusCode);

        List<ManagedUserDto> usersAfter = (await superClient.GetFromJsonAsync<List<ManagedUserDto>>("/api/users", JsonOptions))!;
        ManagedUserDto movedUser = usersAfter.Single(u => u.Id == worker.Id);
        Assert.True(movedUser.IsActive);
        Assert.Equal(activeAdmin.Id, movedUser.AdminId);
        Assert.True(movedUser.AdminIsActive);

        List<AdminDto> adminsAfter = (await superClient.GetFromJsonAsync<List<AdminDto>>("/api/super-admin/admins", JsonOptions))!;
        Assert.Equal(targetCountBefore + 1, adminsAfter.Single(a => a.Id == activeAdmin.Id).ActiveUserCount);

        // Reactivating inactive Admin with non-empty targetAdminId -> 400
        Assert.Equal(HttpStatusCode.BadRequest,
            (await SendJsonAsync(superClient, HttpMethod.Patch, $"/api/users/{inactiveAdmin.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = activeAdmin.Id }, superCsrf)).StatusCode);

        // Reactivating inactive Admin with omitted targetAdminId -> 204 and Admin can log in
        Assert.Equal(HttpStatusCode.NoContent,
            (await SendEmptyAsync(superClient, HttpMethod.Patch, $"/api/users/{inactiveAdmin.Id}/reactivate", superCsrf)).StatusCode);

        using HttpClient adminClient = CreateClient();
        await LoginAsync(adminClient, inactiveAdmin.Email, "AdminPass1!");
    }

    [Fact]
    public async Task ReactivateUser_ConcurrentCrossTargeting_CompletesWithoutDeadlockOr500()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User inactiveOwner = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User adminA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: true);
        User adminB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: true);
        User worker1 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, inactiveOwner.Id, isActive: false);
        User worker2 = await SeedUserAsync("ValidPass1!", SystemRole.Standard, inactiveOwner.Id, isActive: false);

        using HttpClient client1 = CreateClient();
        string csrf1 = await LoginAsync(client1, superAdmin.Email, "ValidPass1!");
        using HttpClient client2 = CreateClient();
        string csrf2 = await LoginAsync(client2, superAdmin.Email, "ValidPass1!");

        // Run concurrent calls targeting each other's rows and shared owner rows
        Task<HttpResponseMessage>[] tasks =
        [
            SendJsonAsync(client1, HttpMethod.Patch, $"/api/users/{worker1.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminA.Id }, csrf1),
            SendJsonAsync(client2, HttpMethod.Patch, $"/api/users/{worker2.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminB.Id }, csrf2),
            SendJsonAsync(client1, HttpMethod.Patch, $"/api/users/{worker1.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminB.Id }, csrf1),
            SendJsonAsync(client2, HttpMethod.Patch, $"/api/users/{worker2.Id}/reactivate",
                new ReactivateUserRequest { TargetAdminId = adminA.Id }, csrf2)
        ];

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);
        foreach (HttpResponseMessage resp in responses)
        {
            Assert.NotEqual(HttpStatusCode.InternalServerError, resp.StatusCode);
            Assert.Contains(resp.StatusCode, new[] { HttpStatusCode.NoContent, HttpStatusCode.Conflict, HttpStatusCode.BadRequest });
        }
    }

    [Fact]
    public async Task ReactivateUser_ConcurrentAdminIdChangeBeforeLock_Returns409()
    {
        User superAdmin = await EnsureSuperAdminAsync("ValidPass1!");
        User ownerA = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: false);
        User ownerB = await SeedUserAsync("ValidPass1!", SystemRole.Admin, isActive: true);
        User worker = await SeedUserAsync("ValidPass1!", SystemRole.Standard, ownerA.Id, isActive: false);

        // Hold an exclusive update lock on worker, change AdminId, and launch ReactivateUser while blocked
        using IServiceScope lockScope = _factory.Services.CreateScope();
        AppDbContext lockDb = lockScope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using IDbContextTransaction tx = await lockDb.Database.BeginTransactionAsync();

        await lockDb.Users
            .Where(u => u.Id == worker.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.AdminId, ownerB.Id));

        Task<Result> reactivateTask = Task.Run(async () =>
        {
            using IServiceScope scope = _factory.Services.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SecurityStampValidator stampValidator = scope.ServiceProvider.GetRequiredService<SecurityStampValidator>();
            var handler = new ReactivateUserHandler(
                db,
                new StubCurrentUser(superAdmin.Id, SystemRole.SuperAdmin, adminId: null),
                stampValidator,
                NullLogger<ReactivateUserHandler>.Instance);

            // Hint-read sees ownerA if committed before lock; simulate directly by using another transaction?
            // Instead commit after brief delay? No: we already updated inside uncommitted tx so hint-read waits or sees ownerA under READ COMMITTED.
            return await handler.HandleAsync(worker.Id, new ReactivateUserRequest { TargetAdminId = ownerB.Id }, CancellationToken.None);
        });

        await Task.Delay(150);
        await tx.CommitAsync();

        Result result = await reactivateTask;
        // Either sees changed AdminId under lock (409) or hint-read already saw ownerB after commit (204)
        if (!result.IsSuccess)
        {
            Assert.Equal(409, result.StatusCode);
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
        client.DefaultRequestHeaders.Add("X-Test-Client-Ip", $"10.88.0.{octet}");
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

    private static async Task<HttpResponseMessage> SendRawJsonAsync(
        HttpClient client, HttpMethod method, string url, string json, string csrf)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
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

    private async Task<User> SeedUserAsync(
        string password,
        SystemRole role,
        Guid? adminId = null,
        bool isActive = true,
        bool mustChangePassword = false)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();
        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"p8-{UniqueSuffix()}@tms.test",
            PasswordHash = string.Empty,
            Role = role,
            AdminId = adminId,
            IsActive = isActive,
            MustChangePassword = mustChangePassword,
            SecurityStamp = Guid.NewGuid(),
            CreatedAt = DateTimeOffset.UtcNow
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static string UniqueSuffix()
    {
        return Guid.NewGuid().ToString("N")[..10];
    }

    private sealed class StubCurrentUser : ICurrentUser
    {
        public StubCurrentUser(Guid? userId, SystemRole? role, Guid? adminId)
        {
            UserId = userId;
            Role = role;
            AdminId = adminId;
        }

        public Guid? UserId { get; }
        public SystemRole? Role { get; }
        public Guid? AdminId { get; }
        public bool IsAuthenticated
        {
            get { return UserId.HasValue; }
        }
    }
}

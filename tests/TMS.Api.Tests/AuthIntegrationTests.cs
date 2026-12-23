using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.DTOs.Auth;
using TMS.Api.Features.Auth;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

namespace TMS.Api.Tests;

[ApiController]
[Route("api/probe/teams")]
[Authorize]
public sealed class TeamsProbeController : ControllerBase
{
    [HttpGet]
    public IActionResult GetProbe()
    {
        return Ok(new { ok = true });
    }

    [HttpPost]
    public IActionResult PostProbe()
    {
        return Ok(new { ok = true });
    }

    [HttpGet("admin-only")]
    [Authorize(Roles = "NonExistentRole")]
    public IActionResult GetAdminOnlyProbe()
    {
        return Ok(new { ok = true });
    }
}

public sealed class FakeEmailSender : IEmailSender
{
    private readonly object _lock = new object();
    private readonly List<SentEmail> _sent = new List<SentEmail>();
    private TaskCompletionSource<SentEmail>? _waiter;
    private volatile bool _shouldThrow;
    private TaskCompletionSource<bool>? _holdGate;
    private TaskCompletionSource<bool>? _enteredGate;

    public sealed record SentEmail(string ToEmail, string OtpCode);

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _sent.Count;
            }
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _sent.Clear();
            _waiter = null;
            _shouldThrow = false;
            _holdGate = null;
            _enteredGate = null;
        }
    }

    public void SetThrowOnSend(bool shouldThrow)
    {
        _shouldThrow = shouldThrow;
    }

    public (Task Entered, TaskCompletionSource<bool> Release) BlockNextSend()
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock)
        {
            _enteredGate = entered;
            _holdGate = release;
        }

        return (entered.Task, release);
    }

    public Task<SentEmail> WaitForNextEmailAsync(TimeSpan timeout)
    {
        TaskCompletionSource<SentEmail> tcs;
        lock (_lock)
        {
            tcs = new TaskCompletionSource<SentEmail>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiter = tcs;
        }

        return tcs.Task.WaitAsync(timeout);
    }

    public List<SentEmail> GetAll()
    {
        lock (_lock)
        {
            return new List<SentEmail>(_sent);
        }
    }

    public async Task SendPasswordResetOtpAsync(string toEmail, string otpCode, CancellationToken ct)
    {
        TaskCompletionSource<bool>? hold;
        TaskCompletionSource<bool>? entered;
        lock (_lock)
        {
            hold = _holdGate;
            entered = _enteredGate;
            _holdGate = null;
            _enteredGate = null;
        }

        if (hold != null && entered != null)
        {
            entered.TrySetResult(true);
            await hold.Task.WaitAsync(ct);
        }

        if (_shouldThrow)
        {
            throw new HttpRequestException("Simulated Brevo failure", null, HttpStatusCode.ServiceUnavailable);
        }

        var email = new SentEmail(toEmail, otpCode);
        TaskCompletionSource<SentEmail>? waiter;
        lock (_lock)
        {
            _sent.Add(email);
            waiter = _waiter;
            _waiter = null;
        }

        waiter?.TrySetResult(email);
    }
}

public sealed class TestClientIpStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        return app =>
        {
            app.Use(async (context, nextMiddleware) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Ip", out var values) &&
                    IPAddress.TryParse(values.FirstOrDefault(), out IPAddress? ip))
                {
                    context.Connection.RemoteIpAddress = ip;
                }
                else
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.1");
                }

                await nextMiddleware();
            });
            next(app);
        };
    }
}

[Collection("SqlServerDatabase")]
public sealed class AuthIntegrationTests : IAsyncLifetime
{
    private const string TestConnectionString =
        "Server=localhost;Database=TMS_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    private const string AllowedOrigin = "https://localhost:5173";

    private readonly FakeEmailSender _fakeEmailSender = new FakeEmailSender();
    private WebApplicationFactory<Program> _factory = null!;
    private int _ipCounter = 10;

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
                services.AddControllers().AddApplicationPart(typeof(TeamsProbeController).Assembly);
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

    private string NextIp()
    {
        int next = Interlocked.Increment(ref _ipCounter);
        return $"10.1.{(next / 250) % 250}.{next % 250 + 1}";
    }

    private HttpClient CreateClient(bool handleCookies = true)
    {
        HttpClient client = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = handleCookies,
            AllowAutoRedirect = false
        });
        client.DefaultRequestHeaders.Add("X-Test-Ip", NextIp());
        return client;
    }

    private async Task<User> SeedUserAsync(
        string password = "Password1!",
        SystemRole role = SystemRole.Standard,
        bool isActive = true,
        bool mustChangePassword = false,
        Guid? adminId = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        IPasswordHasher<User> hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher<User>>();

        if (role == SystemRole.Standard && !adminId.HasValue)
        {
            var admin = new User
            {
                Id = Guid.CreateVersion7(),
                Email = $"admin-{Guid.NewGuid():N}@example.com",
                PasswordHash = "placeholder",
                Role = SystemRole.Admin,
                IsActive = true,
                MustChangePassword = false
            };
            admin.PasswordHash = hasher.HashPassword(admin, password);
            db.Users.Add(admin);
            adminId = admin.Id;
        }

        if (role == SystemRole.SuperAdmin)
        {
            User? existing = await db.Users
                .FirstOrDefaultAsync(u => u.Role == SystemRole.SuperAdmin);
            if (existing != null)
            {
                existing.PasswordHash = hasher.HashPassword(existing, password);
                existing.IsActive = isActive;
                existing.MustChangePassword = mustChangePassword;
                existing.SecurityStamp = Guid.NewGuid();
                await db.SaveChangesAsync();
                scope.ServiceProvider.GetRequiredService<SecurityStampValidator>().Evict(existing.Id);
                return existing;
            }
        }

        var user = new User
        {
            Id = Guid.CreateVersion7(),
            Email = $"user-{Guid.NewGuid():N}@example.com",
            PasswordHash = "placeholder",
            Role = role,
            AdminId = adminId,
            IsActive = isActive,
            MustChangePassword = mustChangePassword
        };
        user.PasswordHash = hasher.HashPassword(user, password);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private async Task<string> FetchCsrfTokenAsync(HttpClient client)
    {
        using HttpResponseMessage response = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        AntiforgeryTokenDto? dto = await response.Content.ReadFromJsonAsync<AntiforgeryTokenDto>();
        Assert.NotNull(dto);
        Assert.False(string.IsNullOrWhiteSpace(dto.Token));
        return dto.Token;
    }

    private async Task<HttpResponseMessage> PostWithCsrfAsync(
        HttpClient client,
        string url,
        object body,
        string? csrfToken = null)
    {
        string token = csrfToken ?? await FetchCsrfTokenAsync(client);
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("X-CSRF-TOKEN", token);
        request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private async Task<string> LoginAsync(HttpClient client, string email, string password)
    {
        using HttpResponseMessage response = await PostWithCsrfAsync(
            client,
            "/api/auth/login",
            new LoginRequest { Email = email, Password = password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await FetchCsrfTokenAsync(client);
    }

    private static string? GetCookieValueFromResponse(HttpResponseMessage response, string cookieName)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
        {
            return null;
        }

        return values.FirstOrDefault(v => v.StartsWith(cookieName + "=", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<string> ReadTitleAsync(HttpResponseMessage response)
    {
        using JsonDocument doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("title").GetString() ?? string.Empty;
    }

    [Fact]
    public async Task Login_MixedCasePaddedEmail_Returns200WithCookieAndStringRole()
    {
        User user = await SeedUserAsync("ValidPass1!", SystemRole.Standard, true, true);
        using HttpClient client = CreateClient();

        using HttpResponseMessage response = await PostWithCsrfAsync(
            client,
            "/api/auth/login",
            new LoginRequest { Email = $"  {user.Email.ToUpperInvariant()}  ", Password = "ValidPass1!" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"role\":\"Standard\"", body);
        Assert.Contains("\"mustChangePassword\":true", body);

        string? authCookie = GetCookieValueFromResponse(response, ".AspNetCore.Cookies");
        Assert.NotNull(authCookie);
        Assert.Contains("httponly", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", authCookie, StringComparison.OrdinalIgnoreCase);
        // Session cookie (IsPersistent = false) omits Expires and Max-Age
        Assert.DoesNotContain("expires=", authCookie, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("max-age=", authCookie, StringComparison.OrdinalIgnoreCase);

        IOptionsMonitor<CookieAuthenticationOptions> optionsMonitor =
            _factory.Services.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>();
        CookieAuthenticationOptions cookieOptions =
            optionsMonitor.Get(CookieAuthenticationDefaults.AuthenticationScheme);
        Assert.Equal(TimeSpan.FromHours(8), cookieOptions.ExpireTimeSpan);
        Assert.True(cookieOptions.SlidingExpiration);
    }

    [Fact]
    public async Task Login_UnknownWrongOrInactive_ReturnsIdentical401ProblemDetails()
    {
        User active = await SeedUserAsync("ValidPass1!");
        User inactive = await SeedUserAsync("ValidPass1!", isActive: false);

        using HttpClient c1 = CreateClient();
        using HttpResponseMessage r1 = await PostWithCsrfAsync(
            c1,
            "/api/auth/login",
            new LoginRequest { Email = $"missing-{Guid.NewGuid():N}@example.com", Password = "ValidPass1!" });

        using HttpClient c2 = CreateClient();
        using HttpResponseMessage r2 = await PostWithCsrfAsync(
            c2,
            "/api/auth/login",
            new LoginRequest { Email = active.Email, Password = "WrongPassword1!" });

        using HttpClient c3 = CreateClient();
        using HttpResponseMessage r3 = await PostWithCsrfAsync(
            c3,
            "/api/auth/login",
            new LoginRequest { Email = inactive.Email, Password = "ValidPass1!" });

        foreach (HttpResponseMessage r in new[] { r1, r2, r3 })
        {
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.Equal("application/problem+json", r.Content.Headers.ContentType?.MediaType);
            Assert.Equal(LoginHandler.InvalidCredentialsMessage, await ReadTitleAsync(r));
        }
    }

    [Fact]
    public async Task Login_PreLoginCsrfRejectedPostLogin_AndPostLoginCsrfAccepted()
    {
        User user = await SeedUserAsync("ValidPass1!");
        using HttpClient client = CreateClient();

        string preLoginToken = await FetchCsrfTokenAsync(client);
        using HttpResponseMessage loginResp = await PostWithCsrfAsync(
            client,
            "/api/auth/login",
            new LoginRequest { Email = user.Email, Password = "ValidPass1!" },
            preLoginToken);
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        using HttpResponseMessage staleCsrfLogout = await PostWithCsrfAsync(
            client,
            "/api/auth/logout",
            new { },
            preLoginToken);
        Assert.Equal(HttpStatusCode.BadRequest, staleCsrfLogout.StatusCode);
        Assert.Equal("application/problem+json", staleCsrfLogout.Content.Headers.ContentType?.MediaType);

        string postLoginToken = await FetchCsrfTokenAsync(client);
        using HttpResponseMessage okLogout = await PostWithCsrfAsync(
            client,
            "/api/auth/logout",
            new { },
            postLoginToken);
        Assert.Equal(HttpStatusCode.NoContent, okLogout.StatusCode);
    }

    [Fact]
    public async Task GetMe_UnauthenticatedReturns401Json_AuthenticatedReturnsUserDto()
    {
        using HttpClient unauth = CreateClient();
        using HttpResponseMessage r1 = await unauth.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, r1.StatusCode);
        Assert.Equal("application/problem+json", r1.Content.Headers.ContentType?.MediaType);

        User user = await SeedUserAsync("ValidPass1!", mustChangePassword: true);
        using HttpClient client = CreateClient();
        await LoginAsync(client, user.Email, "ValidPass1!");

        using HttpResponseMessage r2 = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);
        string json = await r2.Content.ReadAsStringAsync();
        Assert.Contains(user.Email, json);
        Assert.Contains("\"mustChangePassword\":true", json);
    }

    [Fact]
    public async Task Logout_AllowedDuringPasswordChange_ClearsCookieWithoutRotatingStamp()
    {
        User user = await SeedUserAsync("ValidPass1!", mustChangePassword: true);
        Guid originalStamp = user.SecurityStamp;

        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, user.Email, "ValidPass1!");

        using HttpResponseMessage logoutResp = await PostWithCsrfAsync(client, "/api/auth/logout", new { }, csrf);
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);

        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Guid dbStamp = await db.Users
            .Where(u => u.Id == user.Id)
            .Select(u => u.SecurityStamp)
            .FirstAsync();
        Assert.Equal(originalStamp, dbStamp);

        using HttpResponseMessage meAfter = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, meAfter.StatusCode);
    }

    [Fact]
    public async Task MustChangePasswordFilter_OrdersAfterAntiforgery_AndBlocksNonExemptRoutes()
    {
        User user = await SeedUserAsync("ValidPass1!", mustChangePassword: true);
        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, user.Email, "ValidPass1!");

        // Missing CSRF must return 400 (Order=1000) before MustChangePasswordFilter (Order=2000)
        using HttpResponseMessage noCsrfProbe = await client.PostAsJsonAsync("/api/probe/teams", new { });
        Assert.Equal(HttpStatusCode.BadRequest, noCsrfProbe.StatusCode);

        using HttpResponseMessage blocked = await client.GetAsync("/api/probe/teams");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.StatusCode);
        Assert.Equal("application/problem+json", blocked.Content.Headers.ContentType?.MediaType);
        string blockedBody = await blocked.Content.ReadAsStringAsync();
        Assert.Contains("PASSWORD_CHANGE_REQUIRED", blockedBody);

        // Exempt routes stay reachable
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/auth/antiforgery")).StatusCode);
        Assert.NotNull(csrf);
    }

    [Fact]
    public async Task ChangePassword_EnforcesOrderAndBoundaries_RefreshesCookieAndUnlocksTeams()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        using HttpClient client = CreateClient(handleCookies: false);

        using HttpResponseMessage preCsrfResp = await client.GetAsync("/api/auth/antiforgery");
        Assert.Equal(HttpStatusCode.OK, preCsrfResp.StatusCode);
        string preCsrf = (await preCsrfResp.Content.ReadFromJsonAsync<AntiforgeryTokenDto>())!.Token;
        string preCsrfCookie = ExtractCookieHeader(preCsrfResp) ?? string.Empty;

        using var loginReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        loginReq.Headers.Add("Cookie", preCsrfCookie);
        loginReq.Headers.Add("X-CSRF-TOKEN", preCsrf);
        loginReq.Content = JsonContent.Create(new LoginRequest { Email = user.Email, Password = "OldPass1!" });
        using HttpResponseMessage loginResp = await client.SendAsync(loginReq);
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        string oldAuthCookie = ExtractCookieHeader(loginResp) ?? string.Empty;

        // Fetch fresh post-login CSRF
        using var csrfReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/antiforgery");
        csrfReq.Headers.Add("Cookie", CombineCookies(preCsrfCookie, oldAuthCookie));
        using HttpResponseMessage csrfResp = await client.SendAsync(csrfReq);
        AntiforgeryTokenDto csrfDto = (await csrfResp.Content.ReadFromJsonAsync<AntiforgeryTokenDto>())!;
        string postCsrfCookie = ExtractCookieHeader(csrfResp) ?? preCsrfCookie;

        // Wrong current -> 400
        using HttpResponseMessage wrongCurrent = await SendAuthedPostAsync(
            client, "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "Wrong1!", NewPassword = "NewPass1!" },
            CombineCookies(postCsrfCookie, oldAuthCookie), csrfDto.Token);
        Assert.Equal(HttpStatusCode.BadRequest, wrongCurrent.StatusCode);

        // Weak / boundary 7 -> 400
        using HttpResponseMessage weak = await SendAuthedPostAsync(
            client, "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "Aa1bbbb" },
            CombineCookies(postCsrfCookie, oldAuthCookie), csrfDto.Token);
        Assert.Equal(HttpStatusCode.BadRequest, weak.StatusCode);

        // Unchanged -> 422
        using HttpResponseMessage unchanged = await SendAuthedPostAsync(
            client, "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "OldPass1!" },
            CombineCookies(postCsrfCookie, oldAuthCookie), csrfDto.Token);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unchanged.StatusCode);

        // Valid 8-char change -> 204
        using HttpResponseMessage changed = await SendAuthedPostAsync(
            client, "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "NewPass1" },
            CombineCookies(postCsrfCookie, oldAuthCookie), csrfDto.Token);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);
        string newAuthCookie = ExtractLastAuthCookie(changed) ?? string.Empty;
        Assert.False(string.IsNullOrWhiteSpace(newAuthCookie));

        // Old cookie is revoked -> 401
        using var oldMeReq = new HttpRequestMessage(HttpMethod.Get, "/api/auth/me");
        oldMeReq.Headers.Add("Cookie", oldAuthCookie);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(oldMeReq)).StatusCode);

        // New cookie passes /api/probe/teams -> 200
        using var teamsReq = new HttpRequestMessage(HttpMethod.Get, "/api/probe/teams");
        teamsReq.Headers.Add("Cookie", newAuthCookie);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(teamsReq)).StatusCode);
    }

    [Fact]
    public async Task ChangePasswordHandler_ConcurrentStampChange_RollsBackOtpEvictsAndReturns401()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        Guid otpId = Guid.CreateVersion7();
        Guid originalStamp = user.SecurityStamp;

        using (IServiceScope seedScope = _factory.Services.CreateScope())
        {
            AppDbContext seedDb = seedScope.ServiceProvider.GetRequiredService<AppDbContext>();
            seedDb.PasswordResetOtps.Add(new PasswordResetOtp
            {
                Id = otpId,
                UserId = user.Id,
                OtpHash = "test-otp-hash",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(10),
                CreatedAt = DateTimeOffset.UtcNow
            });
            await seedDb.SaveChangesAsync();
        }

        Guid rotatedStamp = Guid.NewGuid();
        var interceptor = new RotateStampBeforeUserUpdateInterceptor(TestConnectionString, user.Id, rotatedStamp);
        DbContextOptions<AppDbContext> dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(TestConnectionString)
            .AddInterceptors(interceptor)
            .Options;

        await using var testDb = new AppDbContext(dbOptions, new FakeCurrentUser());
        var cache = new MemoryCache(new MemoryCacheOptions());
        string cacheKey = $"auth-state:{user.Id:D}";
        cache.Set(cacheKey, new UserAuthState(originalStamp, true, true));
        var stampValidator = new SecurityStampValidator(cache, NullLogger<SecurityStampValidator>.Instance);
        var hasher = new PasswordHasher<User>();
        var handler = new ChangePasswordHandler(
            testDb,
            hasher,
            stampValidator,
            new TMS.Api.Common.Realtime.ConnectionTracker(),
            NullLogger<ChangePasswordHandler>.Instance);

        TMS.Api.Common.Errors.Result<AuthSessionResult> result = await handler.HandleAsync(
            user.Id,
            new ChangePasswordRequest
            {
                CurrentPassword = "OldPass1!",
                NewPassword = "NewPass1!"
            },
            CancellationToken.None);

        Assert.True(interceptor.Rotated);
        Assert.False(result.IsSuccess);
        Assert.Equal(StatusCodes.Status401Unauthorized, result.StatusCode);
        Assert.False(cache.TryGetValue(cacheKey, out _));

        using (IServiceScope verifyScope = _factory.Services.CreateScope())
        {
            AppDbContext verifyDb = verifyScope.ServiceProvider.GetRequiredService<AppDbContext>();
            PasswordResetOtp dbOtp = await verifyDb.PasswordResetOtps.AsNoTracking().FirstAsync(x => x.Id == otpId);
            User dbUser = await verifyDb.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
            Assert.Null(dbOtp.UsedAt);
            Assert.Equal(rotatedStamp, dbUser.SecurityStamp);
            Assert.NotEqual(originalStamp, dbUser.SecurityStamp);
        }
    }

    private sealed class RotateStampBeforeUserUpdateInterceptor : DbCommandInterceptor
    {
        private readonly string _connectionString;
        private readonly Guid _userId;
        private readonly Guid _rotatedStamp;
        public bool Rotated { get; private set; }

        public RotateStampBeforeUserUpdateInterceptor(string connectionString, Guid userId, Guid rotatedStamp)
        {
            _connectionString = connectionString;
            _userId = userId;
            _rotatedStamp = rotatedStamp;
        }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (!Rotated && command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase) &&
                command.CommandText.Contains("[Users]", StringComparison.OrdinalIgnoreCase))
            {
                Rotated = true;
                DbContextOptions<AppDbContext> otherOptions = new DbContextOptionsBuilder<AppDbContext>()
                    .UseSqlServer(_connectionString)
                    .Options;
                await using var otherDb = new AppDbContext(otherOptions, new FakeCurrentUser());
                await otherDb.Users
                    .Where(u => u.Id == _userId)
                    .ExecuteUpdateAsync(
                        setters => setters.SetProperty(u => u.SecurityStamp, _rotatedStamp),
                        cancellationToken);
            }

            return result;
        }
    }

    [Fact]
    public void SecurityStampValidator_CreateCacheOptions_Sets5mSliding15mAbsolute()
    {
        MemoryCacheEntryOptions options = SecurityStampValidator.CreateCacheOptions();
        Assert.Equal(TimeSpan.FromMinutes(5), options.SlidingExpiration);
        Assert.Equal(TimeSpan.FromMinutes(15), options.AbsoluteExpirationRelativeToNow);
    }

    [Fact]
    public void AuthClaims_StandardIncludesAdminId_AdminAndSuperAdminOmitAdminId()
    {
        Guid adminId = Guid.CreateVersion7();
        ClaimsPrincipal std = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "std@example.com",
            SystemRole.Standard,
            adminId,
            Guid.NewGuid());
        Assert.Equal(adminId.ToString("D"), std.FindFirstValue(AuthClaims.AdminIdClaim));

        ClaimsPrincipal admin = AuthClaims.CreatePrincipal(
            Guid.CreateVersion7(),
            "adm@example.com",
            SystemRole.Admin,
            null,
            Guid.NewGuid());
        Assert.Null(admin.FindFirstValue(AuthClaims.AdminIdClaim));
    }

    [Fact]
    public async Task OtpReset_FullFlow_WorksAndRevokesOldCookie()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        using HttpClient authClient = CreateClient();
        await LoginAsync(authClient, user.Email, "OldPass1!");

        using HttpClient anon = CreateClient();
        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));

        using HttpResponseMessage forgot = await PostWithCsrfAsync(
            anon,
            "/api/auth/forgot-password",
            new ForgotPasswordRequest { Email = user.Email });
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);
        ForgotPasswordDto? forgotDto = await forgot.Content.ReadFromJsonAsync<ForgotPasswordDto>();
        Assert.Equal(ForgotPasswordHandler.GenericResponseMessage, forgotDto?.Message);

        FakeEmailSender.SentEmail sent = await emailTask;
        Assert.Equal(user.Email, sent.ToEmail);
        Assert.Matches(@"^\d{6}$", sent.OtpCode);

        // Stored OTP in DB must be hashed (never plaintext)
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            PasswordResetOtp row = await db.PasswordResetOtps.FirstAsync(x => x.UserId == user.Id);
            Assert.NotEqual(sent.OtpCode, row.OtpHash);
            Assert.Null(row.UsedAt);
        }

        // Non-digit OTP fails model binding without burning attempt
        using HttpResponseMessage badFormat = await PostWithCsrfAsync(
            anon,
            "/api/auth/verify-reset-otp",
            new { email = user.Email, otp = "abc123" });
        Assert.Equal(HttpStatusCode.BadRequest, badFormat.StatusCode);

        using HttpResponseMessage verify = await PostWithCsrfAsync(
            anon,
            "/api/auth/verify-reset-otp",
            new VerifyResetOtpRequest { Email = user.Email, Otp = sent.OtpCode });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        ResetTokenDto? tokenDto = await verify.Content.ReadFromJsonAsync<ResetTokenDto>();
        Assert.NotNull(tokenDto);
        Assert.Matches(@"^[0-9A-F]{64}$", tokenDto.ResetToken);

        // Weak password returns 400 and preserves resetToken
        using HttpResponseMessage weakReset = await PostWithCsrfAsync(
            anon,
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = user.Email, ResetToken = tokenDto.ResetToken, NewPassword = "weak" });
        Assert.Equal(HttpStatusCode.BadRequest, weakReset.StatusCode);

        // Reusing old password is allowed on reset-password
        using HttpResponseMessage resetOk = await PostWithCsrfAsync(
            anon,
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = user.Email, ResetToken = tokenDto.ResetToken, NewPassword = "OldPass1!" });
        Assert.Equal(HttpStatusCode.NoContent, resetOk.StatusCode);

        // Old authenticated cookie is revoked
        Assert.Equal(HttpStatusCode.Unauthorized, (await authClient.GetAsync("/api/auth/me")).StatusCode);

        // Login succeeds with mustChangePassword=false
        using HttpClient fresh = CreateClient();
        using HttpResponseMessage loginAfter = await PostWithCsrfAsync(
            fresh,
            "/api/auth/login",
            new LoginRequest { Email = user.Email, Password = "OldPass1!" });
        Assert.Equal(HttpStatusCode.OK, loginAfter.StatusCode);
        Assert.Contains("\"mustChangePassword\":false", await loginAfter.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OtpReset_UnknownAndInactive_ReturnGeneric200AndSendZeroEmails()
    {
        User inactive = await SeedUserAsync("OldPass1!", isActive: false);
        User active = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        using HttpClient client = CreateClient();
        using HttpResponseMessage r1 = await PostWithCsrfAsync(
            client,
            "/api/auth/forgot-password",
            new ForgotPasswordRequest { Email = $"nobody-{Guid.NewGuid():N}@example.com" });
        using HttpResponseMessage r2 = await PostWithCsrfAsync(
            client,
            "/api/auth/forgot-password",
            new ForgotPasswordRequest { Email = inactive.Email });

        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);

        // FIFO barrier: trigger one active send and confirm only 1 email was sent total
        Task<FakeEmailSender.SentEmail> activeEmail = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        using HttpResponseMessage r3 = await PostWithCsrfAsync(
            client,
            "/api/auth/forgot-password",
            new ForgotPasswordRequest { Email = active.Email });
        Assert.Equal(HttpStatusCode.OK, r3.StatusCode);

        FakeEmailSender.SentEmail received = await activeEmail;
        Assert.Equal(active.Email, received.ToEmail);
        Assert.Equal(1, _fakeEmailSender.Count);
    }

    [Fact]
    public async Task VerifyResetOtp_LocksOutOnFifthWrongAttempt()
    {
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();
        using HttpClient client = CreateClient();
        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        await PostWithCsrfAsync(client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email });
        FakeEmailSender.SentEmail sent = await emailTask;

        string wrongOtp = sent.OtpCode == "000000" ? "111111" : "000000";
        for (int i = 0; i < 5; i++)
        {
            using HttpResponseMessage wrongResp = await PostWithCsrfAsync(
                client,
                "/api/auth/verify-reset-otp",
                new VerifyResetOtpRequest { Email = user.Email, Otp = wrongOtp });
            Assert.Equal(HttpStatusCode.BadRequest, wrongResp.StatusCode);
        }

        // Real OTP must now fail because UsedAt was set on the 5th wrong attempt
        using HttpResponseMessage lockedResp = await PostWithCsrfAsync(
            client,
            "/api/auth/verify-reset-otp",
            new VerifyResetOtpRequest { Email = user.Email, Otp = sent.OtpCode });
        Assert.Equal(HttpStatusCode.BadRequest, lockedResp.StatusCode);
    }

    [Fact]
    public async Task OtpReset_WorkerFailureDeletesUnsentRow()
    {
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();
        _fakeEmailSender.SetThrowOnSend(true);

        using HttpClient client = CreateClient();
        using HttpResponseMessage forgot = await PostWithCsrfAsync(
            client,
            "/api/auth/forgot-password",
            new ForgotPasswordRequest { Email = user.Email });
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);

        bool deleted = false;
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            using IServiceScope scope = _factory.Services.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            bool exists = await db.PasswordResetOtps.AnyAsync(x => x.UserId == user.Id);
            if (!exists)
            {
                deleted = true;
                break;
            }

            await Task.Delay(50);
        }

        Assert.True(deleted);
    }

    [Fact]
    public async Task OtpReset_QueueFull_DeletesUnsentRowAndReturnsGeneric200()
    {
        User blocker = await SeedUserAsync("OldPass1!");
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        (Task entered, TaskCompletionSource<bool> release) = _fakeEmailSender.BlockNextSend();
        OtpEmailQueue queue = _factory.Services.GetRequiredService<OtpEmailQueue>();
        try
        {
            Assert.True(queue.TryEnqueue(new OtpEmailWorkItem(Guid.NewGuid(), blocker.Id, blocker.Email, "123456")));
            await entered.WaitAsync(TimeSpan.FromSeconds(5));

            for (int i = 0; i < OtpEmailQueue.Capacity; i++)
            {
                Assert.True(queue.TryEnqueue(new OtpEmailWorkItem(Guid.NewGuid(), blocker.Id, blocker.Email, "123456")));
            }

            using HttpClient client = CreateClient();
            using HttpResponseMessage forgot = await PostWithCsrfAsync(
                client,
                "/api/auth/forgot-password",
                new ForgotPasswordRequest { Email = user.Email });
            Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);

            using IServiceScope scope = _factory.Services.CreateScope();
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.False(await db.PasswordResetOtps.AnyAsync(x => x.UserId == user.Id));
        }
        finally
        {
            release.TrySetResult(true);
            while (queue.Reader.TryRead(out _))
            {
            }
        }
    }

    [Fact]
    public async Task AuthReset_RateLimiter_Returns429WithRetryAfterAndCorsHeader()
    {
        string sharedIp = NextIp();
        using HttpClient client = CreateClient();
        client.DefaultRequestHeaders.Remove("X-Test-Ip");
        client.DefaultRequestHeaders.Add("X-Test-Ip", sharedIp);
        client.DefaultRequestHeaders.Add("Origin", AllowedOrigin);
        string csrf = await FetchCsrfTokenAsync(client);

        HttpStatusCode lastStatus = HttpStatusCode.OK;
        HttpResponseMessage? rateLimited = null;
        for (int i = 0; i < 11; i++)
        {
            HttpResponseMessage resp = await PostWithCsrfAsync(
                client,
                "/api/auth/forgot-password",
                new ForgotPasswordRequest { Email = $"rl-{i}@example.com" },
                csrf);
            lastStatus = resp.StatusCode;
            if (i == 10)
            {
                rateLimited = resp;
            }
            else
            {
                resp.Dispose();
            }
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, lastStatus);
        Assert.NotNull(rateLimited);
        using (rateLimited)
        {
            Assert.Equal("application/problem+json", rateLimited.Content.Headers.ContentType?.MediaType);
            Assert.True(rateLimited.Headers.Contains("Retry-After"));
            Assert.Equal("Too many requests. Try again later.", await ReadTitleAsync(rateLimited));
            Assert.True(rateLimited.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? origins));
            Assert.Contains(AllowedOrigin, origins);
        }
    }

    [Fact]
    public async Task BrevoEmailSender_SendsExpectedRequest_AndThrowsOnNon2xx()
    {
        HttpRequestMessage? captured = null;
        string? capturedBody = null;
        var handler = new StubHttpMessageHandler(async request =>
        {
            captured = request;
            capturedBody = request.Content != null ? await request.Content.ReadAsStringAsync() : null;
            return new HttpResponseMessage(HttpStatusCode.Created);
        });

        using var httpClient = new HttpClient(handler);
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Brevo:ApiKey"] = "test-brevo-key",
                ["Brevo:SenderEmail"] = "sender@example.com",
                ["Brevo:SenderName"] = "   "
            })
            .Build();

        var sender = new BrevoEmailSender(httpClient, config);
        await sender.SendPasswordResetOtpAsync("recipient@example.com", "654321", CancellationToken.None);

        Assert.NotNull(captured);
        Assert.Equal("https://api.brevo.com/v3/smtp/email", captured.RequestUri?.ToString());
        Assert.Equal("test-brevo-key", captured.Headers.GetValues("api-key").Single());
        Assert.NotNull(capturedBody);
        Assert.Contains("\"name\":\"TMS\"", capturedBody);
        Assert.Contains("\"email\":\"sender@example.com\"", capturedBody);
        Assert.Contains("recipient@example.com", capturedBody);
        Assert.Contains("654321", capturedBody);

        var failingHandler = new StubHttpMessageHandler(_ =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("secret-error-body")
            }));
        using var failingClient = new HttpClient(failingHandler);
        var failingSender = new BrevoEmailSender(failingClient, config);
        HttpRequestException ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            failingSender.SendPasswordResetOtpAsync("recipient@example.com", "654321", CancellationToken.None));
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.DoesNotContain("secret-error-body", ex.Message);
    }

    [Fact]
    public async Task SecurityStampValidator_RotatedStampAndDeactivation_Returns401AndClearsCookie()
    {
        User user = await SeedUserAsync("ValidPass1!");
        using HttpClient client = CreateClient();
        await LoginAsync(client, user.Email, "ValidPass1!");

        // Rotate stamp and evict cache
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SecurityStampValidator validator = scope.ServiceProvider.GetRequiredService<SecurityStampValidator>();
            await db.Users
                .Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.SecurityStamp, Guid.NewGuid()));
            validator.Evict(user.Id);
        }

        using HttpResponseMessage rotated = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, rotated.StatusCode);
        Assert.NotNull(GetCookieValueFromResponse(rotated, ".AspNetCore.Cookies"));

        // Deactivate user and evict cache
        User user2 = await SeedUserAsync("ValidPass1!");
        using HttpClient client2 = CreateClient();
        await LoginAsync(client2, user2.Email, "ValidPass1!");
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            SecurityStampValidator validator = scope.ServiceProvider.GetRequiredService<SecurityStampValidator>();
            await db.Users
                .Where(u => u.Id == user2.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
            validator.Evict(user2.Id);
        }

        using HttpResponseMessage deactivated = await client2.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, deactivated.StatusCode);
    }

    [Fact]
    public async Task MutatingAuthEndpoints_WithoutCsrf_Return400ProblemDetails()
    {
        using HttpClient client = CreateClient();
        User user = await SeedUserAsync("ValidPass1!", mustChangePassword: true);
        await LoginAsync(client, user.Email, "ValidPass1!");

        string[] routes =
        [
            "/api/auth/forgot-password",
            "/api/auth/verify-reset-otp",
            "/api/auth/reset-password",
            "/api/auth/change-password"
        ];

        foreach (string route in routes)
        {
            using HttpResponseMessage resp = await client.PostAsJsonAsync(route, new { });
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task ForgotPassword_CooldownAndParallelRequests_LeaveAtMostOneActiveRow()
    {
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();
        using HttpClient client = CreateClient();
        string csrf = await FetchCsrfTokenAsync(client);

        // First request creates row and enqueues email
        Task<FakeEmailSender.SentEmail> firstEmail = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        using HttpResponseMessage r1 = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, r1.StatusCode);
        await firstEmail;

        // Second request within 60s cooldown returns 200 and sends no second email
        using HttpResponseMessage r2 = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, r2.StatusCode);

        // Age row past cooldown, then send 2 parallel requests
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DateTimeOffset old = DateTimeOffset.UtcNow.AddSeconds(-65);
            await db.PasswordResetOtps
                .Where(x => x.UserId == user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, old));
        }

        using HttpClient c1 = CreateClient();
        using HttpClient c2 = CreateClient();
        string csrf1 = await FetchCsrfTokenAsync(c1);
        string csrf2 = await FetchCsrfTokenAsync(c2);
        Task<HttpResponseMessage> p1 = PostWithCsrfAsync(
            c1, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email }, csrf1);
        Task<HttpResponseMessage> p2 = PostWithCsrfAsync(
            c2, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email }, csrf2);
        HttpResponseMessage[] results = await Task.WhenAll(p1, p2);
        foreach (HttpResponseMessage res in results)
        {
            Assert.Equal(HttpStatusCode.OK, res.StatusCode);
            res.Dispose();
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            int activeCount = await db.PasswordResetOtps.CountAsync(x => x.UserId == user.Id && x.UsedAt == null);
            Assert.Equal(1, activeCount);
        }
    }

    [Fact]
    public async Task ResetPassword_CrossUserAndExpired_Fail400_AndAuthenticatedResetClearsCookie()
    {
        User userA = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        User userB = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        using HttpClient authClient = CreateClient();
        string authCsrf = await LoginAsync(authClient, userA.Email, "OldPass1!");

        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        await PostWithCsrfAsync(authClient, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = userA.Email }, authCsrf);
        FakeEmailSender.SentEmail sent = await emailTask;

        using HttpResponseMessage verify = await PostWithCsrfAsync(
            authClient,
            "/api/auth/verify-reset-otp",
            new VerifyResetOtpRequest { Email = userA.Email, Otp = sent.OtpCode },
            authCsrf);
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);
        ResetTokenDto tokenDto = (await verify.Content.ReadFromJsonAsync<ResetTokenDto>())!;

        // Cross-user attempt: User A's token + User B's email -> 400
        using HttpResponseMessage crossUser = await PostWithCsrfAsync(
            authClient,
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = userB.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass1!" },
            authCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, crossUser.StatusCode);

        // Expired resetToken -> 400 with RESET_SESSION_INVALID
        DateTimeOffset originalExpiry;
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            PasswordResetOtp otpRow = await db.PasswordResetOtps.FirstAsync(x => x.UserId == userA.Id && x.UsedAt == null);
            originalExpiry = otpRow.ExpiresAt;
            otpRow.ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        using HttpResponseMessage expired = await PostWithCsrfAsync(
            authClient,
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = userA.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass1!" },
            authCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, expired.StatusCode);
        using (JsonDocument expiredDoc = JsonDocument.Parse(await expired.Content.ReadAsStringAsync()))
        {
            Assert.Equal(ResetPasswordHandler.InvalidResetSessionCode, expiredDoc.RootElement.GetProperty("code").GetString());
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            PasswordResetOtp otpRow = await db.PasswordResetOtps.FirstAsync(x => x.UserId == userA.Id && x.UsedAt == null);
            otpRow.ExpiresAt = originalExpiry;
            await db.SaveChangesAsync();
        }

        // Authenticated reset by User A succeeds 204 and emits empty cookie-clearing Set-Cookie
        using HttpResponseMessage ok = await PostWithCsrfAsync(
            authClient,
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = userA.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass1!" },
            authCsrf);
        Assert.Equal(HttpStatusCode.NoContent, ok.StatusCode);
        string? clearedCookie = GetCookieValueFromResponse(ok, ".AspNetCore.Cookies");
        Assert.NotNull(clearedCookie);
        Assert.StartsWith(".AspNetCore.Cookies=;", clearedCookie, StringComparison.OrdinalIgnoreCase);

        // Reusing already-consumed token -> 400
        using HttpResponseMessage doubleUse = await PostWithCsrfAsync(
            CreateClient(),
            "/api/auth/reset-password",
            new ResetPasswordRequest { Email = userA.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass2!" });
        Assert.Equal(HttpStatusCode.BadRequest, doubleUse.StatusCode);
    }

    [Fact]
    public async Task Login_SuccessRehashNeeded_RehashesWithoutRotatingStamp()
    {
        User user = await SeedUserAsync("LegacyPass1!");
        Guid originalStamp = user.SecurityStamp;

        var legacyHasher = new PasswordHasher<User>(
            Options.Create(new PasswordHasherOptions { IterationCount = 1000 }));
        string legacyHash = legacyHasher.HashPassword(user, "LegacyPass1!");

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Users
                .Where(u => u.Id == user.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, legacyHash));
        }

        using HttpClient client = CreateClient();
        using HttpResponseMessage loginResp = await PostWithCsrfAsync(
            client,
            "/api/auth/login",
            new LoginRequest { Email = user.Email, Password = "LegacyPass1!" });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            User updated = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id);
            Assert.NotEqual(legacyHash, updated.PasswordHash);
            Assert.Equal(originalStamp, updated.SecurityStamp);
        }
    }

    [Fact]
    public async Task AuthCookie_AccessDenied_Returns403ProblemDetailsNot302()
    {
        User user = await SeedUserAsync("ValidPass1!", SystemRole.Standard);
        using HttpClient client = CreateClient();
        await LoginAsync(client, user.Email, "ValidPass1!");

        using HttpResponseMessage resp = await client.GetAsync("/api/probe/teams/admin-only");
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Equal("application/problem+json", resp.Content.Headers.ContentType?.MediaType);
        Assert.Equal("Access denied.", await ReadTitleAsync(resp));
    }

    [Theory]
    [InlineData("", "11111111-1111-1111-1111-111111111111")]
    [InlineData("not-a-guid", "11111111-1111-1111-1111-111111111111")]
    [InlineData("00000000-0000-0000-0000-000000000000", "11111111-1111-1111-1111-111111111111")]
    [InlineData("11111111-1111-1111-1111-111111111111", "bad-stamp")]
    [InlineData("11111111-1111-1111-1111-111111111111", "00000000-0000-0000-0000-000000000000")]
    public async Task SecurityStampValidator_MalformedOrEmptyClaims_RejectsPrincipal(string rawUserId, string rawStamp)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        SecurityStampValidator validator = scope.ServiceProvider.GetRequiredService<SecurityStampValidator>();

        var claims = new List<Claim>();
        if (rawUserId.Length > 0)
        {
            claims.Add(new Claim(ClaimTypes.NameIdentifier, rawUserId));
        }

        claims.Add(new Claim(AuthClaims.SecurityStampClaim, rawStamp));
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme));

        var httpContext = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        var scheme = new AuthenticationScheme(
            CookieAuthenticationDefaults.AuthenticationScheme,
            null,
            typeof(CookieAuthenticationHandler));
        var ticket = new AuthenticationTicket(principal, new AuthenticationProperties(), scheme.Name);
        var context = new CookieValidatePrincipalContext(httpContext, scheme, new CookieAuthenticationOptions(), ticket);

        await validator.ValidatePrincipalAsync(context);
        Assert.Null(context.Principal);
    }

    [Fact]
    public async Task ChangePassword_InvalidatesActivePasswordResetOtps()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        _fakeEmailSender.Clear();

        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, user.Email, "OldPass1!");

        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        using HttpResponseMessage forgot = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, forgot.StatusCode);
        await emailTask;

        using HttpResponseMessage changed = await PostWithCsrfAsync(
            client,
            "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "NewPass1!" },
            csrf);
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        bool hasActiveOtp = await db.PasswordResetOtps.AnyAsync(x => x.UserId == user.Id && x.UsedAt == null);
        Assert.False(hasActiveOtp);
    }

    [Fact]
    public async Task VerifyResetOtp_ParallelWrongAttempts_LocksOutAtFive()
    {
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        using HttpClient setupClient = CreateClient();
        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        await PostWithCsrfAsync(setupClient, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email });
        FakeEmailSender.SentEmail sent = await emailTask;

        string wrongOtp = sent.OtpCode == "000000" ? "111111" : "000000";
        var tasks = new List<Task<HttpResponseMessage>>();
        var clients = new List<HttpClient>();
        for (int i = 0; i < 6; i++)
        {
            HttpClient c = CreateClient();
            clients.Add(c);
            string cCsrf = await FetchCsrfTokenAsync(c);
            tasks.Add(PostWithCsrfAsync(
                c,
                "/api/auth/verify-reset-otp",
                new VerifyResetOtpRequest { Email = user.Email, Otp = wrongOtp },
                cCsrf));
        }

        HttpResponseMessage[] responses = await Task.WhenAll(tasks);
        foreach (HttpResponseMessage r in responses)
        {
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            r.Dispose();
        }

        foreach (HttpClient c in clients)
        {
            c.Dispose();
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            PasswordResetOtp row = await db.PasswordResetOtps.AsNoTracking().FirstAsync(x => x.UserId == user.Id);
            Assert.Equal(5, row.FailedAttempts);
            Assert.NotNull(row.UsedAt);
        }

        using HttpResponseMessage lockedResp = await PostWithCsrfAsync(
            setupClient,
            "/api/auth/verify-reset-otp",
            new VerifyResetOtpRequest { Email = user.Email, Otp = sent.OtpCode });
        Assert.Equal(HttpStatusCode.BadRequest, lockedResp.StatusCode);
    }

    [Fact]
    public async Task ResetPassword_ParallelDoubleUse_OnlyOneSucceeds()
    {
        User user = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        using HttpClient setupClient = CreateClient();
        Task<FakeEmailSender.SentEmail> emailTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        await PostWithCsrfAsync(setupClient, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = user.Email });
        FakeEmailSender.SentEmail sent = await emailTask;

        using HttpResponseMessage verify = await PostWithCsrfAsync(
            setupClient,
            "/api/auth/verify-reset-otp",
            new VerifyResetOtpRequest { Email = user.Email, Otp = sent.OtpCode });
        ResetTokenDto tokenDto = (await verify.Content.ReadFromJsonAsync<ResetTokenDto>())!;

        using HttpClient c1 = CreateClient();
        using HttpClient c2 = CreateClient();
        string csrf1 = await FetchCsrfTokenAsync(c1);
        string csrf2 = await FetchCsrfTokenAsync(c2);

        HttpResponseMessage[] results = await Task.WhenAll(
            PostWithCsrfAsync(
                c1,
                "/api/auth/reset-password",
                new ResetPasswordRequest { Email = user.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass1!" },
                csrf1),
            PostWithCsrfAsync(
                c2,
                "/api/auth/reset-password",
                new ResetPasswordRequest { Email = user.Email, ResetToken = tokenDto.ResetToken, NewPassword = "NewPass2!" },
                csrf2));

        int successes = results.Count(r => r.StatusCode == HttpStatusCode.NoContent);
        int failures = results.Count(r => r.StatusCode == HttpStatusCode.BadRequest);
        foreach (HttpResponseMessage r in results)
        {
            r.Dispose();
        }

        Assert.Equal(1, successes);
        Assert.Equal(1, failures);
    }

    [Fact]
    public async Task ChangePassword_Whitespace129And128Boundaries_ValidatedCorrectly()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, user.Email, "OldPass1!");

        using HttpResponseMessage whitespace = await PostWithCsrfAsync(
            client,
            "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = "   " },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, whitespace.StatusCode);

        string tooLong = "Aa1" + new string('x', 126); // 129 chars
        using HttpResponseMessage len129 = await PostWithCsrfAsync(
            client,
            "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = tooLong },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, len129.StatusCode);

        string maxValid = "Aa1" + new string('x', 125); // 128 chars
        using HttpResponseMessage len128 = await PostWithCsrfAsync(
            client,
            "/api/auth/change-password",
            new ChangePasswordRequest { CurrentPassword = "OldPass1!", NewPassword = maxValid },
            csrf);
        Assert.Equal(HttpStatusCode.NoContent, len128.StatusCode);
    }

    [Fact]
    public async Task AuthLogin_RateLimiter_Returns429WithRetryAfterAndCorsHeader()
    {
        using HttpClient client = CreateClient();
        string csrf = await FetchCsrfTokenAsync(client);

        for (int i = 0; i < 10; i++)
        {
            using HttpResponseMessage resp = await PostWithCsrfAsync(
                client,
                "/api/auth/login",
                new LoginRequest { Email = "nobody@example.com", Password = "WrongPassword1!" },
                csrf);
            Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        }

        using var blockedReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login");
        blockedReq.Headers.Add("X-CSRF-TOKEN", csrf);
        blockedReq.Headers.Add("Origin", AllowedOrigin);
        blockedReq.Content = JsonContent.Create(new LoginRequest
        {
            Email = "nobody@example.com",
            Password = "WrongPassword1!"
        });
        using HttpResponseMessage blocked = await client.SendAsync(blockedReq);

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal("application/problem+json", blocked.Content.Headers.ContentType?.MediaType);
        Assert.True(blocked.Headers.Contains("Retry-After"));
        Assert.True(blocked.Headers.TryGetValues("Access-Control-Allow-Origin", out IEnumerable<string>? cors));
        Assert.Contains(AllowedOrigin, cors);
    }

    [Fact]
    public async Task AuthChangePassword_RateLimiter_Returns429PerUserAcrossIps()
    {
        User user = await SeedUserAsync("OldPass1!", mustChangePassword: true);
        using HttpClient client = CreateClient();
        string csrf = await LoginAsync(client, user.Email, "OldPass1!");

        for (int i = 0; i < 10; i++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password");
            req.Headers.Add("X-CSRF-TOKEN", csrf);
            req.Headers.Add("X-Test-Ip", NextIp());
            req.Content = JsonContent.Create(new ChangePasswordRequest
            {
                CurrentPassword = "WrongPassword1!",
                NewPassword = "NewPassword1!"
            });
            using HttpResponseMessage resp = await client.SendAsync(req);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        }

        using var blockedReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/change-password");
        blockedReq.Headers.Add("X-CSRF-TOKEN", csrf);
        blockedReq.Headers.Add("X-Test-Ip", NextIp());
        blockedReq.Content = JsonContent.Create(new ChangePasswordRequest
        {
            CurrentPassword = "WrongPassword1!",
            NewPassword = "NewPassword1!"
        });
        using HttpResponseMessage blocked = await client.SendAsync(blockedReq);

        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
        Assert.Equal("application/problem+json", blocked.Content.Headers.ContentType?.MediaType);
        Assert.True(blocked.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task ForgotPassword_HourlyAndDailyCaps_ReturnGeneric200AndSendZeroEmails()
    {
        User hourlyUser = await SeedUserAsync("OldPass1!");
        User dailyUser = await SeedUserAsync("OldPass1!");
        User sentinelUser = await SeedUserAsync("OldPass1!");
        _fakeEmailSender.Clear();

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            DateTimeOffset now = DateTimeOffset.UtcNow;

            for (int i = 1; i <= 3; i++)
            {
                db.PasswordResetOtps.Add(new PasswordResetOtp
                {
                    Id = Guid.CreateVersion7(),
                    UserId = hourlyUser.Id,
                    OtpHash = "dummy",
                    ExpiresAt = now.AddMinutes(-10),
                    UsedAt = now.AddMinutes(-15),
                    CreatedAt = now.AddMinutes(-10 * (i + 1))
                });
            }

            for (int i = 1; i <= 10; i++)
            {
                db.PasswordResetOtps.Add(new PasswordResetOtp
                {
                    Id = Guid.CreateVersion7(),
                    UserId = dailyUser.Id,
                    OtpHash = "dummy",
                    ExpiresAt = now.AddHours(-(i + 1)),
                    UsedAt = now.AddHours(-(i + 1)),
                    CreatedAt = now.AddHours(-(i + 1.5))
                });
            }

            await db.SaveChangesAsync();
        }

        using HttpClient client = CreateClient();
        string csrf = await FetchCsrfTokenAsync(client);

        using HttpResponseMessage hourlyResp = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = hourlyUser.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, hourlyResp.StatusCode);

        using HttpResponseMessage dailyResp = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = dailyUser.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, dailyResp.StatusCode);

        // FIFO barrier confirms neither capped user enqueued an email
        Task<FakeEmailSender.SentEmail> sentinelTask = _fakeEmailSender.WaitForNextEmailAsync(TimeSpan.FromSeconds(5));
        using HttpResponseMessage sentinelResp = await PostWithCsrfAsync(
            client, "/api/auth/forgot-password", new ForgotPasswordRequest { Email = sentinelUser.Email }, csrf);
        Assert.Equal(HttpStatusCode.OK, sentinelResp.StatusCode);
        FakeEmailSender.SentEmail sentinelEmail = await sentinelTask;
        Assert.Equal(sentinelUser.Email, sentinelEmail.ToEmail);
        Assert.Single(_fakeEmailSender.GetAll());

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            Assert.Equal(0, await db.PasswordResetOtps.CountAsync(x => x.UserId == hourlyUser.Id && x.UsedAt == null));
            Assert.Equal(0, await db.PasswordResetOtps.CountAsync(x => x.UserId == dailyUser.Id && x.UsedAt == null));
        }
    }

    [Fact]
    public async Task SuperAdminSeeder_WeakPassword_ThrowsWithoutLeakingPassword()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync();

        await db.Users
            .Where(x => x.Role == SystemRole.SuperAdmin)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Role, SystemRole.Admin));

        const string weakPassword = "weakpassword";
        IConfiguration weakConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Seed:SuperAdminEmail"] = "weak-admin@example.com",
                ["Seed:SuperAdminPassword"] = weakPassword
            })
            .Build();

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SuperAdminSeeder.SeedAsync(db, weakConfig, NullLogger.Instance));

        Assert.DoesNotContain(weakPassword, ex.Message, StringComparison.Ordinal);
        await tx.RollbackAsync();
    }

    [Fact]
    public async Task SecurityStampValidator_EvictDuringLoad_DoesNotRepopulateStaleCache()
    {
        User user = await SeedUserAsync("OldPass1!");
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var validator = new SecurityStampValidator(cache, NullLogger<SecurityStampValidator>.Instance);
        var interceptor = new EvictOnAuthLoadInterceptor(validator, user.Id);

        DbContextOptions<AppDbContext> dbOptions = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(TestConnectionString)
            .AddInterceptors(interceptor)
            .Options;

        using var db = new AppDbContext(dbOptions, new TestCurrentUser());
        UserAuthState? loaded = await validator.GetOrLoadAsync(db, user.Id, CancellationToken.None);

        Assert.NotNull(loaded);
        Assert.True(interceptor.Evicted);
        Assert.False(cache.TryGetValue($"auth-state:{user.Id:D}", out _));
    }

    [Fact]
    public async Task Program_LoadDevBrevoEnvFile_LoadsAllowlistedKeysWithoutOverridingConfig()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"tms-env-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string envContent = string.Join(
                Environment.NewLine,
                "# Synthetic test env file",
                "Brevo_Api_Key=\"synthetic-key-123\"",
                "Brevo__SenderEmail='sender@example.com'",
                "Brevo__SenderName=DotEnv Name",
                "IGNORED_KEY=should-not-load");
            await File.WriteAllTextAsync(Path.Combine(tempDir, ".env"), envContent);

            await using WebApplicationFactory<Program> devFactory = new WebApplicationFactory<Program>()
                .WithWebHostBuilder(builder =>
                {
                    builder.UseEnvironment("Development");
                    builder.UseContentRoot(tempDir);
                    builder.UseSetting("ConnectionStrings:DefaultConnection", TestConnectionString);
                    builder.UseSetting("Cors:AllowedOrigin", AllowedOrigin);
                    builder.UseSetting("Brevo:SenderName", "ExistingOverride");
                    builder.ConfigureTestServices(services =>
                    {
                        services.RemoveAll<IEmailSender>();
                        services.AddSingleton<IEmailSender>(_fakeEmailSender);
                    });
                });

            IConfiguration config = devFactory.Services.GetRequiredService<IConfiguration>();
            Assert.Equal("synthetic-key-123", config["Brevo:ApiKey"]);
            Assert.Equal("sender@example.com", config["Brevo:SenderEmail"]);
            Assert.Equal("ExistingOverride", config["Brevo:SenderName"]);
            Assert.Null(config["IGNORED_KEY"]);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }

    private sealed class EvictOnAuthLoadInterceptor : DbCommandInterceptor
    {
        private readonly SecurityStampValidator _validator;
        private readonly Guid _userId;
        private int _triggered;

        public bool Evicted
        {
            get
            {
                return Volatile.Read(ref _triggered) == 1;
            }
        }

        public EvictOnAuthLoadInterceptor(SecurityStampValidator validator, Guid userId)
        {
            _validator = validator;
            _userId = userId;
        }

        public override ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("SecurityStamp", StringComparison.Ordinal) &&
                command.CommandText.Contains("MustChangePassword", StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _triggered, 1) == 0)
            {
                _validator.Evict(_userId);
            }

            return base.ReaderExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    private sealed class TestCurrentUser : ICurrentUser
    {
        public Guid? UserId => null;
        public SystemRole? Role => null;
        public Guid? AdminId => null;
        public bool IsSuperAdmin => false;
        public bool IsAuthenticated => false;
    }

    private static async Task<HttpResponseMessage> SendAuthedPostAsync(
        HttpClient client,
        string url,
        object body,
        string cookieHeader,
        string csrfToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Add("Cookie", cookieHeader);
        request.Headers.Add("X-CSRF-TOKEN", csrfToken);
        request.Content = JsonContent.Create(body);
        return await client.SendAsync(request);
    }

    private static string? ExtractCookieHeader(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
        {
            return null;
        }

        return string.Join("; ", values.Select(v => v.Split(';')[0]));
    }

    private static string? ExtractLastAuthCookie(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values))
        {
            return null;
        }

        string? last = values
            .Where(v => v.StartsWith(".AspNetCore.Cookies=", StringComparison.OrdinalIgnoreCase))
            .LastOrDefault();
        return last?.Split(';')[0];
    }

    private static string CombineCookies(params string[] cookies)
    {
        return string.Join("; ", cookies.Where(c => !string.IsNullOrWhiteSpace(c)));
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return _handler(request);
        }
    }
}

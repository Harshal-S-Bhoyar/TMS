using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Email;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using System.Security.Claims;
using TMS.Api.Features.Auth;
using TMS.Api.Features.SuperAdmin;
using TMS.Api.Features.Tasks;
using TMS.Api.Features.Teams;
using TMS.Api.Features.Users;
using SecurityStampValidator = TMS.Api.Common.Auth.SecurityStampValidator;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

if (builder.Environment.IsDevelopment())
{
    LoadDevBrevoEnvFile(builder.Configuration, builder.Environment.ContentRootPath);
}

// Add explicit AutoValidateAntiforgeryTokenAttribute (Order=1000) so MustChangePasswordFilter (Order=2000) runs after it
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    options.Filters.Add<AntiforgeryProblemDetailsFilter>();
    options.Filters.Add<MustChangePasswordFilter>(2000);
})
.AddJsonOptions(options =>
{
    options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter(null, allowIntegerValues: false));
});

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.Converters.Add(new JsonStringEnumConverter(null, allowIntegerValues: false));
    });

string? connectionString = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(connectionString))
{
    throw new InvalidOperationException("ConnectionStrings:DefaultConnection must be configured.");
}

builder.Services.AddDbContext<AppDbContext>(options =>
{
    options.UseSqlServer(connectionString);
});

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IPasswordHasher<User>, PasswordHasher<User>>();
builder.Services.AddSingleton<SecurityStampValidator>();
builder.Services.AddSingleton<ConnectionTracker>();
builder.Services.AddSingleton<OtpEmailQueue>();
builder.Services.AddHostedService<OtpEmailWorker>();
builder.Services.AddHttpClient<IEmailSender, BrevoEmailSender>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddScoped<LoginHandler>();
builder.Services.AddScoped<GetMeHandler>();
builder.Services.AddScoped<ChangePasswordHandler>();
builder.Services.AddScoped<ForgotPasswordHandler>();
builder.Services.AddScoped<VerifyResetOtpHandler>();
builder.Services.AddScoped<ResetPasswordHandler>();
builder.Services.AddScoped<GetAdminsHandler>();
builder.Services.AddScoped<CreateAdminHandler>();
builder.Services.AddScoped<DeactivateAdminHandler>();
builder.Services.AddScoped<ReassignOrphanedTeamHandler>();
builder.Services.AddScoped<ReassignUserHandler>();
builder.Services.AddScoped<GetUsersHandler>();
builder.Services.AddScoped<CreateUserHandler>();
builder.Services.AddScoped<AdminResetPasswordHandler>();
builder.Services.AddScoped<DeactivateUserHandler>();
builder.Services.AddScoped<ReactivateUserHandler>();
builder.Services.AddScoped<GetTeamsHandler>();
builder.Services.AddScoped<CreateTeamHandler>();
builder.Services.AddScoped<DeleteTeamHandler>();
builder.Services.AddScoped<GetTeamTrashHandler>();
builder.Services.AddScoped<RestoreTeamHandler>();
builder.Services.AddScoped<GetTeamMembersHandler>();
builder.Services.AddScoped<UpsertTeamMemberHandler>();
builder.Services.AddScoped<TeamAccessHelper>();
builder.Services.AddScoped<ValidAssigneePool>();
builder.Services.AddScoped<GetTeamAssigneesHandler>();
builder.Services.AddScoped<GetTeamTasksHandler>();
builder.Services.AddScoped<CreateTaskHandler>();
builder.Services.AddScoped<UpdateTaskHandler>();
builder.Services.AddScoped<UpdateTaskStatusHandler>();
builder.Services.AddScoped<DeleteTaskHandler>();
builder.Services.AddScoped<GetTaskTrashHandler>();
builder.Services.AddScoped<RestoreTaskHandler>();
builder.Services.AddScoped<RemoveTeamMemberHandler>();

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth-reset", httpContext =>
    {
        string partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var limiterOptions = new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 4,
            QueueLimit = 0
        };
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => limiterOptions);
    });

    options.AddPolicy("auth-login", httpContext =>
    {
        string partitionKey = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var limiterOptions = new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 4,
            QueueLimit = 0
        };
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => limiterOptions);
    });

    options.AddPolicy("auth-change-password", httpContext =>
    {
        string? userId = httpContext.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        string partitionKey = !string.IsNullOrWhiteSpace(userId)
            ? $"user:{userId}"
            : $"ip:{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
        var limiterOptions = new SlidingWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            SegmentsPerWindow = 4,
            QueueLimit = 0
        };
        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => limiterOptions);
    });

    options.OnRejected = async (context, cancellationToken) =>
    {
        int seconds = 60;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            seconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);

        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/problem+json";

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests. Try again later."
        };
        await JsonSerializer.SerializeAsync(
            context.HttpContext.Response.Body,
            problem,
            cancellationToken: cancellationToken);
    };
});

builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;

        options.Events.OnValidatePrincipal = async context =>
        {
            SecurityStampValidator validator =
                context.HttpContext.RequestServices.GetRequiredService<SecurityStampValidator>();
            await validator.ValidatePrincipalAsync(context);
        };

        options.Events.OnRedirectToLogin = async context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            context.Response.ContentType = "application/problem+json";
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status401Unauthorized,
                Title = "Authentication required."
            };
            await JsonSerializer.SerializeAsync(context.Response.Body, problem);
        };

        options.Events.OnRedirectToAccessDenied = async context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            context.Response.ContentType = "application/problem+json";
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Access denied."
            };
            await JsonSerializer.SerializeAsync(context.Response.Body, problem);
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(Policies.SuperAdminOnly, policy =>
    {
        policy.RequireRole(nameof(SystemRole.SuperAdmin));
    });
    options.AddPolicy(Policies.AdminOrSuperAdmin, policy =>
    {
        policy.RequireRole(nameof(SystemRole.Admin), nameof(SystemRole.SuperAdmin));
    });
    options.AddPolicy(Policies.TeamParticipant, ConfigureBaselineClaimPolicy);
    options.AddPolicy(Policies.TeamLeadOrHigher, ConfigureBaselineClaimPolicy);
    options.AddPolicy(Policies.TaskAssigneeOnly, ConfigureBaselineClaimPolicy);
});

builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    // Override ASP.NET Core default SameSite=Strict so cross-port localhost fetches send cookie
    options.Cookie.SameSite = SameSiteMode.Lax;
});

string? allowedOrigin = builder.Configuration["Cors:AllowedOrigin"];
if (string.IsNullOrWhiteSpace(allowedOrigin))
{
    throw new InvalidOperationException("Cors:AllowedOrigin must be configured.");
}

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(allowedOrigin)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials();
    });
});

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

WebApplication app = builder.Build();

if (!app.Environment.IsEnvironment("Testing"))
{
    if (string.IsNullOrWhiteSpace(app.Configuration["Brevo:ApiKey"]))
    {
        throw new InvalidOperationException("Brevo:ApiKey must be configured.");
    }

    if (string.IsNullOrWhiteSpace(app.Configuration["Brevo:SenderEmail"]))
    {
        throw new InvalidOperationException("Brevo:SenderEmail must be configured.");
    }
}

if (app.Environment.IsDevelopment())
{
    using IServiceScope scope = app.Services.CreateScope();
    AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    ILogger<Program> logger = scope.ServiceProvider.GetRequiredService<ILogger<Program>>();
    await db.Database.MigrateAsync(app.Lifetime.ApplicationStopping);
    await SuperAdminSeeder.SeedAsync(db, app.Configuration, logger, app.Lifetime.ApplicationStopping);
}

app.UseExceptionHandler();
app.UseRouting();
app.UseCors();
app.UseAuthentication();
// Run after UseAuthentication so user-partitioned policies (auth-change-password) see NameIdentifier
app.UseRateLimiter();
app.UseAuthorization();
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/hubs/tasks") ||
        context.User.Identity?.IsAuthenticated != true)
    {
        await next();
        return;
    }

    string? rawUserId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
    if (!Guid.TryParse(rawUserId, out Guid userId) || userId == Guid.Empty)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = "Authentication required."
        });
        return;
    }

    string? originHeader = context.Request.Headers.Origin.ToString();
    if (!string.IsNullOrEmpty(originHeader))
    {
        string normalizedOrigin = originHeader.TrimEnd('/');
        string normalizedAllowed = allowedOrigin.TrimEnd('/');
        if (!string.Equals(normalizedOrigin, normalizedAllowed, StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Status = StatusCodes.Status403Forbidden,
                Title = "Origin not allowed."
            });
            return;
        }
    }

    if (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method))
    {
        Microsoft.AspNetCore.Antiforgery.IAntiforgery antiforgery =
            context.RequestServices.GetRequiredService<Microsoft.AspNetCore.Antiforgery.IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (Microsoft.AspNetCore.Antiforgery.AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid or missing CSRF token."
            });
            return;
        }
    }

    AppDbContext db = context.RequestServices.GetRequiredService<AppDbContext>();
    SecurityStampValidator stampValidator = context.RequestServices.GetRequiredService<SecurityStampValidator>();
    UserAuthState? state = await stampValidator.GetOrLoadAsync(db, userId, context.RequestAborted);
    if (state == null || !state.IsActive)
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        await context.Response.WriteAsJsonAsync(new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status401Unauthorized,
            Title = "Authentication required."
        });
        return;
    }

    if (state.MustChangePassword)
    {
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Password change required."
        };
        problem.Extensions["code"] = "PASSWORD_CHANGE_REQUIRED";
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(problem);
        return;
    }

    await next();
});
app.UseAntiforgery();
app.MapControllers();
app.MapHub<TaskHub>("/hubs/tasks");

await app.RunAsync();

static void ConfigureBaselineClaimPolicy(Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder policy)
{
    policy.RequireAuthenticatedUser();
    policy.RequireAssertion(context =>
    {
        string? rawUserId = context.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(rawUserId, out Guid userId) || userId == Guid.Empty)
        {
            return false;
        }

        string? rawRole = context.User.FindFirstValue(ClaimTypes.Role);
        if (!Enum.TryParse<SystemRole>(rawRole, out SystemRole role) ||
            !Enum.IsDefined(role) ||
            !string.Equals(role.ToString(), rawRole, StringComparison.Ordinal))
        {
            return false;
        }

        // Admin has AdminId == null and no admin_id claim; only Standard requires admin_id
        if (role == SystemRole.Standard)
        {
            string? rawAdminId = context.User.FindFirstValue(AuthClaims.AdminIdClaim);
            if (!Guid.TryParse(rawAdminId, out Guid adminId) || adminId == Guid.Empty)
            {
                return false;
            }
        }

        return true;
    });
}

// Dev-only allowlisted .env loader: fills unset Brevo keys without overriding env vars/user-secrets or logging raw lines
static void LoadDevBrevoEnvFile(ConfigurationManager configuration, string contentRootPath)
{
    string envPath = Path.Combine(contentRootPath, ".env");
    if (!File.Exists(envPath))
    {
        return;
    }

    var keyMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Brevo_Api_Key"] = "Brevo:ApiKey",
        ["Brevo__ApiKey"] = "Brevo:ApiKey",
        ["Brevo__SenderEmail"] = "Brevo:SenderEmail",
        ["Brevo__SenderName"] = "Brevo:SenderName"
    };

    var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
    foreach (string rawLine in File.ReadLines(envPath))
    {
        string line = rawLine.Trim();
        if (line.Length == 0 || line.StartsWith('#'))
        {
            continue;
        }

        int equalsIndex = line.IndexOf('=');
        if (equalsIndex <= 0)
        {
            continue;
        }

        string rawKey = line[..equalsIndex].Trim();
        if (!keyMap.TryGetValue(rawKey, out string? configKey))
        {
            continue;
        }

        if (!string.IsNullOrWhiteSpace(configuration[configKey]))
        {
            continue;
        }

        string rawValue = line[(equalsIndex + 1)..].Trim();
        if (rawValue.Length >= 2 &&
            ((rawValue.StartsWith('"') && rawValue.EndsWith('"')) ||
             (rawValue.StartsWith('\'') && rawValue.EndsWith('\''))))
        {
            rawValue = rawValue[1..^1].Trim();
        }

        if (rawValue.Length > 0)
        {
            values[configKey] = rawValue;
        }
    }

    if (values.Count > 0)
    {
        configuration.AddInMemoryCollection(values);
    }
}

public partial class Program
{
}

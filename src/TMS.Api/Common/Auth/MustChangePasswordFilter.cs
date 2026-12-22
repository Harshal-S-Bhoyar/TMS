using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using TMS.Api.Common.Data;

namespace TMS.Api.Common.Auth;

public sealed class MustChangePasswordFilter : IAsyncAuthorizationFilter, IOrderedFilter
{
    private readonly AppDbContext _db;
    private readonly SecurityStampValidator _stampValidator;
    private readonly ILogger<MustChangePasswordFilter> _logger;

    public MustChangePasswordFilter(
        AppDbContext db,
        SecurityStampValidator stampValidator,
        ILogger<MustChangePasswordFilter> logger)
    {
        _db = db;
        _stampValidator = stampValidator;
        _logger = logger;
    }

    // Runs strictly after AutoValidateAntiforgeryTokenAttribute (Order = 1000)
    public int Order
    {
        get { return 2000; }
    }

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        IList<object> metadata = context.ActionDescriptor.EndpointMetadata;
        if (metadata.OfType<IAllowAnonymous>().Any())
        {
            return;
        }

        ClaimsPrincipal user = context.HttpContext.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return;
        }

        if (metadata.OfType<AllowDuringPasswordChangeAttribute>().Any())
        {
            return;
        }

        string? rawUserId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!Guid.TryParse(rawUserId, out Guid userId) || userId == Guid.Empty)
        {
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            context.Result = CreateProblemResult(StatusCodes.Status401Unauthorized, "Authentication required.", null);
            return;
        }

        UserAuthState? state = await _stampValidator.GetOrLoadAsync(
            _db,
            userId,
            context.HttpContext.RequestAborted);

        if (state == null || !state.IsActive)
        {
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            context.Result = CreateProblemResult(StatusCodes.Status401Unauthorized, "Authentication required.", null);
            return;
        }

        if (state.MustChangePassword)
        {
            _logger.LogInformation("Blocked user {UserId} with PASSWORD_CHANGE_REQUIRED", userId);
            context.Result = CreateProblemResult(
                StatusCodes.Status403Forbidden,
                "Password change required.",
                "PASSWORD_CHANGE_REQUIRED");
        }
    }

    private static ObjectResult CreateProblemResult(int statusCode, string title, string? code)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = title
        };

        if (!string.IsNullOrWhiteSpace(code))
        {
            problem.Extensions["code"] = code;
        }

        var result = new ObjectResult(problem)
        {
            StatusCode = statusCode
        };
        result.ContentTypes.Add("application/problem+json");
        return result;
    }
}

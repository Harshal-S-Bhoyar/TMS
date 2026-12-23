using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Auth;

namespace TMS.Api.Features.Auth;

[ApiController]
[Route("api/auth")]
public sealed class AuthController : ApiControllerBase
{
    private readonly IAntiforgery _antiforgery;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<AuthController> _logger;

    public AuthController(
        IAntiforgery antiforgery,
        ICurrentUser currentUser,
        ILogger<AuthController> logger)
    {
        _antiforgery = antiforgery;
        _currentUser = currentUser;
        _logger = logger;
    }

    [HttpGet("antiforgery")]
    [AllowAnonymous]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public ActionResult<AntiforgeryTokenDto> GetAntiforgery()
    {
        AntiforgeryTokenSet tokens = _antiforgery.GetAndStoreTokens(HttpContext);
        if (string.IsNullOrWhiteSpace(tokens.RequestToken))
        {
            _logger.LogError("Antiforgery generated an empty request token on {Path}", HttpContext.Request.Path);
            return Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "Failed to generate CSRF token");
        }

        var dto = new AntiforgeryTokenDto
        {
            Token = tokens.RequestToken
        };

        return Ok(dto);
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    public async Task<IActionResult> Login(
        [FromBody] LoginRequest request,
        [FromServices] LoginHandler handler,
        CancellationToken ct)
    {
        Result<AuthSessionResult> result = await handler.HandleAsync(request, ct);
        if (!result.IsSuccess || result.Value == null)
        {
            return ToActionResult(result);
        }

        if (result.Value.User == null)
        {
            _logger.LogError("LoginHandler succeeded without a UserDto payload");
            return Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "An unexpected error occurred");
        }

        await SignInSessionAsync(result.Value);
        return Ok(result.Value.User);
    }

    [HttpPost("logout")]
    [Authorize]
    [AllowDuringPasswordChange]
    public async Task<IActionResult> Logout([FromServices] ConnectionTracker tracker)
    {
        Guid? userId = _currentUser.UserId;
        await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        if (userId.HasValue)
        {
            tracker.AbortUserConnections(userId.Value);
        }

        return NoContent();
    }

    [HttpGet("me")]
    [Authorize]
    [AllowDuringPasswordChange]
    public async Task<IActionResult> GetMe(
        [FromServices] GetMeHandler handler,
        CancellationToken ct)
    {
        Guid? userId = _currentUser.UserId;
        if (!userId.HasValue)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return ToActionResult(Result<UserDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required."));
        }

        Result<UserDto> result = await handler.HandleAsync(userId.Value, ct);
        if (!result.IsSuccess && result.StatusCode == StatusCodes.Status401Unauthorized)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        return ToActionResult(result);
    }

    [HttpPost("change-password")]
    [Authorize]
    [AllowDuringPasswordChange]
    [EnableRateLimiting("auth-change-password")]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordRequest request,
        [FromServices] ChangePasswordHandler handler,
        CancellationToken ct)
    {
        Guid? userId = _currentUser.UserId;
        if (!userId.HasValue)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return ToActionResult(Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required."));
        }

        Result<AuthSessionResult> result = await handler.HandleAsync(userId.Value, request, ct);
        if (!result.IsSuccess)
        {
            if (result.StatusCode == StatusCodes.Status401Unauthorized)
            {
                await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            }

            return ToActionResult(result);
        }

        if (result.Value == null)
        {
            _logger.LogError("ChangePasswordHandler succeeded without an AuthSessionResult payload");
            return Problem(
                statusCode: StatusCodes.Status500InternalServerError,
                title: "An unexpected error occurred");
        }

        await SignInSessionAsync(result.Value);
        return NoContent();
    }

    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> ForgotPassword(
        [FromBody] ForgotPasswordRequest request,
        [FromServices] ForgotPasswordHandler handler,
        CancellationToken ct)
    {
        Result<ForgotPasswordDto> result = await handler.HandleAsync(request, ct);
        return ToActionResult(result);
    }

    [HttpPost("verify-reset-otp")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> VerifyResetOtp(
        [FromBody] VerifyResetOtpRequest request,
        [FromServices] VerifyResetOtpHandler handler,
        CancellationToken ct)
    {
        Result<ResetTokenDto> result = await handler.HandleAsync(request, ct);
        return ToActionResult(result);
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-reset")]
    public async Task<IActionResult> ResetPassword(
        [FromBody] ResetPasswordRequest request,
        [FromServices] ResetPasswordHandler handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(request, ct);
        if (result.IsSuccess && User.Identity?.IsAuthenticated == true)
        {
            await HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }

        return ToActionResult(result, StatusCodes.Status204NoContent);
    }

    private async Task SignInSessionAsync(AuthSessionResult session)
    {
        ClaimsPrincipal principal = AuthClaims.CreatePrincipal(
            session.Id,
            session.Email,
            session.Role,
            session.AdminId,
            session.SecurityStamp);
        var properties = new AuthenticationProperties
        {
            IsPersistent = false,
            AllowRefresh = true
        };

        await HttpContext.SignInAsync(
            CookieAuthenticationDefaults.AuthenticationScheme,
            principal,
            properties);
    }
}

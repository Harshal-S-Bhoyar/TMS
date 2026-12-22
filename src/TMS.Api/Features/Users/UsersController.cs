using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Features.Users;

[ApiController]
[Authorize(Policy = Policies.AdminOrSuperAdmin)]
[Route("api/users")]
public sealed class UsersController : ApiControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetUsers(
        [FromQuery] Guid? adminId,
        [FromServices] GetUsersHandler handler,
        CancellationToken ct)
    {
        Result<List<ManagedUserDto>> result = await handler.HandleAsync(adminId, ct);
        return ToActionResult(result);
    }

    [HttpPost]
    public async Task<IActionResult> CreateUser(
        [FromBody] CreateUserRequest request,
        [FromServices] CreateUserHandler handler,
        CancellationToken ct)
    {
        Result<ManagedUserDto> result = await handler.HandleAsync(request, ct);
        return ToActionResult(result, StatusCodes.Status201Created);
    }

    [HttpPost("{userId}/reset-password")]
    public async Task<IActionResult> ResetPassword(
        Guid userId,
        [FromBody] AdminResetPasswordRequest request,
        [FromServices] AdminResetPasswordHandler handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(userId, request, ct);
        return ToActionResult(result, StatusCodes.Status204NoContent);
    }
}

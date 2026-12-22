using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.SuperAdmin;

namespace TMS.Api.Features.SuperAdmin;

[ApiController]
[Authorize(Policy = Policies.SuperAdminOnly)]
[Route("api/super-admin")]
public sealed class SuperAdminController : ApiControllerBase
{
    [HttpGet("admins")]
    public async Task<IActionResult> GetAdmins(
        [FromServices] GetAdminsHandler handler,
        CancellationToken ct)
    {
        Result<List<AdminDto>> result = await handler.HandleAsync(ct);
        return ToActionResult(result);
    }

    [HttpPost("admins")]
    public async Task<IActionResult> CreateAdmin(
        [FromBody] CreateAdminRequest request,
        [FromServices] CreateAdminHandler handler,
        CancellationToken ct)
    {
        Result<AdminDto> result = await handler.HandleAsync(request, ct);
        return ToActionResult(result, StatusCodes.Status201Created);
    }

    [HttpPost("teams/{teamId}/reassign")]
    public async Task<IActionResult> ReassignTeam(
        Guid teamId,
        [FromBody] ReassignTeamRequest request,
        [FromServices] ReassignOrphanedTeamHandler handler,
        CancellationToken ct)
    {
        Result<ReassignTeamResultDto> result = await handler.HandleAsync(teamId, request, ct);
        return ToActionResult(result);
    }
}

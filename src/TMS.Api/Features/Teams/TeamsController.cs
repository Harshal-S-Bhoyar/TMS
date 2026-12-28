using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

[ApiController]
[Authorize]
[Route("api/teams")]
public sealed class TeamsController : ApiControllerBase
{
    [HttpGet]
    [Authorize]
    public async Task<IActionResult> GetTeams(
        [FromQuery] Guid? adminId,
        [FromServices] GetTeamsHandler handler,
        CancellationToken ct)
    {
        Result<List<TeamDto>> result = await handler.HandleAsync(adminId, ct);
        return ToActionResult(result);
    }

    [HttpGet("trash")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<IActionResult> GetTeamTrash(
        [FromQuery] Guid? adminId,
        [FromServices] GetTeamTrashHandler handler,
        CancellationToken ct)
    {
        Result<List<DeletedTeamDto>> result = await handler.HandleAsync(adminId, ct);
        return ToActionResult(result);
    }

    [HttpPost]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> CreateTeam(
        [FromBody] CreateTeamRequest request,
        [FromServices] CreateTeamHandler handler,
        CancellationToken ct)
    {
        Result<TeamDto> result = await handler.HandleAsync(request, ct);
        return ToActionResult(result, StatusCodes.Status201Created);
    }

    [HttpDelete("{teamId:guid}")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<IActionResult> DeleteTeam(
        Guid teamId,
        [FromServices] DeleteTeamHandler handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(teamId, ct);
        return ToActionResult(result, StatusCodes.Status204NoContent);
    }

    [HttpPost("{teamId:guid}/restore")]
    [Authorize(Policy = Policies.SuperAdminOnly)]
    public async Task<IActionResult> RestoreTeam(
        Guid teamId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] RestoreTeamRequest? request,
        [FromServices] RestoreTeamHandler handler,
        CancellationToken ct)
    {
        Result<TeamDto> result = await handler.HandleAsync(teamId, request, ct);
        return ToActionResult(result);
    }

    [HttpGet("{teamId}/assignees")]
    [Authorize(Policy = Policies.TeamParticipant)]
    public async Task<IActionResult> GetTeamAssignees(
        Guid teamId,
        [FromQuery] bool forFilter,
        [FromServices] GetTeamAssigneesHandler handler,
        CancellationToken ct)
    {
        Result<List<AssigneeOptionDto>> result = await handler.HandleAsync(teamId, forFilter, ct);
        return ToActionResult(result);
    }

    [HttpGet("{teamId}/members")]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> GetTeamMembers(
        Guid teamId,
        [FromServices] GetTeamMembersHandler handler,
        CancellationToken ct)
    {
        Result<List<TeamMemberDto>> result = await handler.HandleAsync(teamId, ct);
        return ToActionResult(result);
    }

    [HttpPut("{teamId}/members/{userId}")]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> UpsertTeamMember(
        Guid teamId,
        Guid userId,
        [FromBody] UpsertTeamMemberRequest request,
        [FromServices] UpsertTeamMemberHandler handler,
        CancellationToken ct)
    {
        Result<TeamMemberDto> result = await handler.HandleAsync(teamId, userId, request, ct);
        return ToActionResult(result);
    }

    [HttpDelete("{teamId}/members/{userId}")]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> RemoveTeamMember(
        Guid teamId,
        Guid userId,
        [FromServices] RemoveTeamMemberHandler handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(teamId, userId, ct);
        return ToActionResult(result, StatusCodes.Status204NoContent);
    }
}

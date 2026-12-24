using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.Tasks;

[ApiController]
[Authorize]
[Route("api/teams/{teamId}/tasks")]
public sealed class TasksController : ApiControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.TeamParticipant)]
    public async Task<IActionResult> GetTeamTasks(
        Guid teamId,
        [FromQuery] WorkStatus? status,
        [FromQuery] TaskPriority? priority,
        [FromQuery] Guid? assigneeId,
        [FromQuery] string? search,
        [FromQuery] string? sortBy,
        [FromQuery] string? sortDir,
        [FromServices] GetTeamTasksHandler handler,
        CancellationToken ct,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20)
    {
        Result<PagedTasksDto> result = await handler.HandleAsync(
            teamId,
            status,
            priority,
            assigneeId,
            search,
            sortBy,
            sortDir,
            page,
            pageSize,
            ct);
        return ToActionResult(result);
    }

    [HttpPost]
    [Authorize(Policy = Policies.TeamLeadOrHigher)]
    public async Task<IActionResult> CreateTask(
        Guid teamId,
        [FromBody] CreateTaskRequest request,
        [FromServices] CreateTaskHandler handler,
        CancellationToken ct)
    {
        Result<TaskDto> result = await handler.HandleAsync(teamId, request, ct);
        return ToActionResult(result, StatusCodes.Status201Created);
    }

    [HttpPut("{taskId}")]
    [Authorize(Policy = Policies.TeamLeadOrHigher)]
    public async Task<IActionResult> UpdateTask(
        Guid teamId,
        Guid taskId,
        [FromBody] UpdateTaskRequest request,
        [FromServices] UpdateTaskHandler handler,
        CancellationToken ct)
    {
        Result<TaskDto> result = await handler.HandleAsync(teamId, taskId, request, ct);
        return ToActionResult(result);
    }

    [HttpPatch("{taskId}/status")]
    [Authorize(Policy = Policies.TaskAssigneeOnly)]
    public async Task<IActionResult> UpdateTaskStatus(
        Guid teamId,
        Guid taskId,
        [FromBody] UpdateTaskStatusRequest request,
        [FromServices] UpdateTaskStatusHandler handler,
        CancellationToken ct)
    {
        Result<TaskDto> result = await handler.HandleAsync(teamId, taskId, request, ct);
        return ToActionResult(result);
    }

    [HttpDelete("{taskId}")]
    [Authorize(Policy = Policies.TeamLeadOrHigher)]
    public async Task<IActionResult> DeleteTask(
        Guid teamId,
        Guid taskId,
        [FromServices] DeleteTaskHandler handler,
        CancellationToken ct)
    {
        Result result = await handler.HandleAsync(teamId, taskId, ct);
        return ToActionResult(result, StatusCodes.Status204NoContent);
    }

    [HttpGet("trash")]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> GetTaskTrash(
        Guid teamId,
        [FromServices] GetTaskTrashHandler handler,
        CancellationToken ct)
    {
        Result<List<DeletedTaskDto>> result = await handler.HandleAsync(teamId, ct);
        return ToActionResult(result);
    }

    [HttpPost("{taskId}/restore")]
    [Authorize(Policy = Policies.AdminOrSuperAdmin)]
    public async Task<IActionResult> RestoreTask(
        Guid teamId,
        Guid taskId,
        [FromServices] RestoreTaskHandler handler,
        CancellationToken ct)
    {
        Result<TaskDto> result = await handler.HandleAsync(teamId, taskId, ct);
        return ToActionResult(result);
    }
}

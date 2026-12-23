using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.Tasks;

public sealed class UpdateTaskHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccessHelper;
    private readonly ValidAssigneePool _validAssigneePool;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<UpdateTaskHandler> _logger;

    public UpdateTaskHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccessHelper,
        ValidAssigneePool validAssigneePool,
        IHubContext<TaskHub> hubContext,
        ILogger<UpdateTaskHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccessHelper = teamAccessHelper;
        _validAssigneePool = validAssigneePool;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result<TaskDto>> HandleAsync(
        Guid teamId,
        Guid taskId,
        UpdateTaskRequest request,
        CancellationToken ct)
    {
        if (request.RowVersion == null || request.RowVersion.Length != 8)
        {
            return Result<TaskDto>.Fail(
                StatusCodes.Status400BadRequest,
                "A valid 8-byte rowVersion is required.");
        }

        if (string.IsNullOrWhiteSpace(request.Title))
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Title is required.");
        }

        string trimmedTitle = request.Title.Trim();

        if (!request.Priority.HasValue)
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Priority is required.");
        }

        if (!Enum.IsDefined(request.Priority.Value))
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Invalid priority.");
        }

        string? trimmedDescription = null;
        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            trimmedDescription = request.Description.Trim();
        }

        // Lock order: Teams -> TeamMemberships -> Tasks (READ COMMITTED + UPDLOCK/HOLDLOCK)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Result<TeamAccess> accessResult = await _teamAccessHelper.GetTeamAccessAsync(
            _db,
            _currentUser,
            teamId,
            forUpdate: true,
            ct);

        if (!accessResult.IsSuccess || accessResult.Value == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                accessResult.StatusCode,
                accessResult.Error ?? "Access denied.");
        }

        if (!accessResult.Value.IsLeadOrHigher)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                StatusCodes.Status403Forbidden,
                "Only a TeamLead, Admin, or SuperAdmin can update tasks.");
        }

        if (!_currentUser.Role.HasValue)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        TaskItem? task = await _db.Tasks
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TeamId == teamId, ct);

        if (task == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status404NotFound, "Task not found.");
        }

        // Check RowVersion before assignee validation so stale edits return 409 instead of 422
        if (!task.RowVersion.SequenceEqual(request.RowVersion))
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                StatusCodes.Status409Conflict,
                "The record was modified by another request. Reload and retry.");
        }

        // Skip pool validation when assignee is unchanged so Done tasks with historical assignees stay editable
        if (request.AssigneeId.HasValue && request.AssigneeId != task.AssigneeId)
        {
            bool isValid = await _validAssigneePool.IsValidAssigneeAsync(
                _db,
                teamId,
                accessResult.Value.Team.AdminId,
                _currentUser.Role.Value,
                request.AssigneeId.Value,
                ct);

            if (!isValid)
            {
                await transaction.RollbackAsync(ct);
                return Result<TaskDto>.Fail(
                    StatusCodes.Status422UnprocessableEntity,
                    "Selected assignee is not eligible for this team.");
            }
        }

        _db.Entry(task).Property(t => t.RowVersion).OriginalValue = request.RowVersion;

        task.Title = trimmedTitle;
        task.Description = trimmedDescription;
        task.Priority = request.Priority.Value;
        task.AssigneeId = request.AssigneeId;
        task.DueDate = request.DueDate?.ToUniversalTime();
        task.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Project inside the transaction while Teams lock is held to avoid post-commit reassignment race
        TaskDto dto = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.Id == task.Id)
            .Select(t => new TaskDto
            {
                Id = t.Id,
                TeamId = t.TeamId,
                Title = t.Title,
                Description = t.Description,
                Status = t.Status,
                Priority = t.Priority,
                AssigneeId = t.AssigneeId,
                AssigneeEmail = t.Assignee != null ? t.Assignee.Email : null,
                CreatedById = t.CreatedById,
                CreatedByEmail = t.CreatedBy.Email,
                DueDate = t.DueDate,
                CreatedAt = t.CreatedAt,
                UpdatedAt = t.UpdatedAt,
                LastStatusChangedById = t.LastStatusChangedById,
                LastStatusChangedByEmail = t.LastStatusChangedBy != null ? t.LastStatusChangedBy.Email : null,
                LastStatusChangedFrom = t.LastStatusChangedFrom,
                LastStatusChangedAt = t.LastStatusChangedAt,
                RowVersion = t.RowVersion
            })
            .SingleAsync(ct);

        await transaction.CommitAsync(ct);

        try
        {
            await _hubContext.Clients
                .Group(TaskHub.TeamGroupName(teamId))
                .SendAsync("TaskUpdated", dto, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast TaskUpdated for task {TaskId} in team {TeamId}", task.Id, teamId);
        }

        _logger.LogInformation("Task {TaskId} updated in team {TeamId}", task.Id, teamId);

        return Result<TaskDto>.Ok(dto);
    }
}

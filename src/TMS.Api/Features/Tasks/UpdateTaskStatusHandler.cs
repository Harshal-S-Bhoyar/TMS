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

public sealed class UpdateTaskStatusHandler
{
    private const string ConcurrencyMessage =
        "The record was modified by another request. Reload and retry.";

    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccessHelper;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<UpdateTaskStatusHandler> _logger;

    public UpdateTaskStatusHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccessHelper,
        IHubContext<TaskHub> hubContext,
        ILogger<UpdateTaskStatusHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccessHelper = teamAccessHelper;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result<TaskDto>> HandleAsync(
        Guid teamId,
        Guid taskId,
        UpdateTaskStatusRequest request,
        CancellationToken ct)
    {
        if (request.RowVersion == null || request.RowVersion.Length != 8)
        {
            return Result<TaskDto>.Fail(
                StatusCodes.Status400BadRequest,
                "A valid 8-byte rowVersion is required.");
        }

        if (!request.Status.HasValue)
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Status is required.");
        }

        if (!Enum.IsDefined(request.Status.Value))
        {
            return Result<TaskDto>.Fail(StatusCodes.Status400BadRequest, "Invalid status.");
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

        if (!accessResult.IsSuccess)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                accessResult.StatusCode,
                accessResult.Error ?? "Access denied.");
        }

        TaskItem? task = await _db.Tasks
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TeamId == teamId, ct);

        if (task == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status404NotFound, "Task not found.");
        }

        if (!_currentUser.UserId.HasValue)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        // Strict rule: only the current assignee can update task status across all 4 roles
        Guid currentUserId = _currentUser.UserId.Value;
        if (!task.AssigneeId.HasValue || task.AssigneeId.Value != currentUserId)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(
                StatusCodes.Status403Forbidden,
                "Only the task assignee can update task status.");
        }

        // Check RowVersion before no-op guard so stale clients still receive 409
        if (!task.RowVersion.SequenceEqual(request.RowVersion))
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status409Conflict, ConcurrencyMessage);
        }

        if (task.Status == request.Status.Value)
        {
            TaskDto unchangedDto = await ProjectTaskDtoAsync(task.Id, ct);
            await transaction.CommitAsync(ct);
            return Result<TaskDto>.Ok(unchangedDto);
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        WorkStatus previousStatus = task.Status;

        _db.Entry(task).Property(t => t.RowVersion).OriginalValue = request.RowVersion;

        task.LastStatusChangedFrom = previousStatus;
        task.LastStatusChangedById = currentUserId;
        task.LastStatusChangedAt = now;
        task.Status = request.Status.Value;
        task.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);

        // Project inside the transaction while Teams lock is held to avoid post-commit reassignment race
        TaskDto dto = await ProjectTaskDtoAsync(task.Id, ct);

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

        _logger.LogInformation(
            "Task {TaskId} status changed from {FromStatus} to {ToStatus} by {UserId}",
            task.Id,
            previousStatus,
            request.Status.Value,
            currentUserId);

        return Result<TaskDto>.Ok(dto);
    }

    private async Task<TaskDto> ProjectTaskDtoAsync(Guid taskId, CancellationToken ct)
    {
        return await _db.Tasks
            .AsNoTracking()
            .Where(t => t.Id == taskId)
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
    }
}

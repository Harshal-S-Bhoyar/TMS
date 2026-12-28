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

public sealed class RestoreTaskHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ValidAssigneePool _assigneePool;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<RestoreTaskHandler> _logger;

    public RestoreTaskHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        ValidAssigneePool assigneePool,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<RestoreTaskHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _assigneePool = assigneePool;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<TaskDto>> HandleAsync(Guid teamId, Guid taskId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<TaskDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Team? team = await _db.Teams
            .FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (team == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        // Keep "Admin" filter active; only bypass "SoftDelete" when restoring from Trash
        TaskItem? task = await _db.Tasks
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TeamId == teamId && t.DeletedAt != null, ct);

        if (task == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TaskDto>.Fail(StatusCodes.Status404NotFound, "Deleted task not found.");
        }

        if (task.AssigneeId.HasValue)
        {
            Guid previousAssigneeId = task.AssigneeId.Value;
            bool stillValid = await _assigneePool.IsValidAssigneeAsync(
                _db,
                teamId,
                team.AdminId,
                _currentUser.Role.Value,
                previousAssigneeId,
                ct);

            if (!stillValid)
            {
                task.AssigneeId = null;
                _logger.LogInformation(
                    "Cleared ineligible assignee {AssigneeId} while restoring task {TaskId} in team {TeamId}",
                    previousAssigneeId,
                    taskId,
                    teamId);
            }
        }

        task.DeletedAt = null;
        task.DeletedById = null;
        task.UpdatedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(ct);

        // Project DTO inside the transaction with normal soft-delete filter active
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
            .FirstAsync(ct);

        await transaction.CommitAsync(ct);

        SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            // Verify team ownership under teamLock so a concurrent reassignment cannot leak AssigneeEmail
            bool stillOwned = await _db.Teams
                .IgnoreQueryFilters([AppDbContext.AdminFilter])
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId && t.AdminId == team.AdminId, CancellationToken.None);

            if (stillOwned)
            {
                await _hubContext.Clients
                    .Group(TaskHub.TeamGroupName(teamId))
                    .SendAsync("TaskCreated", dto, CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to broadcast TaskCreated for restored task {TaskId} in team {TeamId}", taskId, teamId);
        }
        finally
        {
            teamLock.Release();
        }

        _logger.LogInformation("Task {TaskId} restored in team {TeamId} by user {UserId}", taskId, teamId, _currentUser.UserId.Value);
        return Result<TaskDto>.Ok(dto);
    }
}

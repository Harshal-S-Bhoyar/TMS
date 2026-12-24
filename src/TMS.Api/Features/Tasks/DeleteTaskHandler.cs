using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;

namespace TMS.Api.Features.Tasks;

public sealed class DeleteTaskHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccess;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ILogger<DeleteTaskHandler> _logger;

    public DeleteTaskHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccess,
        IHubContext<TaskHub> hubContext,
        ILogger<DeleteTaskHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccess = teamAccess;
        _hubContext = hubContext;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(Guid teamId, Guid taskId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Result<TeamAccess> accessResult = await _teamAccess.GetTeamAccessAsync(
            _db,
            _currentUser,
            teamId,
            forUpdate: true,
            ct);

        if (!accessResult.IsSuccess)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(accessResult.StatusCode, accessResult.Error!);
        }

        if (!accessResult.Value!.IsLeadOrHigher)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status403Forbidden, "Only team leads or admins can delete tasks.");
        }

        // Both "Admin" and "SoftDelete" filters remain active so missing or already-deleted tasks return 404
        TaskItem? task = await _db.Tasks
            .FirstOrDefaultAsync(t => t.Id == taskId && t.TeamId == teamId, ct);

        if (task == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "Task not found.");
        }

        if (task.Status == WorkStatus.Done)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status409Conflict, "Completed tasks cannot be deleted.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        task.DeletedAt = now;
        task.DeletedById = _currentUser.UserId.Value;
        task.UpdatedAt = now;

        await _db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        try
        {
            await _hubContext.Clients
                .Group(TaskHub.TeamGroupName(teamId))
                .SendAsync("TaskDeleted", new { taskId, teamId }, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to broadcast TaskDeleted for task {TaskId} in team {TeamId}", taskId, teamId);
        }

        _logger.LogInformation("Task {TaskId} soft-deleted in team {TeamId} by user {UserId}", taskId, teamId, _currentUser.UserId.Value);
        return Result.Ok();
    }
}

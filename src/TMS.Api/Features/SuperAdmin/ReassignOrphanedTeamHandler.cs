using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.SuperAdmin;
using TMS.Api.DTOs.Tasks;

namespace TMS.Api.Features.SuperAdmin;

public sealed class ReassignOrphanedTeamHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<ReassignOrphanedTeamHandler> _logger;

    public ReassignOrphanedTeamHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<ReassignOrphanedTeamHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<ReassignTeamResultDto>> HandleAsync(
        Guid teamId,
        ReassignTeamRequest request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return Result<ReassignTeamResultDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (!request.TargetAdminId.HasValue || request.TargetAdminId.Value == Guid.Empty)
        {
            return Result<ReassignTeamResultDto>.Fail(StatusCodes.Status400BadRequest, "Target Admin ID is required.");
        }

        Guid targetAdminId = request.TargetAdminId.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Lock order: Teams -> TeamMemberships -> Tasks (READ COMMITTED + UPDLOCK/HOLDLOCK)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Team? team = await _db.Teams
            .FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (team == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignTeamResultDto>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        Guid oldAdminId = team.AdminId;
        if (targetAdminId == oldAdminId)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignTeamResultDto>.Fail(
                StatusCodes.Status400BadRequest,
                "Team already belongs to this Admin.");
        }

        // Hold an update lock on target Admin so concurrent deactivation serializes with reassignment
        User? targetAdmin = await _db.Users
            .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {targetAdminId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignTeamResultDto>.Fail(
                StatusCodes.Status422UnprocessableEntity,
                "Target Admin must be an active Admin account.");
        }

        bool nameConflict = await _db.Teams
            .AsNoTracking()
            .AnyAsync(t => t.AdminId == targetAdminId && t.Name == team.Name && t.Id != teamId, ct);

        if (nameConflict)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignTeamResultDto>.Fail(
                StatusCodes.Status409Conflict,
                "Target Admin already has a team with this name.");
        }

        int updatedTeams = await _db.Teams
            .Where(t => t.Id == teamId && t.AdminId == oldAdminId)
            .ExecuteUpdateAsync(setters => setters.SetProperty(t => t.AdminId, targetAdminId), ct);

        if (updatedTeams != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result<ReassignTeamResultDto>.Fail(
                StatusCodes.Status409Conflict,
                "Concurrent modification conflict. Please retry.");
        }

        await _db.TeamMemberships
            .Where(m => m.TeamId == teamId)
            .ExecuteDeleteAsync(ct);

        // Capture active open task IDs (SoftDelete + Admin filters active) before unassigning
        List<Guid> affectedIds = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.TeamId == teamId && t.Status != WorkStatus.Done && t.AssigneeId != null)
            .Select(t => t.Id)
            .ToListAsync(ct);

        // Move active and soft-deleted tasks to the new Admin scope
        int tasksReassigned = await _db.Tasks
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(t => t.TeamId == teamId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.AdminId, targetAdminId)
                    .SetProperty(t => t.UpdatedAt, now),
                ct);

        // Clear assignees on active and soft-deleted open tasks; preserve Done history
        await _db.Tasks
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .Where(t => t.TeamId == teamId && t.Status != WorkStatus.Done && t.AssigneeId != null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.AssigneeId, (Guid?)null)
                    .SetProperty(t => t.UpdatedAt, now),
                ct);

        var updatedTasks = new List<TaskDto>();
        if (affectedIds.Count > 0)
        {
            updatedTasks = await _db.Tasks
                .AsNoTracking()
                .Where(t => affectedIds.Contains(t.Id))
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
                .ToListAsync(ct);
        }

        await transaction.CommitAsync(ct);

        string groupName = TaskHub.TeamGroupName(teamId);
        bool shouldBroadcast = false;
        SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            bool stillOwned = await _db.Teams
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId && t.AdminId == targetAdminId, CancellationToken.None);

            if (stillOwned)
            {
                IReadOnlyList<string> candidateIds = _tracker.GetNonSuperAdminTeamConnectionIds(teamId);
                foreach (string evictedId in candidateIds)
                {
                    try
                    {
                        await _hubContext.Groups.RemoveFromGroupAsync(evictedId, groupName, CancellationToken.None);
                        _tracker.RemoveConnectionFromTeam(evictedId, teamId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to evict connection {ConnectionId} from reassigned team {TeamId}; aborting socket", evictedId, teamId);
                        _tracker.AbortAndUntrackConnection(evictedId, teamId);
                    }
                }

                IReadOnlyList<string> newAdminConnIds = _tracker.AddUserToTeam(targetAdminId, teamId);
                foreach (string newAdminConnId in newAdminConnIds)
                {
                    try
                    {
                        await _hubContext.Groups.AddToGroupAsync(newAdminConnId, groupName, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _tracker.RemoveConnectionFromTeam(newAdminConnId, teamId);
                        _logger.LogError(ex, "Failed to add new Admin connection {ConnectionId} to reassigned team {TeamId}", newAdminConnId, teamId);
                    }
                }

                shouldBroadcast = true;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync SignalR group after reassigning team {TeamId}", teamId);
        }
        finally
        {
            teamLock.Release();
        }

        if (shouldBroadcast)
        {
            foreach (TaskDto dto in updatedTasks)
            {
                try
                {
                    await _hubContext.Clients
                        .Group(groupName)
                        .SendAsync("TaskUpdated", dto, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Failed to broadcast TaskUpdated for task {TaskId} after reassigning team {TeamId}", dto.Id, teamId);
                }
            }
        }

        _logger.LogInformation(
            "Team {TeamId} reassigned from Admin {OldAdminId} to Admin {NewAdminId} ({TasksReassigned} tasks)",
            teamId,
            oldAdminId,
            targetAdminId,
            tasksReassigned);

        var result = new ReassignTeamResultDto
        {
            TeamId = teamId,
            NewAdminId = targetAdminId,
            TasksReassigned = tasksReassigned
        };
        return Result<ReassignTeamResultDto>.Ok(result);
    }
}

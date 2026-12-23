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

namespace TMS.Api.Features.Teams;

public sealed class RemoveTeamMemberHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<RemoveTeamMemberHandler> _logger;

    public RemoveTeamMemberHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<RemoveTeamMemberHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(Guid teamId, Guid userId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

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
            return Result.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        int deletedMemberships = await _db.TeamMemberships
            .Where(m => m.TeamId == teamId && m.UserId == userId && m.Team.AdminId == team.AdminId)
            .ExecuteDeleteAsync(ct);

        if (deletedMemberships == 0)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "User is not a member of this team.");
        }

        // Capture active open task IDs before unassigning so we can broadcast fresh rowVersion post-commit
        List<Guid> affectedIds = await _db.Tasks
            .AsNoTracking()
            .Where(t => t.TeamId == teamId && t.AssigneeId == userId && t.Status != WorkStatus.Done)
            .Select(t => t.Id)
            .ToListAsync(ct);

        // Unassign active open tasks only; preserve Done history and soft-deleted tasks
        await _db.Tasks
            .Where(t => t.TeamId == teamId && t.AssigneeId == userId && t.Status != WorkStatus.Done)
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
        SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            bool reAdded = await _db.TeamMemberships
                .AsNoTracking()
                .AnyAsync(m => m.TeamId == teamId && m.UserId == userId && m.Team.AdminId == team.AdminId, CancellationToken.None);

            if (!reAdded)
            {
                IReadOnlyList<string> candidateIds = _tracker.GetUserTeamConnectionIds(userId, teamId);
                foreach (string evictedId in candidateIds)
                {
                    try
                    {
                        await _hubContext.Groups.RemoveFromGroupAsync(evictedId, groupName, CancellationToken.None);
                        _tracker.RemoveConnectionFromTeam(evictedId, teamId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to remove connection {ConnectionId} for user {UserId} from team {TeamId}; aborting socket", evictedId, userId, teamId);
                        _tracker.AbortAndUntrackConnection(evictedId, teamId);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to evict SignalR connections for user {UserId} from team {TeamId}", userId, teamId);
        }
        finally
        {
            teamLock.Release();
        }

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
                _logger.LogError(ex, "Failed to broadcast TaskUpdated for task {TaskId} in team {TeamId}", dto.Id, teamId);
            }
        }

        _logger.LogInformation("User {UserId} removed from team {TeamId}", userId, teamId);
        return Result.Ok();
    }
}

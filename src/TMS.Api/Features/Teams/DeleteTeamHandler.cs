using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;

namespace TMS.Api.Features.Teams;

public sealed class DeleteTeamHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly TeamAccessHelper _teamAccess;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<DeleteTeamHandler> _logger;

    public DeleteTeamHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        TeamAccessHelper teamAccess,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<DeleteTeamHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _teamAccess = teamAccess;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result> HandleAsync(Guid teamId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return Result.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin)
        {
            return Result.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        Guid currentUserId = _currentUser.UserId.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Team? team = await _teamAccess.LockTeamAsync(_db, teamId, ct);
        if (team == null)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        bool hasMembers = await _db.TeamMemberships
            .AsNoTracking()
            .AnyAsync(m => m.TeamId == teamId, ct);

        if (hasMembers)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(
                StatusCodes.Status409Conflict,
                "Remove all team members before deleting this team.");
        }

        bool hasOpenTasks = await _db.Tasks
            .AsNoTracking()
            .AnyAsync(t => t.TeamId == teamId && t.Status != WorkStatus.Done, ct);

        if (hasOpenTasks)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(
                StatusCodes.Status409Conflict,
                "Close or delete all open tasks before deleting this team.");
        }

        int updated = await _db.Teams
            .Where(t => t.Id == teamId && t.DeletedAt == null)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.DeletedAt, now)
                    .SetProperty(t => t.DeletedById, currentUserId),
                ct);

        if (updated != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        await transaction.CommitAsync(ct);

        string groupName = TaskHub.TeamGroupName(teamId);
        SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            // Re-verify team is still soft-deleted before evicting so concurrent restore cannot race
            bool stillDeleted = await _db.Teams
                .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter, AppDbContext.AdminFilter])
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId && t.DeletedAt != null, CancellationToken.None);

            if (stillDeleted)
            {
                IReadOnlyList<string> connectionIds = _tracker.GetAllTeamConnectionIds(teamId);
                foreach (string connectionId in connectionIds)
                {
                    try
                    {
                        await _hubContext.Groups.RemoveFromGroupAsync(connectionId, groupName, CancellationToken.None);
                        _tracker.RemoveConnectionFromTeam(connectionId, teamId);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex, "Failed to evict connection {ConnectionId} from deleted team {TeamId}; aborting socket", connectionId, teamId);
                        _tracker.AbortAndUntrackConnection(connectionId, teamId);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync SignalR group after soft-deleting team {TeamId}", teamId);
        }
        finally
        {
            teamLock.Release();
        }

        _logger.LogInformation("Team {TeamId} soft-deleted by {UserId}", teamId, currentUserId);
        return Result.Ok();
    }
}

using System.Data;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.Common.Realtime;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class RestoreTeamHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IHubContext<TaskHub> _hubContext;
    private readonly ConnectionTracker _tracker;
    private readonly ILogger<RestoreTeamHandler> _logger;

    public RestoreTeamHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        IHubContext<TaskHub> hubContext,
        ConnectionTracker tracker,
        ILogger<RestoreTeamHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
        _hubContext = hubContext;
        _tracker = tracker;
        _logger = logger;
    }

    public async Task<Result<TeamDto>> HandleAsync(
        Guid teamId,
        RestoreTeamRequest? request,
        CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue)
        {
            return Result<TeamDto>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin)
        {
            return Result<TeamDto>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        Guid? requestedTargetAdminId = request?.TargetAdminId;
        if (requestedTargetAdminId.HasValue && requestedTargetAdminId.Value == Guid.Empty)
        {
            requestedTargetAdminId = null;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Lock order: Teams -> Users (sorted by ID) -> Tasks (matches ReassignOrphanedTeamHandler)
        await using IDbContextTransaction transaction =
            await _db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);

        Team? team = await _db.Teams
            .FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")
            .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (team == null || team.DeletedAt == null)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(StatusCodes.Status404NotFound, "Deleted team not found.");
        }

        // Always lock ownerAdmin to serialize with concurrent Admin deactivation
        Guid ownerAdminId = team.AdminId;
        User? ownerAdmin;
        User? targetAdmin;

        if (requestedTargetAdminId.HasValue && requestedTargetAdminId.Value != ownerAdminId)
        {
            Guid firstId = ownerAdminId.CompareTo(requestedTargetAdminId.Value) <= 0 ? ownerAdminId : requestedTargetAdminId.Value;
            Guid secondId = ownerAdminId.CompareTo(requestedTargetAdminId.Value) <= 0 ? requestedTargetAdminId.Value : ownerAdminId;

            User? firstUser = await _db.Users
                .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {firstId}")
                .AsNoTracking()
                .FirstOrDefaultAsync(ct);

            User? secondUser = await _db.Users
                .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {secondId}")
                .AsNoTracking()
                .FirstOrDefaultAsync(ct);

            ownerAdmin = ownerAdminId == firstId ? firstUser : secondUser;
            targetAdmin = requestedTargetAdminId.Value == firstId ? firstUser : secondUser;
        }
        else
        {
            ownerAdmin = await _db.Users
                .FromSqlInterpolated($"SELECT * FROM Users WITH (UPDLOCK, HOLDLOCK) WHERE Id = {ownerAdminId}")
                .AsNoTracking()
                .FirstOrDefaultAsync(ct);
            targetAdmin = ownerAdmin;
        }

        User effectiveAdmin;
        bool isMovingAdmin;

        if (ownerAdmin != null && ownerAdmin.IsActive && ownerAdmin.Role == SystemRole.Admin)
        {
            if (requestedTargetAdminId.HasValue && requestedTargetAdminId.Value != ownerAdmin.Id)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamDto>.Fail(
                    StatusCodes.Status400BadRequest,
                    "Use reassign team to move an active Admin's team.");
            }

            effectiveAdmin = ownerAdmin;
            isMovingAdmin = false;
        }
        else
        {
            if (!requestedTargetAdminId.HasValue)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamDto>.Fail(
                    StatusCodes.Status409Conflict,
                    "Select an active target Admin to restore this team.");
            }

            if (targetAdmin == null || !targetAdmin.IsActive || targetAdmin.Role != SystemRole.Admin)
            {
                await transaction.RollbackAsync(ct);
                return Result<TeamDto>.Fail(
                    StatusCodes.Status422UnprocessableEntity,
                    "Target Admin must be an active Admin account.");
            }

            effectiveAdmin = targetAdmin;
            isMovingAdmin = true;
        }

        bool nameConflict = await _db.Teams
            .AsNoTracking()
            .AnyAsync(t => t.AdminId == effectiveAdmin.Id && t.Name == team.Name && t.Id != teamId, ct);

        if (nameConflict)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(
                StatusCodes.Status409Conflict,
                "An active team with this name already exists under the selected Admin.");
        }

        int updatedTeams;
        try
        {
            updatedTeams = await _db.Teams
                .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
                .Where(t => t.Id == teamId && t.DeletedAt != null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(t => t.DeletedAt, (DateTimeOffset?)null)
                        .SetProperty(t => t.DeletedById, (Guid?)null)
                        .SetProperty(t => t.AdminId, effectiveAdmin.Id),
                    ct);
        }
        catch (Exception ex) when (GlobalExceptionHandler.IsUniqueConstraintViolation(ex))
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(
                StatusCodes.Status409Conflict,
                "An active team with this name already exists under the selected Admin.");
        }

        if (updatedTeams != 1)
        {
            await transaction.RollbackAsync(ct);
            return Result<TeamDto>.Fail(
                StatusCodes.Status409Conflict,
                "Concurrent restore conflict. Please retry.");
        }

        if (isMovingAdmin)
        {
            // Move both active and soft-deleted tasks to the target Admin silo
            await _db.Tasks
                .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
                .Where(t => t.TeamId == teamId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(t => t.AdminId, effectiveAdmin.Id)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);

            // Clear assignees on active and soft-deleted non-Done tasks to prevent cross-silo email leaks
            await _db.Tasks
                .IgnoreQueryFilters([AppDbContext.SoftDeleteFilter])
                .Where(t => t.TeamId == teamId && t.Status != WorkStatus.Done && t.AssigneeId != null)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(t => t.AssigneeId, (Guid?)null)
                        .SetProperty(t => t.UpdatedAt, now),
                    ct);
        }

        await transaction.CommitAsync(ct);

        string groupName = TaskHub.TeamGroupName(teamId);
        SemaphoreSlim teamLock = _tracker.GetTeamLock(teamId);
        await teamLock.WaitAsync(CancellationToken.None);
        try
        {
            // Keep SoftDeleteFilter active so DeletedAt == null is enforced before re-subscribing
            bool stillOwned = await _db.Teams
                .IgnoreQueryFilters([AppDbContext.AdminFilter])
                .AsNoTracking()
                .AnyAsync(t => t.Id == teamId && t.AdminId == effectiveAdmin.Id, CancellationToken.None);

            if (stillOwned)
            {
                _tracker.EvictTeamExceptSuperAdmins(teamId);
                IReadOnlyList<string> connectionIds = _tracker.AddScopeConnectionsToTeam(effectiveAdmin.Id, teamId);
                foreach (string connectionId in connectionIds)
                {
                    try
                    {
                        await _hubContext.Groups.AddToGroupAsync(connectionId, groupName, CancellationToken.None);
                    }
                    catch (Exception ex)
                    {
                        _tracker.RemoveConnectionFromTeam(connectionId, teamId);
                        _logger.LogError(ex, "Failed to add connection {ConnectionId} to restored team {TeamId}", connectionId, teamId);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to sync SignalR group after restoring team {TeamId}", teamId);
        }
        finally
        {
            teamLock.Release();
        }

        _logger.LogInformation(
            "Team {TeamId} restored under Admin {AdminId} (moved={IsMoving})",
            teamId,
            effectiveAdmin.Id,
            isMovingAdmin);

        var dto = new TeamDto
        {
            Id = team.Id,
            Name = team.Name,
            AdminId = effectiveAdmin.Id,
            AdminEmail = effectiveAdmin.Email,
            LeadUserId = null,
            LeadEmail = null,
            MemberCount = 0,
            CreatedAt = team.CreatedAt
        };
        return Result<TeamDto>.Ok(dto);
    }
}

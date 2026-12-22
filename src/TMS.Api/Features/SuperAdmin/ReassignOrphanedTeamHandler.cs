using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.SuperAdmin;

namespace TMS.Api.Features.SuperAdmin;

public sealed class ReassignOrphanedTeamHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<ReassignOrphanedTeamHandler> _logger;

    public ReassignOrphanedTeamHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        ILogger<ReassignOrphanedTeamHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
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

        User? targetAdmin = await _db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == targetAdminId, ct);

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

        await transaction.CommitAsync(ct);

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

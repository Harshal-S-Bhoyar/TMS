using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;

namespace TMS.Api.Features.Teams;

public sealed class RemoveTeamMemberHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly ILogger<RemoveTeamMemberHandler> _logger;

    public RemoveTeamMemberHandler(
        AppDbContext db,
        ICurrentUser currentUser,
        ILogger<RemoveTeamMemberHandler> logger)
    {
        _db = db;
        _currentUser = currentUser;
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

        // Unassign active open tasks only; preserve Done history and soft-deleted tasks
        await _db.Tasks
            .Where(t => t.TeamId == teamId && t.AssigneeId == userId && t.Status != WorkStatus.Done)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(t => t.AssigneeId, (Guid?)null)
                    .SetProperty(t => t.UpdatedAt, now),
                ct);

        await transaction.CommitAsync(ct);

        _logger.LogInformation("User {UserId} removed from team {TeamId}", userId, teamId);
        return Result.Ok();
    }
}

using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;

namespace TMS.Api.Common.Auth;

public sealed record TeamAccess(Team Team, bool IsLeadOrHigher);

public sealed class TeamAccessHelper
{
    // Requires a caller-opened READ COMMITTED transaction so UPDLOCK/HOLDLOCK holds until commit
    public async Task<Team?> LockTeamAsync(
        AppDbContext db,
        Guid teamId,
        CancellationToken ct)
    {
        if (db.Database.CurrentTransaction == null)
        {
            throw new InvalidOperationException("LockTeamAsync requires an active transaction.");
        }

        return await db.Teams
            .FromSqlInterpolated($"SELECT * FROM Teams WITH (UPDLOCK, HOLDLOCK) WHERE Id = {teamId}")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
    }

    public async Task<Result<TeamAccess>> GetTeamAccessAsync(
        AppDbContext db,
        ICurrentUser currentUser,
        Guid teamId,
        bool forUpdate,
        CancellationToken ct)
    {
        if (!currentUser.UserId.HasValue || !currentUser.Role.HasValue)
        {
            return Result<TeamAccess>.Fail(StatusCodes.Status403Forbidden, "Access denied.");
        }

        Team? team;
        if (forUpdate)
        {
            team = await LockTeamAsync(db, teamId, ct);
        }
        else
        {
            team = await db.Teams
                .AsNoTracking()
                .FirstOrDefaultAsync(t => t.Id == teamId, ct);
        }

        // EF "Admin" filter hides cross-Admin teams, returning 404 to avoid ID enumeration
        if (team == null)
        {
            return Result<TeamAccess>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        SystemRole role = currentUser.Role.Value;
        if (role == SystemRole.SuperAdmin || role == SystemRole.Admin)
        {
            return Result<TeamAccess>.Ok(new TeamAccess(team, true));
        }

        Guid userId = currentUser.UserId.Value;
        TeamMembership? membership = await db.TeamMemberships
            .AsNoTracking()
            .FirstOrDefaultAsync(m => m.TeamId == teamId && m.UserId == userId, ct);

        if (membership == null)
        {
            return Result<TeamAccess>.Fail(
                StatusCodes.Status403Forbidden,
                "You are not a member of this team.");
        }

        bool isLead = membership.Role == TeamRole.TeamLead;
        return Result<TeamAccess>.Ok(new TeamAccess(team, isLead));
    }
}

using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class GetTeamMembersHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetTeamMembersHandler(AppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<List<TeamMemberDto>>> HandleAsync(Guid teamId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<List<TeamMemberDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        if (_currentUser.Role != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result<List<TeamMemberDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        // Single projection query avoids 2-query TOCTOU window; "Admin" filter protects cross-Admin access
        var teamProjection = await _db.Teams
            .AsNoTracking()
            .Where(t => t.Id == teamId)
            .Select(t => new
            {
                Members = t.Memberships
                    .OrderByDescending(m => m.Role == TeamRole.TeamLead)
                    .ThenBy(m => m.User.Email)
                    .Select(m => new TeamMemberDto
                    {
                        UserId = m.UserId,
                        Email = m.User.Email,
                        IsActive = m.User.IsActive,
                        Role = m.Role,
                        JoinedAt = m.JoinedAt
                    })
                    .ToList()
            })
            .FirstOrDefaultAsync(ct);

        if (teamProjection == null)
        {
            return Result<List<TeamMemberDto>>.Fail(StatusCodes.Status404NotFound, "Team not found.");
        }

        return Result<List<TeamMemberDto>>.Ok(teamProjection.Members);
    }
}

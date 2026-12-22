using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Features.Teams;

public sealed class GetTeamsHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetTeamsHandler(AppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<List<TeamDto>>> HandleAsync(Guid? adminId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<List<TeamDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        Guid currentUserId = _currentUser.UserId.Value;
        SystemRole currentRole = _currentUser.Role.Value;

        if (currentRole != SystemRole.SuperAdmin && !_currentUser.AdminId.HasValue)
        {
            return Result<List<TeamDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        // "Admin" named query filter remains active on Teams
        IQueryable<Team> query = _db.Teams.AsNoTracking();

        if (currentRole == SystemRole.SuperAdmin)
        {
            if (adminId.HasValue)
            {
                query = query.Where(t => t.AdminId == adminId.Value);
            }
        }
        else if (currentRole == SystemRole.Standard)
        {
            query = query.Where(t => t.Memberships.Any(m => m.UserId == currentUserId));
        }

        List<TeamDto> teams = await query
            .OrderBy(t => t.Name)
            .ThenBy(t => t.Id)
            .Select(t => new TeamDto
            {
                Id = t.Id,
                Name = t.Name,
                AdminId = t.AdminId,
                AdminEmail = t.Admin.Email,
                LeadUserId = t.Memberships
                    .Where(m => m.Role == TeamRole.TeamLead)
                    .Select(m => (Guid?)m.UserId)
                    .FirstOrDefault(),
                LeadEmail = t.Memberships
                    .Where(m => m.Role == TeamRole.TeamLead)
                    .Select(m => m.User.Email)
                    .FirstOrDefault(),
                MemberCount = t.Memberships.Count,
                CreatedAt = t.CreatedAt
            })
            .ToListAsync(ct);

        return Result<List<TeamDto>>.Ok(teams);
    }
}

using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Auth;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.Common.Errors;
using TMS.Api.DTOs.Users;

namespace TMS.Api.Features.Users;

public sealed class GetUsersHandler
{
    private readonly AppDbContext _db;
    private readonly ICurrentUser _currentUser;

    public GetUsersHandler(AppDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<List<ManagedUserDto>>> HandleAsync(Guid? adminId, CancellationToken ct)
    {
        if (!_currentUser.UserId.HasValue || !_currentUser.Role.HasValue)
        {
            return Result<List<ManagedUserDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
        }

        IQueryable<User> query = _db.Users
            .AsNoTracking()
            .Where(u => u.Role == SystemRole.Standard && u.AdminId != null);

        if (_currentUser.Role == SystemRole.SuperAdmin)
        {
            if (adminId.HasValue)
            {
                query = query.Where(u => u.AdminId == adminId.Value);
            }
        }
        else
        {
            if (!_currentUser.AdminId.HasValue)
            {
                return Result<List<ManagedUserDto>>.Fail(StatusCodes.Status401Unauthorized, "Authentication required.");
            }

            // Admin callers always stay inside their own scope and ignore ?adminId=
            Guid currentAdminId = _currentUser.AdminId.Value;
            query = query.Where(u => u.AdminId == currentAdminId);
        }

        List<ManagedUserDto> users = await query
            .OrderBy(u => u.Email)
            .Select(u => new ManagedUserDto
            {
                Id = u.Id,
                Email = u.Email,
                Role = u.Role,
                AdminId = u.AdminId!.Value,
                AdminEmail = u.Admin!.Email,
                AdminIsActive = u.Admin!.IsActive,
                IsActive = u.IsActive,
                MustChangePassword = u.MustChangePassword,
                IsTeamLead = _db.TeamMemberships.Any(m =>
                    m.UserId == u.Id && m.Role == TeamRole.TeamLead),
                CreatedAt = u.CreatedAt
            })
            .ToListAsync(ct);

        return Result<List<ManagedUserDto>>.Ok(users);
    }
}

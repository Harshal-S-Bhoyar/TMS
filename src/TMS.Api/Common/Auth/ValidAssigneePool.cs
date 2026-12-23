using Microsoft.EntityFrameworkCore;
using TMS.Api.Common.Data;
using TMS.Api.Common.Data.Entities;
using TMS.Api.DTOs.Teams;

namespace TMS.Api.Common.Auth;

public sealed class ValidAssigneePool
{
    public async Task<bool> IsValidAssigneeAsync(
        AppDbContext db,
        Guid teamId,
        Guid teamAdminId,
        Guid assigneeId,
        CancellationToken ct)
    {
        return await db.Users
            .AsNoTracking()
            .AnyAsync(
                u => u.Id == assigneeId &&
                     u.IsActive &&
                     (u.Role == SystemRole.SuperAdmin ||
                      (u.Role == SystemRole.Admin && u.Id == teamAdminId) ||
                      (u.Role == SystemRole.Standard &&
                       u.AdminId == teamAdminId &&
                       db.TeamMemberships.Any(m => m.TeamId == teamId && m.UserId == u.Id))),
                ct);
    }

    public async Task<List<AssigneeOptionDto>> GetAssignableUsersAsync(
        AppDbContext db,
        Guid teamId,
        Guid teamAdminId,
        CancellationToken ct)
    {
        List<AssigneeOptionDto> members = await db.TeamMemberships
            .AsNoTracking()
            .Where(m => m.TeamId == teamId &&
                        m.User.IsActive &&
                        m.User.Role == SystemRole.Standard &&
                        m.User.AdminId == teamAdminId)
            .Select(m => new AssigneeOptionDto
            {
                UserId = m.UserId,
                Email = m.User.Email,
                RoleLabel = m.Role == TeamRole.TeamLead ? "TeamLead" : "Member"
            })
            .ToListAsync(ct);

        List<AssigneeOptionDto> adminsAndSuperAdmins = await db.Users
            .AsNoTracking()
            .Where(u => u.IsActive &&
                        (u.Role == SystemRole.SuperAdmin ||
                         (u.Role == SystemRole.Admin && u.Id == teamAdminId)))
            .Select(u => new AssigneeOptionDto
            {
                UserId = u.Id,
                Email = u.Email,
                RoleLabel = u.Role == SystemRole.SuperAdmin ? "SuperAdmin" : "Admin"
            })
            .ToListAsync(ct);

        var combined = new List<AssigneeOptionDto>(members.Count + adminsAndSuperAdmins.Count);
        combined.AddRange(members);
        combined.AddRange(adminsAndSuperAdmins);

        return combined
            .OrderBy(a => RoleSortOrder(a.RoleLabel))
            .ThenBy(a => a.Email, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static int RoleSortOrder(string roleLabel)
    {
        if (roleLabel == "TeamLead")
        {
            return 1;
        }

        if (roleLabel == "Member")
        {
            return 2;
        }

        if (roleLabel == "Admin")
        {
            return 3;
        }

        return 4;
    }
}
